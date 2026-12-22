using Avalonia;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The current page's content as the automation tree announces it: page text
/// line by line with the tagged structure (headings, lists, tables) spliced in
/// where its text sits (#2407), and the page's links and comments (#2406).
///
/// <para>
/// Read-only over what the viewer already loads: the reading-ordered letters
/// text selection uses, the per-page link and annotation caches hit-testing
/// uses, and the one structure model. Nothing here is computed until an
/// automation client asks.
/// </para>
/// </summary>
public partial class PdfViewerControl
{
    // Links and comments for one (document, page, content version, cached
    // lists). The cached lists are replaced when an annotation edit clears the
    // page caches, so their identity is part of the key.
    private object? _a11yAnnotDocument;
    private int _a11yAnnotPage = -1;
    private long _a11yAnnotRenderVersion = -1;
    private object? _a11yLinkSource;
    private object? _a11yAnnotSource;
    private bool _a11yCommentsShown;
    private IReadOnlyList<AccessibleLink> _a11yLinks = Array.Empty<AccessibleLink>();
    private IReadOnlyList<AccessibleComment> _a11yComments = Array.Empty<AccessibleComment>();
    // The page's visual lines with their content-space bounds (#2477), for the
    // reading-ordered letters and the structure model they were joined from.
    private object? _a11yLinesSource;
    private object? _a11yLinesStructure;
    private IReadOnlyList<(string Text, PdfRectangle? Bounds)> _a11yLines =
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
    /// Follow a link exactly as a click on it does: the same three events,
    /// so the host's link policy (#625: external links ask, dangerous ones
    /// are refused) is never forked.
    /// </summary>
    internal void ActivateLink(PdfLink link)
    {
        switch (link.Kind)
        {
            case PdfLinkKind.InternalDestination:
                LinkClicked?.Invoke(this, new LinkClickedEventArgs(link.DestinationPage));
                break;
            case PdfLinkKind.ExternalUri:
                ExternalLinkClicked?.Invoke(this, new ExternalLinkClickedEventArgs(link.Uri!));
                break;
            case PdfLinkKind.Dangerous:
                DangerousLinkClicked?.Invoke(this, new DangerousLinkClickedEventArgs(link.DangerousActionType!));
                break;
        }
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
    private IReadOnlyList<(string Text, PdfRectangle? Bounds)> AccessibleLines()
    {
        EnsureStructModel();
        if (Document == null || CurrentPage < 1 || CurrentPage > Document.PageCount)
            return Array.Empty<(string, PdfRectangle?)>();
        var letters = SinglePagePart.LoadedReadingOrderedLetters();
        if (letters == null || letters.Count == 0)
            return SplitLines(string.Join(" ", OutermostActualTextsOn(CurrentPage)))
                .Select(l => (l, (PdfRectangle?)null)).ToList();
        if (ReferenceEquals(letters, _a11yLinesSource) && ReferenceEquals(_structElements, _a11yLinesStructure))
            return _a11yLines;

        // #2607: a span's own /ActualText, under the structure tree's below.
        var read = ActualTextReading.Read(letters);
        IReadOnlyList<Letter> ordered = read;
        Func<Letter, TextReplacement?>? replacementOf = null;
        var replacements = ActualTextByMcid(CurrentPage);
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
        var doc = Document;
        int pageNumber = CurrentPage;
        if (doc == null || pageNumber < 1 || pageNumber > doc.PageCount
            || global::Avalonia.Controls.TopLevel.GetTopLevel(this) is not Visual root)
            return null;

        try
        {
            var page = doc.GetPage(pageNumber);
            var rect = contentRect is { } r
                ? PdfPageRect.FromContentPoints(pageNumber, r)
                : PdfPageRect.VisualPoints(pageNumber, 0, 0, page.VisualWidth, page.VisualHeight);

            Visual? surface;
            Rect local;
            if (ViewMode == PdfViewMode.Continuous)
            {
                surface = ContinuousPart.PageSurface(pageNumber);
                local = surface == null ? default : ContinuousPart.PageRectToSlot(page, rect);
            }
            else
            {
                surface = SinglePagePart.OverlayCanvas;
                local = SinglePagePart.PageRectToOverlay(page, rect);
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
        if (!IsEffectivelyVisible || global::Avalonia.Controls.TopLevel.GetTopLevel(this) is not Visual root
            || this.TransformToVisual(root) is not { } transform)
            return true;
        var viewport = new Rect(Bounds.Size).TransformToAABB(transform);
        return !viewport.Intersects(clientRect);
    }

    private static PdfRectangle Union(PdfRectangle a, PdfRectangle b) =>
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
    private static int AbsorbLines(string covered, IReadOnlyList<string> lines, int[] owner, int root)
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

    private static string CoveredText(AccessibleStructNode node, IReadOnlyList<AccessibleStructNode> pageNodes)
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

    private static string Squash(string s) =>
        string.Concat(s.Where(c => !char.IsWhiteSpace(c)));

    private static List<string> SplitLines(string text) =>
        text.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

    private void EnsureAccessibleAnnotations()
    {
        var doc = Document;
        int page = CurrentPage;
        if (doc == null || page < 1 || page > doc.PageCount)
        {
            _a11yAnnotDocument = null;
            _a11yLinks = Array.Empty<AccessibleLink>();
            _a11yComments = Array.Empty<AccessibleComment>();
            return;
        }

        var links = _pageCaches.Links(page);
        var annots = _pageCaches.Annotations(page);
        bool commentsShown = ShowAnnotations && ShowCommentAnnotations;
        if (ReferenceEquals(_a11yAnnotDocument, doc) && _a11yAnnotPage == page
            && _a11yAnnotRenderVersion == RenderVersion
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
        _a11yAnnotRenderVersion = RenderVersion;
        _a11yLinkSource = links;
        _a11yAnnotSource = annots;
        _a11yCommentsShown = commentsShown;
    }

    private List<AccessibleLink> BuildAccessibleLinks(
        PdfDocument doc, int page, IReadOnlyList<PdfLink> links, IReadOnlyList<PdfAnnotation> annots)
    {
        if (links.Count == 0)
            return new List<AccessibleLink>();

        var linkAnnots = annots.Where(a => a.Subtype == PdfAnnotationSubtype.Link).ToList();
        var structText = StructLinkTextByAnnotation(doc, page);
        var letters = SinglePagePart.LoadedReadingOrderedLetters();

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
    private Dictionary<PdfDictionary, string> StructLinkTextByAnnotation(PdfDocument doc, int page)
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

    private static IEnumerable<PdfDictionary> ObjectReferences(PdfDocument doc, PdfDictionary element)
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

    private static List<AccessibleComment> BuildAccessibleComments(IReadOnlyList<PdfAnnotation> annots) =>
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
            })
            .ToList();

    /// <summary>
    /// The text whose glyph centres fall inside <paramref name="rect"/>, in
    /// reading order: what a sighted reader sees as the link's label.
    /// </summary>
    private static string? TextUnder(IReadOnlyList<Letter>? letters, PdfRectangle rect)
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
    private static string? NameFromTextUnder(IReadOnlyList<Letter>? letters, PdfRectangle rect)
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

    private static bool IsPageNumberOrLeader(string text) =>
        text.All(c => char.IsDigit(c) || char.IsWhiteSpace(c) || IsLeaderChar(c));

    private static bool IsLeaderChar(char c) => c is '.' or '\u2026' or '\u00B7' or '\u2024' or '_';

    /// <summary>
    /// The text that runs up to <paramref name="rect"/> from its left on the
    /// same line, without its leader: the glyphs whose centres sit within the
    /// rectangle's height, walked leftwards from the rectangle until a gap
    /// wider than two glyph heights (the next column, or the line's start).
    /// </summary>
    private static string? EntryTextLeftOf(IReadOnlyList<Letter> letters, PdfRectangle rect)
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

    private static string LinkTargetDescription(PdfLink link) => link.Kind switch
    {
        PdfLinkKind.InternalDestination => $"Go to page {link.DestinationPage}",
        PdfLinkKind.ExternalUri => link.Uri ?? "External link",
        _ => $"Blocked link ({link.DangerousActionType})",
    };

    private static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        return NormalizeWhitespace(text);
    }

    private static bool SameRect(PdfRectangle a, PdfRectangle b) =>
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

        private ReadingOrder(Func<T, PdfRectangle> rect) => _rect = rect;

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

/// <summary>A link on the current page as the automation tree exposes it (#2406).</summary>
/// <param name="Name">What the link says: its <c>/Contents</c>, its tagged text, or the text under it.</param>
/// <param name="Target">Where it goes, for the help text.</param>
/// <param name="Link">The link a click would follow.</param>
internal readonly record struct AccessibleLink(string Name, string Target, PdfLink Link);

/// <summary>A comment on the current page as the automation tree exposes it (#2406).</summary>
/// <param name="Name">"Comment by {author}: {text}", or "Comment: {text}" without an author.</param>
/// <param name="Subtype">The annotation kind (note, highlight, …).</param>
/// <param name="Rect">Where it is on the page, content-stream points (#2477).</param>
internal readonly record struct AccessibleComment(string Name, PdfAnnotationSubtype Subtype, PdfRectangle Rect);

/// <summary>
/// One item of the page text (#2407): a line, or a structure element that
/// holds the lines its text covers.
/// </summary>
/// <param name="Line">The line's text, or empty for a structure element.</param>
/// <param name="Node">The structure element, or null for a line.</param>
/// <param name="Bounds">Where it is on the page, content-stream points, or null when
/// that is not known (#2477).</param>
internal readonly record struct AccessibleTextItem(string Line, AccessibleStructNode? Node, PdfRectangle? Bounds);
