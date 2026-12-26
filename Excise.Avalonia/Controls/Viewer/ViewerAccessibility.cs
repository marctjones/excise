using Excise.Core.Document;
using Excise.Core.Text;
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Avalonia.Controls;

/// <summary>Viewer job moved off <see cref="PdfViewerControl"/> (#2814).</summary>
internal sealed class ViewerAccessibility
{
    private readonly PdfViewerControl _viewer;
    internal ViewerAccessibility(PdfViewerControl viewer) => _viewer = viewer;


    // The structure tree flattened once, in document order, each element tagged
    // with the page it is announced on. Doc-wide (not per-page) because keyboard
    // structure navigation crosses page boundaries. Keyed by (Document,
    // RenderVersion): a RenderVersion bump means the tree may have been rewritten
    // (redaction scrubs /Alt and /ActualText, #636), so the model is rebuilt and
    // the accessibility tree must not keep announcing redacted text.
    private PdfDocument? _structDocument;

    private long _structRenderVersion = -1;

    // Parent is the index (in this list) of the nearest ancestor that was kept,
    // or -1; the role peers nest on it (#2407).
    internal IReadOnlyList<(int Page, PdfStructElement Element, int Parent)> _structElements =
        Array.Empty<(int, PdfStructElement, int)>();

    // Structurally significant elements (headings, lists, tables) in document
    // order, for the role automation peers and keyboard navigation; built from
    // _structElements on first use.
    private IReadOnlyList<AccessibleStructNode>? _structNodes;

    // Index into the role nodes the last structure-navigation keystroke landed
    // on, or -1 before any navigation.
    private int _structNavCursor = -1;


    // The current page's /Alt texts and the /ActualText it cannot place, keyed by the model they
    // were read from and the page.
    internal IReadOnlyList<(int Page, PdfStructElement Element, int Parent)>? _structTextElements;

    private int _structTextPage = -1;

    internal IReadOnlyList<string> _altTextCache = Array.Empty<string>();

    internal IReadOnlyList<string> _actualTextCache = Array.Empty<string>();


    /// <summary>
    /// The <c>/Alt</c> alternative descriptions of tagged structure elements
    /// (typically <c>/Figure</c>) associated with the current page, in
    /// structure-tree order. Empty when no document is loaded, the document
    /// is untagged, or the page has no described figures.
    /// </summary>
    internal IReadOnlyList<string> GetAccessibleAltTexts()
    {
        EnsureStructTextCaches();
        return _altTextCache;
    }


    /// <summary>
    /// The <c>/ActualText</c> replacement texts of tagged structure elements
    /// associated with the current page, in structure-tree order — minus any
    /// the page text (<see cref="GetAccessibleReadingOrderText"/>) already carries.
    ///
    /// <para>
    /// A replacement whose marked content has glyphs on the page stands in the
    /// page text in their place (#2468). What is left is a replacement with no
    /// glyphs to stand for: text drawn as an image or as paths, or marked
    /// content that cannot be resolved. The dedup is containment-based, on
    /// whitespace-normalized text, so nothing is announced twice.
    /// </para>
    /// </summary>
    internal IReadOnlyList<string> GetAccessibleActualTexts()
    {
        EnsureStructTextCaches();
        return _actualTextCache;
    }


    internal void EnsureStructTextCaches()
    {
        EnsureStructModel();
        var doc = _viewer.Document;
        int page = _viewer.CurrentPage;

        if (ReferenceEquals(_structTextElements, _structElements) && _structTextPage == page)
            return;

        IReadOnlyList<string> alts = Array.Empty<string>();
        IReadOnlyList<string> actuals = Array.Empty<string>();
        if (doc != null && page >= 1 && page <= doc.PageCount)
        {
            try
            {
                alts = TextCarriersOn(page, e => e.AltText);
                actuals = FilterActualTextsAlreadyInPageText(OutermostActualTextsOn(page));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Malformed structure trees must never take down the viewer;
                // accessibility degrades to the text layer alone.
                alts = Array.Empty<string>();
                actuals = Array.Empty<string>();
            }
        }

        _structTextElements = _structElements;
        _structTextPage = page;
        _altTextCache = alts;
        _actualTextCache = actuals;
    }


    /// <summary>
    /// The trimmed, non-blank text one carrier (<c>/Alt</c> or <c>/ActualText</c>)
    /// holds across the elements announced on <paramref name="page"/>, in
    /// document order.
    /// </summary>
    internal List<string> TextCarriersOn(int page, Func<PdfStructElement, string?> carrier) =>
        _structElements
            .Where(e => e.Page == page)
            .Select(e => carrier(e.Element))
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Select(text => text!.Trim())
            .ToList();


    /// <summary>
    /// The replacement texts on <paramref name="page"/> in document order. One inside another
    /// is left out: the outer one replaces the inner one too (ISO 32000-2 §14.9.4).
    /// </summary>
    internal List<string> OutermostActualTextsOn(int page)
    {
        var carriers = ActualTextCarriers();
        return Enumerable.Range(0, carriers.Length)
            .Where(i => carriers[i] == i && _structElements[i].Page == page)
            .Select(i => _structElements[i].Element.ActualText!.Trim())
            .ToList();
    }


