using System.Xml.Linq;
using Excise.Core;
using Excise.Core.Graphics;
using Excise.Formats.Shared;

namespace Excise.Formats.Ofd;

/// <summary>A page as its document lists it.</summary>
/// <param name="Id">Its number, which links and seals name.</param>
/// <param name="Part">Its file; null when the location leads nowhere.</param>
internal sealed record OfdPage(string? Id, string? Part);

/// <summary>Where on a page a seal is.</summary>
/// <param name="Signature">The signature's own file.</param>
/// <param name="PageId">The page.</param>
/// <param name="Box">The whole seal, on the page.</param>
/// <param name="Visible">The part of it that shows, counted from the seal's corner; null for all of it.</param>
internal sealed record OfdStamp(string Signature, string PageId, PageBounds Box, PageBounds? Visible);

/// <summary>One document of an OFD file, which can hold more than one: its pages, and what belongs to all of them.</summary>
internal sealed class OfdDocument
{
    /// <summary>A4 upright, for a document that does not say its size.</summary>
    private static readonly PageBounds DefaultArea = new(0, 0, 210, 297);

    /// <summary>The largest page side, in millimetres: a page of a kilometre is damage, not a drawing.</summary>
    private const double MaxSide = 1_000_000;

    private readonly OfdPackage _package;
    private readonly XElement _root;
    private readonly Dictionary<string, (string Part, string? ZOrder)> _templates = [];
    private readonly Dictionary<string, Sheet> _templateSheets = [];

    private OfdDocument(OfdPackage package, XElement body, string part)
    {
        (_package, Body, Part) = (package, body, part);
        Folder = part[..(part.LastIndexOf('/') + 1)];
        _root = package.ReadXml(part);
        var common = _root.Child("CommonData");
        foreach (var location in common.Children("PublicRes").Concat(common.Children("DocumentRes")))
            AddResources(Resources, location.Value, part);
        foreach (var template in common.Children("TemplatePage"))
        {
            if (template.Text("ID") is { } id && package.Find(part, template.Text("BaseLoc")) is { } file)
                _templates.TryAdd(id, (file, template.Text("ZOrder")));
        }
        Pages = [.. _root.Child("Pages").Children("Page").Select(p => new OfdPage(p.Text("ID"), package.Find(part, p.Text("BaseLoc"))))];
        Area = AreaOf(common.Child("PageArea"));
    }

    /// <summary>The DocBody element that lists the document.</summary>
    public XElement Body { get; }

    /// <summary>The document's own file, and the folder it is in.</summary>
    public string Part { get; }
    public string Folder { get; }
    public OfdResources Resources { get; } = new(null);
    public IReadOnlyList<OfdPage> Pages { get; }
    public XElement? Outlines => _root.Child("Outlines");
    public IEnumerable<XElement> Bookmarks => _root.Child("Bookmarks").Children("Bookmark");
    private PageBounds? Area { get; }

    /// <summary>The documents in the file, in order.</summary>
    /// <exception cref="InvalidDataException">There is none.</exception>
    public static List<OfdDocument> ReadAll(OfdPackage package)
    {
        var documents = new List<OfdDocument>();
        foreach (var body in package.ReadXml("/OFD.xml").Children("DocBody"))
        {
            if (Root(package, body) is { } part)
                documents.Add(new OfdDocument(package, body, part));
        }
        return documents.Count > 0 ? documents : throw new InvalidDataException("The file has no document.");
    }

    /// <summary>The document's file: of its versions the current one, or the one the body names.</summary>
    private static string? Root(OfdPackage package, XElement body)
    {
        var current = body.Child("Versions").Children("Version").FirstOrDefault(v => v.Flag("Current", false));
        if (package.Find("/", current.Text("BaseLoc")) is { } version && Optional(package, version) is { } root
            && package.Find(version, root.ChildText("DocRoot")) is { } versioned)
            return versioned;
        return package.Find("/", body.ChildText("DocRoot"));
    }

    private static XElement? Optional(OfdPackage package, string part)
    {
        try
        {
            return package.ReadXml(part);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not PackageLimitException)
        {
            return null;
        }
    }

