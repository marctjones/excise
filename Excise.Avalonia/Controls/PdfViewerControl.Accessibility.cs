using Excise.Core.Document;
using Excise.Core.Text;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Accessibility support for the document content (issue #631): the tagged-PDF
/// structure tree's textual carriers for the current page — <c>/Alt</c>
/// alternative descriptions (figures/images contribute nothing to the
/// extractable text layer) and <c>/ActualText</c> replacement text
/// (ISO 32000-2 §14.9.4: the author-supplied text that assistive technology
/// should read <em>instead of</em> the raw glyphs, used where glyph
/// extraction is wrong — hyphenation rejoins, ligature or symbol
/// substitutions, stylized text) — and the role layer (headings, lists,
/// tables) with structure-based keyboard navigation.
///
/// <para>
/// Read-only over the one structure model, <see cref="PdfDocument.GetStructureTree"/>.
/// Replacement text is exposed as additional peers with a containment dedup
/// (see <see cref="GetAccessibleActualTexts"/>) so content is not announced twice.
/// </para>
/// </summary>
public partial class PdfViewerControl
{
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
    private IReadOnlyList<(int Page, PdfStructElement Element, int Parent)> _structElements =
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
    private IReadOnlyList<(int Page, PdfStructElement Element, int Parent)>? _structTextElements;
    private int _structTextPage = -1;
    private IReadOnlyList<string> _altTextCache = Array.Empty<string>();
    private IReadOnlyList<string> _actualTextCache = Array.Empty<string>();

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

    private void EnsureStructTextCaches()
    {
        EnsureStructModel();
        var doc = Document;
        int page = CurrentPage;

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
    private List<string> TextCarriersOn(int page, Func<PdfStructElement, string?> carrier) =>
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
    private List<string> OutermostActualTextsOn(int page)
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
    private int[] ActualTextCarriers()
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
    private Dictionary<int, (int Order, TextReplacement Text)> ActualTextByMcid(int page)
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
    private IReadOnlyList<string> FilterActualTextsAlreadyInPageText(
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

    private static string NormalizeWhitespace(string s) =>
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
        int page = CurrentPage;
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
        _structNodes is { } nodes && _structNavCursor >= 0 && _structNavCursor < nodes.Count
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
            if (node.Page >= 1 && node.Page <= (Document?.PageCount ?? 0)
                && node.Page != CurrentPage)
                CurrentPage = node.Page;

            // Tell assistive technology the accessible content the user is now
            // "on" changed, so it re-reads the role-peer set for this page.
            (global::Avalonia.Automation.Peers.ControlAutomationPeer.FromElement(this)
                as Excise.Avalonia.Automation.PdfViewerAutomationPeer)
                ?.NotifyPageTextChanged();
            return true;
        }

        return false; // already at the last (or first) matching element
    }

    private void EnsureStructModel()
    {
        var doc = Document;
        long version = RenderVersion;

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
    private static void Flatten(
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

    private IReadOnlyList<AccessibleStructNode> StructNodes()
    {
        EnsureStructModel();
        return _structNodes ??= BuildStructNodes(_structDocument!, _structElements);
    }

    private static List<AccessibleStructNode> BuildStructNodes(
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
    private static List<AccessibleStructNode> NumberSets(List<AccessibleStructNode> nodes)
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
    private static string ResolveMcidText(PdfDocument doc, PdfStructElement element)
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
    private static (AccessibleStructRole Role, int HeadingLevel) ClassifyStructRole(string type)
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
}

/// <summary>
/// A structurally significant element of a tagged PDF's structure tree, mapped
/// to an accessibility role for the automation peer tree and structure-based
/// keyboard navigation (issue #631).
/// </summary>
/// <param name="Role">The accessibility role.</param>
/// <param name="HeadingLevel">1–6 for <c>/H1</c>–<c>/H6</c>; 0 for a bare
/// <c>/H</c> or a non-heading role.</param>
/// <param name="Text">The element's text carrier (<c>/ActualText</c> then
/// <c>/Alt</c>), or empty when the tagged PDF supplies neither.</param>
/// <param name="Page">The 1-based page the element belongs to.</param>
internal readonly record struct AccessibleStructNode(
    AccessibleStructRole Role,
    int HeadingLevel,
    string Text,
    int Page)
{
    /// <summary>This node's index in the document-wide node list.</summary>
    public int Id { get; init; } = -1;

    /// <summary>The <see cref="Id"/> of the nearest enclosing node, or -1 (#2407).</summary>
    public int Parent { get; init; } = -1;

    /// <summary>1-based position among same-role siblings (list items, rows, cells), or 0.</summary>
    public int PositionInSet { get; init; }

    /// <summary>The number of same-role siblings, or 0.</summary>
    public int SizeOfSet { get; init; }
}

/// <summary>Accessibility roles mapped from PDF structure element types (#631).</summary>
internal enum AccessibleStructRole
{
    Generic,
    Heading,
    List,
    ListItem,
    Table,
    TableRow,
    TableHeaderCell,
    TableCell,
    Figure,
}