    /// <summary>
    /// For each element of the structure model, the index of the outermost element at or above it
    /// that has an <c>/ActualText</c>, or -1.
    /// </summary>
    internal int[] ActualTextCarriers()
    {
        EnsureStructModel();
        var carriers = new int[_structElements.Count];
        for (int i = 0; i < carriers.Length; i++)
        {
            var (_, element, parent) = _structElements[i]; // a parent comes before its children
            carriers[i] = parent >= 0 && carriers[parent] >= 0 ? carriers[parent]
                : string.IsNullOrWhiteSpace(element.ActualText) ? -1
                : i;
        }
        return carriers;
    }


    /// <summary>
    /// The replacement that covers each marked-content sequence of <paramref name="page"/> (#2468),
    /// by MCID, with the replacement's place in document order.
    /// </summary>
    internal Dictionary<int, (int Order, TextReplacement Text)> ActualTextByMcid(int page)
    {
        var byMcid = new Dictionary<int, (int, TextReplacement)>();
        var texts = new Dictionary<int, TextReplacement>();
        var carriers = ActualTextCarriers();
        for (int i = 0; i < carriers.Length; i++)
        {
            int carrier = carriers[i];
            if (carrier < 0 || _structElements[carrier].Page != page)
                continue;
            foreach (var reference in _structElements[i].Element.MarkedContent)
            {
                if ((reference.PageNumber ?? _structElements[i].Page) != page)
                    continue;
                if (!texts.TryGetValue(carrier, out var text))
                    texts[carrier] = text = new TextReplacement(_structElements[carrier].Element.ActualText!.Trim());
                byMcid.TryAdd(reference.Mcid, (carrier, text));
            }
        }
        return byMcid;
    }


    /// <summary>
    /// Drop replacement texts the page text already contains
    /// (whitespace-normalized ordinal containment). Case-sensitive on
    /// purpose: a case difference (e.g. small-caps glyphs extracting as
    /// upper case) is itself a correction worth announcing.
    /// </summary>
    internal IReadOnlyList<string> FilterActualTextsAlreadyInPageText(
        IReadOnlyList<string> actualTexts)
    {
        if (actualTexts.Count == 0)
            return actualTexts;

        string pageText = NormalizeWhitespace(GetAccessibleReadingOrderText());
        if (pageText.Length == 0)
            return actualTexts; // extraction got nothing — every replacement is news

        var kept = new List<string>();
        foreach (var text in actualTexts)
        {
            if (!pageText.Contains(NormalizeWhitespace(text), StringComparison.Ordinal))
                kept.Add(text);
        }
        return kept.Count == 0 ? Array.Empty<string>() : kept;
    }


