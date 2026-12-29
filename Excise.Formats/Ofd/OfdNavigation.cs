using System.Xml.Linq;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Formats.Shared;

namespace Excise.Formats.Ofd;

/// <summary>
/// Links and bookmarks. Their targets can be on later pages, so they are written once every page is there.
/// </summary>
internal sealed class OfdNavigation(PdfDocument document, DrawingBudget budget)
{
    private readonly Dictionary<string, (int Number, ContentTransform ToPage)> _pages = [];
    private readonly Dictionary<string, XElement> _bookmarks = [];
    private readonly List<(int Page, OfdLink Link)> _links = [];

    /// <param name="id">The page's number in the OFD document.</param>
    /// <param name="number">The PDF page, from 1.</param>
    /// <param name="toPage">From its coordinates to the PDF page's.</param>
    /// <param name="links">What there is to click on it.</param>
    public void AddPage(string? id, int number, ContentTransform toPage, IEnumerable<OfdLink> links)
    {
        if (id != null)
            _pages.TryAdd(id, (number, toPage));
        _links.AddRange(links.Select(link => (number, link)));
    }

    /// <summary>An outline entry in the PDF.</summary>
    internal sealed record Entry(PdfDictionary Dictionary, PdfReference Reference);

    /// <summary>Write the links of the OFD document, and add its bookmarks to <paramref name="outline"/>.</summary>
    public void Finish(OfdDocument source, List<Entry> outline)
    {
        foreach (var bookmark in source.Bookmarks)
        {
            if (bookmark.Text("Name") is { } name && bookmark.Child("Dest") is { } destination)
                _bookmarks.TryAdd(name, destination);
        }
        foreach (var (page, link) in _links)
            AddLink(page, link);
        outline.AddRange(source.Outlines.Children("OutlineElem").Select(ReadEntry));
    }

    // ── Actions ─────────────────────────────────────────────────────────────

    /// <summary>
    /// What an Action does, as PDF's /Dest or /A; null for one Excise does not follow: another file, sound
    /// and film. What a web address may do when it is clicked is the viewer's decision, as in any PDF.
    /// </summary>
    private (string Key, PdfObject Value)? Read(XElement action)
    {
        if (action.Child("Goto") is { } jump)
        {
            var destination = jump.Child("Dest") ?? (jump.Child("Bookmark").Text("Name") is { } name ? _bookmarks.GetValueOrDefault(name) : null);
            return destination != null && Destination(destination) is { } target ? ("Dest", target) : null;
        }
        if (action.Child("URI") is { } link && link.Text("URI") is { } address)
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out _) && link.Text("Base") is { } start)
                address = start + address;
            if (!Uri.TryCreate(address, UriKind.Absolute, out var absolute) || address[0] == '/' || absolute.IsFile)
                return null;
            var uri = new PdfDictionary();
            uri.SetName("S", "URI");
            uri.SetString("URI", address);
            return ("A", uri);
        }
        return null;
    }

    private PdfArray? Destination(XElement destination)
    {
        if (destination.Text("PageID") is not { } id || !_pages.TryGetValue(id, out var page) || document.GetPageReference(page.Number) is not { } reference)
            return null;
        double? left = MarkupNumbers.Read(destination.Text("Left")), top = MarkupNumbers.Read(destination.Text("Top"));
        var (x, y) = page.ToPage.TransformPoint(left ?? 0, top ?? 0);
        PdfObject Side(double? given, double value) => given == null ? PdfNull.Instance : new PdfReal(Math.Round(value, 2));
        switch (destination.Text("Type"))
        {
            case "Fit":
                return new PdfArray(reference, new PdfName("Fit"));
            case "FitH":
                return new PdfArray(reference, new PdfName("FitH"), Side(top, y));
            case "FitV":
                return new PdfArray(reference, new PdfName("FitV"), Side(left, x));
            case "FitR" when left != null && top != null:
                var (right, bottom) = page.ToPage.TransformPoint(destination.Number("Right", left.Value), destination.Number("Bottom", top.Value));
                return new PdfArray(reference, new PdfName("FitR"), Side(left, x), Side(top, bottom), Side(left, right), Side(top, y));
            default:
                return new PdfArray(reference, new PdfName("XYZ"), Side(left, x), Side(top, y),
                    destination.Number("Zoom", 0) is > 0 and var zoom ? new PdfReal(zoom) : PdfNull.Instance);
        }
    }

    private void AddLink(int page, OfdLink link)
    {
        if (Read(link.Action) is not var (key, value))
            return;
        var annotation = new PdfDictionary { [key] = value };
        annotation.SetName("Type", "Annot");
        annotation.SetName("Subtype", "Link");
        annotation["Rect"] = PdfArray.FromRectangle(link.Area.Left, link.Area.Top, link.Area.Right, link.Area.Bottom);
        annotation["Border"] = new PdfArray(new PdfInteger(0), new PdfInteger(0), new PdfInteger(0));
        annotation.SetInt("F", 4);
        var dictionary = document.GetPage(page).Dictionary;
        if (dictionary.GetOptional("Annots") is not PdfArray annotations)
            dictionary["Annots"] = annotations = new PdfArray();
        annotations.Add(document.AddIndirectObject(annotation));
    }

    // ── Bookmarks ───────────────────────────────────────────────────────────

    private Entry ReadEntry(XElement element)
    {
        budget.CountElement();
        budget.Enter();
        var dictionary = new PdfDictionary();
        dictionary.SetString("Title", element.Text("Title") ?? "");
        foreach (var action in element.Child("Actions").Children("Action"))
        {
            if (Read(action) is not var (key, value))
                continue;
            dictionary[key] = value;
            break;
        }
        var entry = new Entry(dictionary, document.AddIndirectObject(dictionary));
        var below = element.Children("OutlineElem").Select(ReadEntry).ToList();
        if (below.Count > 0)
            Join(entry, below, element.Flag("Expanded", true));
        budget.Leave();
        return entry;
    }

    /// <summary>Put the bookmarks in the PDF.</summary>
    public static void WriteOutline(PdfDocument document, List<Entry> entries)
    {
        if (entries.Count == 0)
            return;
        var root = new PdfDictionary();
        root.SetName("Type", "Outlines");
        var reference = document.AddIndirectObject(root);
        document.Catalog["Outlines"] = reference;
        Join(new Entry(root, reference), entries, isOpen: true);
    }

    private static void Join(Entry parent, List<Entry> entries, bool isOpen)
    {
        var shown = 0;
        for (var i = 0; i < entries.Count; i++)
        {
            var (dictionary, reference) = entries[i];
            dictionary["Parent"] = parent.Reference;
            if (i > 0)
                (entries[i - 1].Dictionary["Next"], dictionary["Prev"]) = (reference, entries[i - 1].Reference);
            shown += 1 + Math.Max(0, dictionary.GetDirectInt("Count", 0));
        }
        (parent.Dictionary["First"], parent.Dictionary["Last"]) = (entries[0].Reference, entries[^1].Reference);
        parent.Dictionary.SetInt("Count", isOpen ? shown : -shown);
    }
}
