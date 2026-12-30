using System.Globalization;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Formats.Shared;

namespace Excise.Formats.Xps;

/// <summary>
/// Links and bookmarks. Their targets can be on later pages, so they are collected while the pages are
/// drawn and written at the end.
/// </summary>
internal sealed class XpsNavigation(PdfDocument document)
{
    /// <summary>XPS has levels 1 to 9. A damaged file with more is not followed without end.</summary>
    private const int MaxLevel = 32;

    private readonly record struct Target(int Page, double? Top);

    private sealed record Bookmark(string Title, int Level, Target? Target)
    {
        public List<Bookmark> Children { get; } = [];
    }

    private readonly Dictionary<string, Target> _pages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Document, string Name), Target> _names = [];
    private readonly Dictionary<string, Target> _anywhere = new(StringComparer.Ordinal);
    private readonly List<(int Page, XpsPlace Link, string Document, string Part)> _links = [];
    private readonly List<(string Title, int Level, string? Target, string Part, string Document)> _bookmarks = [];

    /// <param name="fixedDocument">The FixedDocument part the page is in.</param>
    /// <param name="part">The page's own part; null when it is missing.</param>
    /// <param name="number">The PDF page, from 1.</param>
    /// <param name="names">Its named elements.</param>
    /// <param name="links">Its links.</param>
    /// <param name="targets">The names the document lists for the page, for those the page does not place.</param>
    public void AddPage(string fixedDocument, string? part, int number, IEnumerable<XpsPlace> names, IEnumerable<XpsPlace> links, IEnumerable<string> targets)
    {
        foreach (var name in names)
            AddName(name.Value, new Target(number, name.Bounds.Bottom));
        foreach (var name in targets)
            AddName(name, new Target(number, null));
        // The document by itself, or with a name it does not have, is its first page.
        _pages.TryAdd(fixedDocument, new Target(number, null));
        if (part == null)
            return;
        _pages.TryAdd(part, new Target(number, null));
        foreach (var link in links)
            _links.Add((number, link, fixedDocument, part));

        void AddName(string name, Target target)
        {
            _names.TryAdd((fixedDocument, name), target);
            _anywhere.TryAdd(name, target);
        }
    }

    public void AddBookmark(string title, int level, string? target, string part, string fixedDocument) =>
        _bookmarks.Add((title, level, target, part, fixedDocument));

    public void Finish()
    {
        foreach (var (page, link, fixedDocument, part) in _links)
            AddLink(page, link, fixedDocument, part);
        AddOutline();
    }

    /// <summary>Where a reference goes in this document; null when it goes elsewhere or nowhere.</summary>
    private Target? Find(string? reference, string part, string fixedDocument)
    {
        if (reference?.Trim() is not { Length: > 0 } uri)
            return null;
        var hash = uri.IndexOf('#');
        if (hash >= 0)
        {
            var name = Uri.UnescapeDataString(uri[(hash + 1)..]);
            if (hash > 0 && ZipPackage.Resolve(part, uri) is { } inDocument && _names.TryGetValue((inDocument, name), out var named))
                return named;
            if (_names.TryGetValue((fixedDocument, name), out named) || _anywhere.TryGetValue(name, out named))
                return named;
            // "#5" is the fifth page.
            if (int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= 1 && number <= document.PageCount)
                return new Target(number, null);
        }
        return ZipPackage.Resolve(part, uri) is { } page && _pages.TryGetValue(page, out var whole) ? whole : null;
    }

    private void AddLink(int page, XpsPlace link, string fixedDocument, string part)
    {
        var annotation = new PdfDictionary();
        if (IsAbsolute(link.Value))
        {
            var action = new PdfDictionary();
            action.SetName("S", "URI");
            action.SetString("URI", link.Value.Trim());
            annotation["A"] = action;
        }
        else if (Find(link.Value, part, fixedDocument) is { } target && Destination(target) is { } destination)
        {
            annotation["Dest"] = destination;
        }
        else
        {
            return;
        }

        annotation.SetName("Type", "Annot");
        annotation.SetName("Subtype", "Link");
        annotation["Rect"] = PdfArray.FromRectangle(link.Bounds.Left, link.Bounds.Top, link.Bounds.Right, link.Bounds.Bottom);
        annotation["Border"] = new PdfArray(new PdfInteger(0), new PdfInteger(0), new PdfInteger(0));
        annotation.SetInt("F", 4);
        var dictionary = document.GetPage(page).Dictionary;
        if (dictionary.GetOptional("Annots") is not PdfArray annotations)
            dictionary["Annots"] = annotations = new PdfArray();
        annotations.Add(document.AddIndirectObject(annotation));
    }

    /// <summary>An address outside the document. What it may do when it is clicked is the viewer's decision, as in any PDF.</summary>
    private static bool IsAbsolute(string uri) =>
        !uri.TrimStart().StartsWith('/') && Uri.TryCreate(uri.Trim(), UriKind.Absolute, out var absolute) && absolute.Scheme != "pack";

    private PdfArray? Destination(Target target) =>
        document.GetPageReference(target.Page) is { } page
            ? new PdfArray(page, new PdfName("XYZ"), PdfNull.Instance, target.Top is { } top ? new PdfReal(top) : PdfNull.Instance, PdfNull.Instance)
            : null;

    private void AddOutline()
    {
        var top = new Bookmark("", 0, null);
        var open = new Stack<Bookmark>([top]);
        foreach (var (title, level, target, part, fixedDocument) in _bookmarks)
        {
            var bookmark = new Bookmark(title, Math.Clamp(level, 1, MaxLevel), Find(target, part, fixedDocument));
            while (open.Peek().Level >= bookmark.Level)
                open.Pop();
            open.Peek().Children.Add(bookmark);
            open.Push(bookmark);
        }
        if (top.Children.Count == 0)
            return;
        var root = new PdfDictionary();
        root.SetName("Type", "Outlines");
        var reference = document.AddIndirectObject(root);
        document.Catalog["Outlines"] = reference;
        AddChildren(top, root, reference);
    }

    /// <summary>Write the bookmarks under <paramref name="parent"/>, all open.</summary>
    /// <returns>How many show under it.</returns>
    private int AddChildren(Bookmark parent, PdfDictionary dictionary, PdfReference reference)
    {
        var shown = 0;
        PdfDictionary? before = null;
        PdfReference? beforeReference = null;
        foreach (var child in parent.Children)
        {
            var item = new PdfDictionary();
            item.SetString("Title", child.Title);
            item["Parent"] = reference;
            if (child.Target is { } target && Destination(target) is { } destination)
                item["Dest"] = destination;
            var itemReference = document.AddIndirectObject(item);
            if (before == null)
                dictionary["First"] = itemReference;
            else
                (before["Next"], item["Prev"]) = (itemReference, beforeReference!);
            shown += 1 + AddChildren(child, item, itemReference);
            (before, beforeReference) = (item, itemReference);
        }
        if (beforeReference != null)
        {
            dictionary["Last"] = beforeReference;
            dictionary.SetInt("Count", shown);
        }
        return shown;
    }
}