    internal static string NormalizeWhitespace(string s) =>
        string.Join(" ", s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));


    /// <summary>
    /// The current page's text in reading order (issue #631): the geometric
    /// reading order and line breaks text selection copies with, and each
    /// <c>/ActualText</c> in the place of the glyphs of the marked content it
    /// covers (#2468). When replacements cover every glyph, or the page has no
    /// glyphs, they are read in structure order instead.
    /// </summary>
    internal string GetAccessibleReadingOrderText() =>
        string.Join("\n", AccessibleLines().Select(l => l.Text));


    /// <summary>
    /// The structurally significant elements (headings, lists and list items,
    /// tables/rows/cells) on the current page in document order, each carrying
    /// its role and any text carrier (<c>/ActualText</c> then <c>/Alt</c>).
    /// Figures are deliberately excluded — they are already exposed as image
    /// description peers via <see cref="GetAccessibleAltTexts"/> — so a screen
    /// reader never hears a figure twice. Empty when the document is untagged.
    /// </summary>
    internal IReadOnlyList<AccessibleStructNode> GetAccessibleStructRoleNodes()
    {
        int page = _viewer.CurrentPage;
        return StructNodes()
            .Where(node => node.Page == page && node.Role != AccessibleStructRole.Figure)
            .ToList();
    }


    /// <summary>
    /// The structure element the last structure-navigation keystroke landed
    /// on (see <see cref="MoveToNextStructure"/>), or null before any
    /// navigation. Exposed for assistive-technology announcement and tests.
    /// </summary>
    internal AccessibleStructNode? CurrentStructureNavigationTarget =>
        _structNodes is { }
 nodes && _structNavCursor >= 0 && _structNavCursor < nodes.Count
            ? nodes[_structNavCursor]
            : null;


    /// <summary>
    /// Move the structure-navigation cursor to the next (or previous) node,
    /// optionally restricted to headings — the "next/previous heading"
    /// screen-reader convention (issue #631). Crosses page boundaries: if the
    /// target lives on another page the current page is changed so the landed
    /// element is on screen. Returns true when the cursor moved.
    /// </summary>
    /// <param name="backward">Search toward the document start.</param>
    /// <param name="headingsOnly">Only stop on heading elements.</param>
    internal bool MoveToNextStructure(bool backward, bool headingsOnly)
    {
        var nodes = StructNodes();
        if (nodes.Count == 0)
            return false;

        int step = backward ? -1 : 1;
        for (int i = _structNavCursor + step; i >= 0 && i < nodes.Count; i += step)
        {
            var node = nodes[i];
            if (node.Role == AccessibleStructRole.Figure)
                continue; // navigable structure, not a figure description
            if (headingsOnly && node.Role != AccessibleStructRole.Heading)
                continue;

            _structNavCursor = i;
            if (node.Page >= 1 && node.Page <= (_viewer.Document?.PageCount ?? 0)
                && node.Page != _viewer.CurrentPage)
                _viewer.CurrentPage = node.Page;

            // Tell assistive technology the accessible content the user is now
            // "on" changed, so it re-reads the role-peer set for this page.
            (global::Avalonia.Automation.Peers.ControlAutomationPeer.FromElement(_viewer)
                as Excise.Avalonia.Automation.PdfViewerAutomationPeer)
                ?.NotifyPageTextChanged();
            return true;
        }

        return false; // already at the last (or first) matching element
    }


    internal void EnsureStructModel()
    {
        var doc = _viewer.Document;
        long version = _viewer.RenderVersion;

        if (ReferenceEquals(_structDocument, doc) && _structRenderVersion == version)
            return;

        var elements = new List<(int Page, PdfStructElement Element, int Parent)>();
        if (doc != null && doc.PageCount > 0)
        {
            try
            {
                if (doc.GetStructureTree() is { } root)
                    Flatten(root, doc.PageCount == 1 ? 1 : 0, -1, elements);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A malformed structure tree must never take the viewer down;
                // structure navigation degrades to nothing.
                elements.Clear();
            }
        }

        _structDocument = doc;
        _structRenderVersion = version;
        _structElements = elements;
        _structNodes = null;
        _structNavCursor = -1; // a new model invalidates the navigation cursor
    }


    /// <summary>
    /// Append <paramref name="element"/> and its descendants in document order,
    /// each with the page it is announced on. An element with no determinable
    /// page can still be announced when the document has one page it could
    /// belong to (<paramref name="onlyPage"/>); one with neither is left out,
    /// and its children hang from <paramref name="parent"/>, its nearest kept
    /// ancestor.
    /// </summary>
    internal static void Flatten(
        PdfStructElement element,
        int onlyPage,
        int parent,
        List<(int Page, PdfStructElement Element, int Parent)> into)
    {
        int page = element.PageNumber ?? onlyPage;
        if (page >= 1)
        {
            into.Add((page, element, parent));
            parent = into.Count - 1;
        }

        foreach (var child in element.Children)
            Flatten(child, onlyPage, parent, into);
    }


    internal IReadOnlyList<AccessibleStructNode> StructNodes()
    {
        EnsureStructModel();
        return _structNodes ??= BuildStructNodes(_structDocument!, _structElements);
    }


    internal static List<AccessibleStructNode> BuildStructNodes(
        PdfDocument doc,
        IReadOnlyList<(int Page, PdfStructElement Element, int Parent)> elements)
    {
        var nodes = new List<AccessibleStructNode>();
        // Element index -> node index, -1 for elements that are not a node
        // (generic roles), so a node's parent is its nearest ancestor that is.
        var nodeOf = new int[elements.Count];
        for (int i = 0; i < elements.Count; i++)
        {
            var (page, element, parentElement) = elements[i];
            int parentNode = -1;
            for (int p = parentElement; p >= 0 && parentNode < 0; p = elements[p].Parent)
                parentNode = nodeOf[p];

            var (role, headingLevel) = ClassifyStructRole(element.RoleMappedType);
            if (role == AccessibleStructRole.Generic)
            {
                nodeOf[i] = -1;
                continue;
            }

            // /ActualText (author's replacement) wins, then /Alt (image
            // description). With neither, resolve the element's REAL body
            // glyphs from its /MCID marked-content references so a screen
            // reader reads the actual heading/cell text instead of a
            // role-only peer — the MCID→letter bridge (#776).
            string text = !string.IsNullOrWhiteSpace(element.ActualText)
                ? element.ActualText!.Trim()
                : (!string.IsNullOrWhiteSpace(element.AltText)
                    ? element.AltText!.Trim()
                    : ResolveMcidText(doc, element));
            nodeOf[i] = nodes.Count;
            nodes.Add(new AccessibleStructNode(role, headingLevel, text, page)
            {
                Id = nodes.Count,
                Parent = parentNode,
            });
        }
        return NumberSets(nodes);
    }


    /// <summary>
    /// Give list items, table rows and cells their 1-based position and set
    /// size among the siblings of the same role under the same parent, which
    /// screen readers announce as "row 2 of 5" (#2407).
    /// </summary>
    internal static List<AccessibleStructNode> NumberSets(List<AccessibleStructNode> nodes)
    {
        var counts = new Dictionary<(int Parent, AccessibleStructRole Role), int>();
        foreach (var node in nodes)
        {
            if (!IsSetMember(node.Role))
                continue;
            var key = (node.Parent, SetRole(node.Role));
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        var seen = new Dictionary<(int Parent, AccessibleStructRole Role), int>();
        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            if (!IsSetMember(node.Role))
                continue;
            var key = (node.Parent, SetRole(node.Role));
            int position = seen.GetValueOrDefault(key) + 1;
            seen[key] = position;
            nodes[i] = node with { PositionInSet = position, SizeOfSet = counts[key] };
        }
        return nodes;

        static bool IsSetMember(AccessibleStructRole role) =>
            role is AccessibleStructRole.ListItem or AccessibleStructRole.TableRow
                or AccessibleStructRole.TableCell or AccessibleStructRole.TableHeaderCell;

        // Header and data cells count together: they share a row.
        static AccessibleStructRole SetRole(AccessibleStructRole role) =>
            role == AccessibleStructRole.TableHeaderCell ? AccessibleStructRole.TableCell : role;
    }


    /// <summary>
    /// Resolve a structure element's real body text from its /MCID marked-content
    /// references (#776), returning it whitespace-trimmed, or empty on failure.
    /// A malformed structure tree or extraction hiccup must never take down the
    /// accessibility walk, so this is defensive: any failure degrades the node to
    /// role-only, exactly as before the bridge existed.
    /// </summary>
    internal static string ResolveMcidText(PdfDocument doc, PdfStructElement element)
    {
        try
        {
            return doc.ResolveStructElementText(element).Trim();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return string.Empty;
        }
    }


    /// <summary>
    /// Map an element's <see cref="PdfStructElement.RoleMappedType"/> (the
    /// ISO 32000-2 §14.8.4 standard structure type its <c>/RoleMap</c> chain
    /// reaches, with the leading <c>/</c> that <c>PdfStructTreeParser</c>
    /// prepends) to an accessibility role. Bare <c>H</c> and numbered
    /// <c>H1</c>–<c>H6</c> both map to <see cref="AccessibleStructRole.Heading"/>.
    /// </summary>
    internal static (AccessibleStructRole Role, int HeadingLevel) ClassifyStructRole(string type)
    {
        string t = type.TrimStart('/');
        if (t.Length == 0)
            return (AccessibleStructRole.Generic, 0);

        if (t == "H")
            return (AccessibleStructRole.Heading, 0);
        if (t.Length >= 2 && t[0] == 'H' && char.IsDigit(t[1])
            && int.TryParse(t.AsSpan(1), out int level) && level is >= 1 and <= 6)
            return (AccessibleStructRole.Heading, level);

        return t switch
        {
            "L" => (AccessibleStructRole.List, 0),
            "LI" => (AccessibleStructRole.ListItem, 0),
            "Table" => (AccessibleStructRole.Table, 0),
            "TR" => (AccessibleStructRole.TableRow, 0),
            "TH" => (AccessibleStructRole.TableHeaderCell, 0),
            "TD" => (AccessibleStructRole.TableCell, 0),
            "Figure" => (AccessibleStructRole.Figure, 0),
            _ => (AccessibleStructRole.Generic, 0),
        };
    }

    // Links and comments for one (document, page, content version, cached
    // lists). The cached lists are replaced when an annotation edit clears the
    // page caches, so their identity is part of the key.
    private object? _a11yAnnotDocument;

    private int _a11yAnnotPage = -1;

    private long _a11yAnnotRenderVersion = -1;

    private object? _a11yLinkSource;

    private object? _a11yAnnotSource;

    private bool _a11yCommentsShown;

    internal IReadOnlyList<AccessibleLink> _a11yLinks = Array.Empty<AccessibleLink>();

    internal IReadOnlyList<AccessibleComment> _a11yComments = Array.Empty<AccessibleComment>();

    // The page's visual lines with their content-space bounds (#2477), for the
    // reading-ordered letters and the structure model they were joined from.
    private object? _a11yLinesSource;

    private object? _a11yLinesStructure;

    internal IReadOnlyList<(string Text, PdfRectangle? Bounds)> _a11yLines =
        Array.Empty<(string, PdfRectangle?)>();


    /// <summary>
    /// The current page's links in reading order, each with the name a
    /// screen reader announces (#2406). Empty when no document is loaded.
    /// </summary>
    internal IReadOnlyList<AccessibleLink> GetAccessibleLinks()
    {
        EnsureAccessibleAnnotations();
        return _a11yLinks;
    }


    /// <summary>
    /// The current page's comments (markup annotations with <c>/Contents</c>)
    /// in reading order (#2406). Empty while comments are hidden, so a screen
    /// reader hears what a sighted user sees.
    /// </summary>
    internal IReadOnlyList<AccessibleComment> GetAccessibleComments()
    {
        EnsureAccessibleAnnotations();
        return _a11yComments;
    }


    /// <summary>
    /// The current page's text as a sequence of lines and structure elements
    /// in reading order (#2407). On an untagged page every item is a line. On
    /// a tagged page a heading, list or table replaces the lines its text
    /// covers, so it holds its text instead of sitting beside it; structure
    /// whose text is not found on any line follows the lines.
    /// </summary>
    internal IReadOnlyList<AccessibleTextItem> GetAccessibleTextItems()
    {
        var located = AccessibleLines();
        var lines = located.Select(l => l.Text).ToList();
        var nodes = GetAccessibleStructRoleNodes();
        if (nodes.Count == 0)
            return located.Select(l => new AccessibleTextItem(l.Text, null, l.Bounds)).ToList();

        var onPage = nodes.Select(n => n.Id).ToHashSet();
        var roots = nodes.Where(n => n.Parent < 0 || !onPage.Contains(n.Parent)).ToList();

        // Which root (if any) each line was absorbed into; the root is placed at
        // its first line.
        var owner = new int[lines.Count];
        Array.Fill(owner, -1);
        var placedAt = new Dictionary<int, int>();
        // Matched with whitespace removed: extraction and the structure's marked
        // content disagree on spaces (a list label and its body, cell gaps).
        var squashedLines = lines.Select(Squash).ToList();
        for (int r = 0; r < roots.Count; r++)
        {
            string covered = Squash(CoveredText(roots[r], nodes));
            if (covered.Length == 0)
                continue;
            int first = AbsorbLines(covered, squashedLines, owner, r);
            if (first >= 0)
                placedAt[r] = first;
        }

        // A structure element is where the lines it holds are; one that holds
        // a line of unknown place, or none, has no place of its own.
        var rootBounds = new PdfRectangle?[roots.Count];
        var rootUnplaced = new bool[roots.Count];
        for (int i = 0; i < lines.Count; i++)
        {
            int r = owner[i];
            if (r < 0)
                continue;
            if (located[i].Bounds is not { } b)
                rootUnplaced[r] = true;
            else
                rootBounds[r] = rootBounds[r] is { } u ? Union(u, b) : b;
        }

        var items = new List<AccessibleTextItem>(lines.Count + roots.Count);
        for (int i = 0; i < lines.Count; i++)
        {
            if (owner[i] < 0)
                items.Add(new AccessibleTextItem(lines[i], null, located[i].Bounds));
            else if (placedAt[owner[i]] == i)
                items.Add(new AccessibleTextItem(string.Empty, roots[owner[i]],
                    rootUnplaced[owner[i]] ? null : rootBounds[owner[i]]));
        }
        for (int r = 0; r < roots.Count; r++)
        {
            if (!placedAt.ContainsKey(r))
                items.Add(new AccessibleTextItem(string.Empty, roots[r], null));
        }
        return items;
    }


    /// <summary>
    /// The current page's text lines in reading order, as
    /// <see cref="GetAccessibleReadingOrderText"/> splits into them, each with
    /// its content-space bounds (#2477). A page with no glyphs, read from its
    /// <c>/ActualText</c> alone, has lines of no known place.
    /// </summary>
    internal IReadOnlyList<(string Text, PdfRectangle? Bounds)> AccessibleLines()
    {
        EnsureStructModel();
        if (_viewer.Document == null || _viewer.CurrentPage < 1 || _viewer.CurrentPage > _viewer.Document.PageCount)
            return Array.Empty<(string, PdfRectangle?)>();
        var letters = _viewer.SinglePagePart.LoadedReadingOrderedLetters();
        if (letters == null || letters.Count == 0)
            return SplitLines(string.Join(" ", OutermostActualTextsOn(_viewer.CurrentPage)))
                .Select(l => (l, (PdfRectangle?)null)).ToList();
        if (ReferenceEquals(letters, _a11yLinesSource) && ReferenceEquals(_structElements, _a11yLinesStructure))
            return _a11yLines;

        // #2607: a span's own /ActualText, under the structure tree's below.
        var read = ActualTextReading.Read(letters);
        IReadOnlyList<Letter> ordered = read;
        Func<Letter, TextReplacement?>? replacementOf = null;
        var replacements = ActualTextByMcid(_viewer.CurrentPage);
        if (replacements.Count > 0)
        {
            replacementOf = l => l.MarkedContentId is { } mcid && replacements.TryGetValue(mcid, out var r) ? r.Text : null;
            // Replacements that cover the whole page say its order too (#631).
            if (read.All(l => replacementOf(l) != null || string.IsNullOrWhiteSpace(l.Value)))
                ordered = read.Where(l => replacementOf(l) != null)
                    .OrderBy(l => replacements[l.MarkedContentId!.Value].Order).ToList();
        }

        // The same lines SplitLines makes of the joined text: a letter whose
        // value holds a line break splits its line, both parts at its place.
        _a11yLines = TextSelectionEngine.JoinLines(ordered, replacementOf)
            .SelectMany(line => SplitLines(line.Text).Select(text => (text, (PdfRectangle?)line.Bounds)))
            .ToList();
        _a11yLinesSource = letters;
        _a11yLinesStructure = _structElements;
        return _a11yLines;
    }


    /// <summary>
    /// Where a rectangle of the current page is on screen, in the coordinates
    /// of this control's visual root (what
    /// <see cref="global::Avalonia.Automation.Peers.AutomationPeer.GetBoundingRectangle"/>
    /// reports), or the whole page when <paramref name="contentRect"/> is null
    /// (#2477). Computed on each call, so it follows scrolling and zoom. Null
    /// when there is no page, the viewer is not in a visual tree, or the page
    /// is not laid out (a continuous-view page outside the realized window).
    /// </summary>
    internal Rect? GetAccessibleClientBounds(PdfRectangle? contentRect)
    {
        var doc = _viewer.Document;
        int pageNumber = _viewer.CurrentPage;
        if (doc == null || pageNumber < 1 || pageNumber > doc.PageCount
            || global::Avalonia.Controls.TopLevel.GetTopLevel(_viewer) is not Visual root)
            return null;

        try
        {
            var page = _viewer.ShownPage(doc, pageNumber);
            var rect = PdfPageRect.FromContentPoints(pageNumber, contentRect ?? page.EffectiveCropBox);

            Visual? surface;
            Rect local;
            if (_viewer.ViewMode == PdfViewMode.Continuous)
            {
                surface = _viewer.ContinuousPart.PageSurface(pageNumber);
                local = surface == null ? default : _viewer.ContinuousPart.PageRectToSlot(page, rect);
            }
            else
            {
                surface = _viewer.SinglePagePart.OverlayCanvas;
                local = _viewer.SinglePagePart.PageRectToOverlay(page, rect);
            }

            if (surface == null || surface.TransformToVisual(root) is not { } transform)
                return null;
            return local.TransformToAABB(transform);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }


    /// <summary>
    /// Whether <paramref name="clientRect"/> (from
    /// <see cref="GetAccessibleClientBounds"/>) lies wholly outside the part of
    /// the viewer that is showing (#2477): scrolled out of view.
    /// </summary>
    internal bool IsAccessibleRectOffscreen(Rect clientRect)
    {
        if (!_viewer.IsEffectivelyVisible || global::Avalonia.Controls.TopLevel.GetTopLevel(_viewer) is not Visual root
            || _viewer.TransformToVisual(root) is not { } transform)
            return true;
        var viewport = new Rect(_viewer.Bounds.Size).TransformToAABB(transform);
        return !viewport.Intersects(clientRect);
    }


    internal static PdfRectangle Union(PdfRectangle a, PdfRectangle b) =>
        new(Math.Min(a.Left, b.Left), Math.Min(a.Bottom, b.Bottom),
            Math.Max(a.Right, b.Right), Math.Max(a.Top, b.Top));


    /// <summary>
    /// The structure nodes on the current page whose nearest enclosing node is
    /// <paramref name="parentId"/>, in document order (#2407).
    /// </summary>
    internal IReadOnlyList<AccessibleStructNode> GetAccessibleStructChildren(int parentId) =>
        GetAccessibleStructRoleNodes().Where(n => n.Parent == parentId).ToList();


    /// <summary>
    /// Absorb into root <paramref name="root"/> the first run of free lines
    /// that reads, in order, as a prefix-anchored walk through
    /// <paramref name="covered"/>: the first line must start it, each later
    /// line must follow the previous one in it. Returns the first absorbed
    /// line, or -1.
    /// </summary>
    internal static int AbsorbLines(string covered, IReadOnlyList<string> lines, int[] owner, int root)
    {
        for (int start = 0; start < lines.Count; start++)
        {
            if (owner[start] >= 0 || lines[start].Length == 0
                || !covered.StartsWith(lines[start], StringComparison.Ordinal))
                continue;

            owner[start] = root;
            int position = lines[start].Length;
            for (int i = start + 1; i < lines.Count && owner[i] < 0; i++)
            {
                int at = covered.IndexOf(lines[i], position, StringComparison.Ordinal);
                if (lines[i].Length == 0 || at < 0)
                    break;
                owner[i] = root;
                position = at + lines[i].Length;
            }
            return start;
        }
        return -1;
    }


    internal static string CoveredText(AccessibleStructNode node, IReadOnlyList<AccessibleStructNode> pageNodes)
    {
        var parts = new List<string>();
        Collect(node);
        return string.Join(" ", parts);

        void Collect(AccessibleStructNode n)
        {
            var children = pageNodes.Where(c => c.Parent == n.Id).ToList();
            // A container's own text is the concatenation of its children's;
            // use it only for a leaf, so nothing is counted twice.
            if (children.Count == 0)
            {
                if (!string.IsNullOrWhiteSpace(n.Text))
                    parts.Add(n.Text);
                return;
            }
            foreach (var child in children)
                Collect(child);
        }
    }


    internal static string Squash(string s) =>
        string.Concat(s.Where(c => !char.IsWhiteSpace(c)));


    internal static List<string> SplitLines(string text) =>
        text.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();


    internal void EnsureAccessibleAnnotations()
    {
        var doc = _viewer.Document;
        int page = _viewer.CurrentPage;
        if (doc == null || page < 1 || page > doc.PageCount)
        {
            _a11yAnnotDocument = null;
            _a11yLinks = Array.Empty<AccessibleLink>();
            _a11yComments = Array.Empty<AccessibleComment>();
            return;
        }

        var links = _viewer.PageCaches.Links(page);
        var annots = _viewer.PageCaches.Annotations(page);
        bool commentsShown = _viewer.ShowAnnotations && _viewer.ShowCommentAnnotations;
        if (ReferenceEquals(_a11yAnnotDocument, doc) && _a11yAnnotPage == page
            && _a11yAnnotRenderVersion == _viewer.RenderVersion
            && ReferenceEquals(_a11yLinkSource, links) && ReferenceEquals(_a11yAnnotSource, annots)
            && _a11yCommentsShown == commentsShown)
            return;

        try
        {
            _a11yLinks = BuildAccessibleLinks(doc, page, links, annots);
            _a11yComments = commentsShown ? BuildAccessibleComments(annots) : Array.Empty<AccessibleComment>();
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            // A malformed annotation must never take down the viewer; the
            // accessibility tree degrades to the page text.
            _a11yLinks = Array.Empty<AccessibleLink>();
            _a11yComments = Array.Empty<AccessibleComment>();
        }

        _a11yAnnotDocument = doc;
        _a11yAnnotPage = page;
        _a11yAnnotRenderVersion = _viewer.RenderVersion;
        _a11yLinkSource = links;
        _a11yAnnotSource = annots;
        _a11yCommentsShown = commentsShown;
    }


    internal List<AccessibleLink> BuildAccessibleLinks(
        PdfDocument doc, int page, IReadOnlyList<PdfLink> links, IReadOnlyList<PdfAnnotation> annots)
    {
        if (links.Count == 0)
            return new List<AccessibleLink>();

        var linkAnnots = annots.Where(a => a.Subtype == PdfAnnotationSubtype.Link).ToList();
        var structText = StructLinkTextByAnnotation(doc, page);
        var letters = _viewer.SinglePagePart.LoadedReadingOrderedLetters();

        return links
            .OrderBy(l => l, ReadingOrder<PdfLink>.By(l => l.Rect))
            .Select(link =>
            {
                var annot = linkAnnots.FirstOrDefault(a => SameRect(a.Rect, link.Rect));
                string? name = Clean(annot?.Contents);
                if (name == null && annot != null && structText.TryGetValue(annot.RawDictionary, out var tagged))
                    name = Clean(tagged);
                name ??= NameFromTextUnder(letters, link.Rect);
                name ??= LinkTargetDescription(link);
                return new AccessibleLink(name, LinkTargetDescription(link), link);
            })
            .ToList();
    }


    /// <summary>
    /// The text of each tagged <c>/Link</c> element on <paramref name="page"/>,
    /// keyed by the annotation dictionary its <c>/OBJR</c> names (ISO 32000-2
    /// §14.7.5.3, §14.8.4.7.3).
    /// </summary>
    internal Dictionary<PdfDictionary, string> StructLinkTextByAnnotation(PdfDocument doc, int page)
    {
        EnsureStructModel();
        var byAnnot = new Dictionary<PdfDictionary, string>(ReferenceEqualityComparer.Instance);
        foreach (var (elementPage, element, _) in _structElements)
        {
            if (elementPage != page || element.RoleMappedType.TrimStart('/') != "Link")
                continue;
            string text = !string.IsNullOrWhiteSpace(element.ActualText) ? element.ActualText!
                : !string.IsNullOrWhiteSpace(element.AltText) ? element.AltText!
                : ResolveMcidText(doc, element);
            if (string.IsNullOrWhiteSpace(text))
                continue;
            foreach (var annot in ObjectReferences(doc, element.RawDictionary))
                byAnnot.TryAdd(annot, text);
        }
        return byAnnot;
    }


    internal static IEnumerable<PdfDictionary> ObjectReferences(PdfDocument doc, PdfDictionary element)
    {
        if (!element.TryGetValue("K", out var k))
            yield break;
        var kids = doc.Resolve(k);
        IEnumerable<PdfObject> items = kids is PdfArray array ? array : new[] { kids };
        foreach (var item in items)
        {
            if (doc.Resolve(item) is not PdfDictionary kid
                || kid.GetNameOrNull("Type") != "OBJR" || !kid.TryGetValue("Obj", out var obj))
                continue;
            if (doc.Resolve(obj) is PdfDictionary target)
                yield return target;
        }
    }


    internal static List<AccessibleComment> BuildAccessibleComments(IReadOnlyList<PdfAnnotation> annots) =>
        annots
            .Where(a => a.Subtype is not (PdfAnnotationSubtype.Link or PdfAnnotationSubtype.Popup
                or PdfAnnotationSubtype.Widget or PdfAnnotationSubtype.Unknown))
            .Where(a => !a.Flags.HasFlag(PdfAnnotationFlags.Hidden) && !a.Flags.HasFlag(PdfAnnotationFlags.NoView))
            .Where(a => !string.IsNullOrWhiteSpace(a.Contents))
            .OrderBy(a => a, ReadingOrder<PdfAnnotation>.By(a => a.Rect))
            .Select(a =>
            {
                string text = NormalizeWhitespace(a.Contents!);
                string? author = Clean(a.Author);
                string name = author != null ? $"Comment by {author}: {text}" : $"Comment: {text}";
                return new AccessibleComment(name, a.Subtype, a.Rect);
            }
)
            .ToList();


    /// <summary>
    /// The text whose glyph centres fall inside <paramref name="rect"/>, in
    /// reading order: what a sighted reader sees as the link's label.
    /// </summary>
    internal static string? TextUnder(IReadOnlyList<Letter>? letters, PdfRectangle rect)
    {
        if (letters == null || letters.Count == 0)
            return null;
        double left = Math.Min(rect.Left, rect.Right), right = Math.Max(rect.Left, rect.Right);
        double bottom = Math.Min(rect.Bottom, rect.Top), top = Math.Max(rect.Bottom, rect.Top);
        var inside = letters.Where(l =>
        {
            var g = l.GlyphRectangle;
            double cx = (g.Left + g.Right) / 2, cy = (g.Bottom + g.Top) / 2;
            return cx >= left && cx <= right && cy >= bottom && cy <= top;
        }).ToList();
        return inside.Count == 0 ? null : TextSelectionEngine.JoinText(ActualTextReading.Read(inside));
    }


    /// <summary>
    /// A link's name from the text under it. A table-of-contents link often
    /// covers only its page number ("6") or leader dots, which says nothing on
    /// its own; it is then named from the entry it ends, the text to its left
    /// on its line: "What's New, page 6" (#2477).
    /// </summary>
    internal static string? NameFromTextUnder(IReadOnlyList<Letter>? letters, PdfRectangle rect)
    {
        string? under = Clean(TextUnder(letters, rect));
        if (under == null || !IsPageNumberOrLeader(under))
            return under;

        string? entry = EntryTextLeftOf(letters!, rect);
        if (entry == null)
            return under;
        string number = string.Concat(under.Where(char.IsDigit));
        return number.Length > 0 ? $"{entry}, page {number}" : entry;
    }


    internal static bool IsPageNumberOrLeader(string text) =>
        text.All(c => char.IsDigit(c) || char.IsWhiteSpace(c) || IsLeaderChar(c));


    internal static bool IsLeaderChar(char c) => c is '.' or '\u2026' or '\u00B7' or '\u2024' or '_';


    /// <summary>
    /// The text that runs up to <paramref name="rect"/> from its left on the
    /// same line, without its leader: the glyphs whose centres sit within the
    /// rectangle's height, walked leftwards from the rectangle until a gap
    /// wider than two glyph heights (the next column, or the line's start).
    /// </summary>
    internal static string? EntryTextLeftOf(IReadOnlyList<Letter> letters, PdfRectangle rect)
    {
        double left = Math.Min(rect.Left, rect.Right);
        double bottom = Math.Min(rect.Bottom, rect.Top), top = Math.Max(rect.Bottom, rect.Top);
        var row = letters
            .Select(l => (Letter: l, Box: l.GlyphRectangle.Normalize()))
            .Where(x =>
            {
                double cx = (x.Box.Left + x.Box.Right) / 2, cy = (x.Box.Bottom + x.Box.Top) / 2;
                return cx < left && cy >= bottom && cy <= top;
            })
            .OrderByDescending(x => x.Box.Right)
            .ToList();

        var entry = new List<Letter>();
        double edge = left;
        // The tallest glyph so far stands for the line's size: a leader dot's
        // own box can be small.
        double em = Math.Max(1, top - bottom);
        foreach (var (letter, box) in row)
        {
            em = Math.Max(em, box.Top - box.Bottom);
            if (edge - box.Right > 2 * em)
                break;
            entry.Add(letter);
            edge = Math.Min(edge, box.Left);
        }
        if (entry.Count == 0)
            return null;

        entry.Reverse();
        string text = Clean(TextSelectionEngine.JoinText(ActualTextReading.Read(entry))) ?? string.Empty;
        int end = text.Length;
        while (end > 0 && (char.IsWhiteSpace(text[end - 1]) || IsLeaderChar(text[end - 1])))
            end--;
        return end == 0 ? null : text[..end];
    }


    internal static string LinkTargetDescription(PdfLink link) => link.Kind switch
    {
        PdfLinkKind.InternalDestination => $"Go to page {link.DestinationPage}",
        PdfLinkKind.ExternalUri => link.Uri ?? "External link",
        _ => $"Blocked link ({link.DangerousActionType})",
    };


    internal static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        return NormalizeWhitespace(text);
    }


    internal static bool SameRect(PdfRectangle a, PdfRectangle b) =>
        Math.Abs(Math.Min(a.Left, a.Right) - Math.Min(b.Left, b.Right)) < 0.01
        && Math.Abs(Math.Max(a.Left, a.Right) - Math.Max(b.Left, b.Right)) < 0.01
        && Math.Abs(Math.Min(a.Bottom, a.Top) - Math.Min(b.Bottom, b.Top)) < 0.01
        && Math.Abs(Math.Max(a.Bottom, a.Top) - Math.Max(b.Bottom, b.Top)) < 0.01;


    /// <summary>
    /// Top-to-bottom, then left-to-right, on the rectangle's top-left corner,
    /// with tops within 2 pt counted as one row.
    /// </summary>
    private sealed class ReadingOrder<T> : IComparer<T>
    {
        private readonly Func<T, PdfRectangle> _rect;

        internal ReadingOrder(Func<T, PdfRectangle> rect) => _rect = rect;

        public static ReadingOrder<T> By(Func<T, PdfRectangle> rect) => new(rect);

        public int Compare(T? x, T? y)
        {
            var a = _rect(x!);
            var b = _rect(y!);
            double topA = Math.Max(a.Top, a.Bottom), topB = Math.Max(b.Top, b.Bottom);
            if (Math.Abs(topA - topB) > 2)
                return topB.CompareTo(topA);
            return Math.Min(a.Left, a.Right).CompareTo(Math.Min(b.Left, b.Right));
        }
    }
}