    /// <summary>A file the document names, as XML; null when it is missing or damaged, since the pages show without it.</summary>
    public (XElement Root, string Part)? ReadOptional(string basePart, string? location) =>
        _package.Find(basePart, location, Folder) is { } part && Optional(_package, part) is { } root ? (root, part) : null;

    /// <summary>A file named in the document's main one, such as "Annotations" or "Attachments".</summary>
    public (XElement Root, string Part)? ReadOptional(string name) => ReadOptional(Part, _root.ChildText(name));

    private void AddResources(OfdResources resources, string location, string basePart)
    {
        if (_package.Find(basePart, location, Folder) is not { } part)
            return;
        try
        {
            resources.Add(_package, part, Folder);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not PackageLimitException)
        {
            // What needs the resources says so, or does without.
        }
    }

    // ── Pages ───────────────────────────────────────────────────────────────

    /// <summary>A page's markup, or a template's, and what it can use.</summary>
    public sealed record Sheet(XElement Root, OfdResources Resources);

    /// <exception cref="InvalidDataException">The page is missing or damaged.</exception>
    public Sheet ReadPage(string part)
    {
        var root = _package.ReadXml(part);
        var own = root.Children("PageRes").ToList();
        if (own.Count == 0)
            return new Sheet(root, Resources);
        var resources = new OfdResources(Resources);
        foreach (var location in own)
            AddResources(resources, location.Value, part);
        return new Sheet(root, resources);
    }

    /// <summary>The page's templates, and whether they go behind the page, amid it or before it.</summary>
    /// <exception cref="InvalidDataException">A template is damaged.</exception>
    public IEnumerable<(Sheet Template, int Order)> Templates(XElement page)
    {
        foreach (var use in page.Children("Template"))
        {
            if (use.Text("TemplateID") is not { } id || !_templates.TryGetValue(id, out var template))
                continue;
            if (!_templateSheets.TryGetValue(id, out var sheet))
                _templateSheets[id] = sheet = ReadPage(template.Part);
            yield return (sheet, Order(use.Text("ZOrder") ?? template.ZOrder, 0));
        }
    }

    /// <summary>0 for the background, 1 for the body and 2 for the foreground.</summary>
    public static int Order(string? name, int otherwise) => name switch { "Background" => 0, "Body" => 1, "Foreground" => 2, _ => otherwise };

    /// <summary>The page's size: its own, a template's or the document's.</summary>
    public PageBounds AreaOfPage(XElement? page)
    {
        if (AreaOf(page.Child("Area")) is { } own)
            return own;
        foreach (var use in page.Children("Template"))
        {
            if (use.Text("TemplateID") is { } id && _templates.TryGetValue(id, out var template) && AreaOf(Optional(_package, template.Part).Child("Area")) is { } area)
                return area;
        }
        return Area ?? DefaultArea;
    }

    private static PageBounds? AreaOf(XElement? area) =>
        OfdXml.Box(area.ChildText("PhysicalBox")) is { Width: > 0 and <= MaxSide, Height: > 0 and <= MaxSide } box ? box : null;

    // ── Signatures ──────────────────────────────────────────────────────────

    /// <summary>The files of the document's signatures. A seal is a signature with a picture.</summary>
    public List<string> Signatures()
    {
        if (_package.Find("/", Body.ChildText("Signatures"), Folder) is not { } list || Optional(_package, list) is not { } root)
            return [];
        return [.. root.Children("Signature").Select(s => _package.Find(list, s.Text("BaseLoc"), Folder)).OfType<string>()];
    }

    public IEnumerable<OfdStamp> Stamps(string signature)
    {
        foreach (var stamp in Optional(_package, signature).Child("SignedInfo").Children("StampAnnot"))
        {
            if (stamp.Text("PageRef") is { } page && OfdXml.Box(stamp.Text("Boundary")) is { Width: > 0, Height: > 0 } box)
                yield return new OfdStamp(signature, page, box, OfdXml.Box(stamp.Text("Clip")));
        }
    }
}
