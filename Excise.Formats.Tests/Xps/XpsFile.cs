using System.Globalization;
using System.IO.Compression;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Graphics;
using SkiaSharp;
using Excise.Formats.Xps;
using Excise.Formats.Shared;

namespace Excise.Formats.Tests.Xps;

/// <summary>Writes small XPS packages for the tests, so that no file with an unclear licence is needed.</summary>
internal sealed class XpsFile : IDisposable
{
    public const string Xps = "http://schemas.microsoft.com/xps/2005/06", Oxps = "http://schemas.openxps.org/oxps/v1.0";
    public const string FontPart = "/Resources/8B4D1C2E-0F3A-4B5C-9D6E-7F8091A2B3C4.odttf", PlainFontPart = "/Resources/sans.ttf";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"excise-xps-{Guid.NewGuid():N}");
    private readonly List<(string Name, byte[] Data)> _parts = [];
    private readonly List<string> _pages = [];

    public XpsFile(string ns = Xps)
    {
        Namespace = ns;
        Directory.CreateDirectory(_folder);
    }

    public string Namespace { get; }
    public string FilePath => Path.Combine(_folder, "document" + (Namespace == Oxps ? ".oxps" : ".xps"));

    /// <summary>Markup in the document structure part, such as an outline.</summary>
    public string? Outline { get; init; }

    public static byte[] SansFont(string style = "Regular")
    {
        using var resource = typeof(PdfDocument).Assembly.GetManifestResourceStream($"StandardFonts/LiberationSans-{style}.ttf")!;
        using var copy = new MemoryStream();
        resource.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>The font as Windows stores it: 32 bytes combined with the name, read from its last byte to its first.</summary>
    public static byte[] Obfuscate(byte[] font, string part)
    {
        var key = Convert.FromHexString(Path.GetFileNameWithoutExtension(part).Replace("-", ""));
        for (var i = 0; i < 32; i++)
            font[i] ^= key[15 - i % 16];
        return font;
    }

    public static byte[] Png(int width, int height, Func<int, int, SKColor> color)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                bitmap.SetPixel(x, y, color(x, y));
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>Red and green over blue and yellow.</summary>
    public static byte[] Quarters(int size = 240) => Png(size, size, (x, y) =>
        y < size / 2 ? (x < size / 2 ? SKColors.Red : SKColors.Lime) : (x < size / 2 ? SKColors.Blue : SKColors.Yellow));

    public XpsFile Part(string name, byte[] data)
    {
        _parts.Add((name, data));
        return this;
    }

    public XpsFile Without(string name)
    {
        _parts.RemoveAll(p => p.Name == name);
        return this;
    }

    public XpsFile Part(string name, string text) => Part(name, Encoding.UTF8.GetBytes(text));

    /// <summary>What a program that signs an XPS document adds, without real signatures: an empty origin part that lists them.</summary>
    public XpsFile Signed(int signatures)
    {
        const string Relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
        string List(IEnumerable<(string Type, string Target)> all) => $"<Relationships xmlns=\"{Relationships}\">" + string.Concat(all.Select((r, i) =>
            $"<Relationship Id=\"R{i}\" Type=\"{r.Type}\" Target=\"{r.Target}\"/>")) + "</Relationships>";
        var fixedRepresentation = Namespace == Xps ? "http://schemas.microsoft.com/xps/2005/06/fixedrepresentation" : "http://schemas.openxps.org/oxps/v1.0/fixedrepresentation";
        Part("/_rels/.rels", List([(fixedRepresentation, "/Documents.fdseq"), ($"{Relationships}/digital-signature/origin", "/package/services/digital-signature/origin.psdsor")]));
        Part("/package/services/digital-signature/origin.psdsor", "");
        Part("/package/services/digital-signature/_rels/origin.psdsor.rels", List(Enumerable.Range(1, signatures)
            .Select(i => ($"{Relationships}/digital-signature/signature", $"xml-signature/{i}.psdsxs"))));
        for (var i = 1; i <= signatures; i++)
            Part($"/package/services/digital-signature/xml-signature/{i}.psdsxs", "<Signature xmlns=\"http://www.w3.org/2000/09/xmldsig#\"/>");
        return this;
    }

    /// <summary>A page of 400 by 300 units with <paramref name="markup"/> on it.</summary>
    public XpsFile Page(string markup, double width = 400, double height = 300)
    {
        _pages.Add(string.Create(CultureInfo.InvariantCulture, $"""
            <FixedPage xmlns="{Namespace}" xmlns:x="{Namespace}{(Namespace == Xps ? "/resourcedictionary-key" : "/resourcedictionary-key")}"
              xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" Width="{width}" Height="{height}" xml:lang="en-US">{markup}</FixedPage>
            """));
        return this;
    }

    public XpsFile WithFont() => Part(FontPart, Obfuscate(SansFont(), FontPart));

    /// <summary>Write the package, and return where.</summary>
    public string Save(string linkTargets = "")
    {
        var relationships = Namespace == Xps ? "http://schemas.microsoft.com/xps/2005/06/" : "http://schemas.openxps.org/oxps/v1.0/";
        string Relationships(params (string Type, string Target)[] all) =>
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" + string.Concat(all.Select((r, i) =>
                $"<Relationship Id=\"R{i}\" Type=\"{(r.Type.Contains(':') ? r.Type : relationships + r.Type)}\" Target=\"{r.Target}\"/>")) + "</Relationships>";

        File.Delete(FilePath);
        using var zip = ZipFile.Open(FilePath, ZipArchiveMode.Create);
        void Add(string name, byte[] data)
        {
            using var stream = zip.CreateEntry(name.TrimStart('/')).Open();
            stream.Write(data);
        }
        void AddText(string name, string text) => Add(name, Encoding.UTF8.GetBytes(text));

        var given = _parts.Select(p => p.Name).ToHashSet();
        void AddUnlessGiven(string name, string text)
        {
            if (!given.Contains(name))
                AddText(name, text);
        }
        AddUnlessGiven("/[Content_Types].xml", """
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
            <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
            <Default Extension="fdseq" ContentType="application/vnd.ms-package.xps-fixeddocumentsequence+xml"/>
            <Default Extension="fdoc" ContentType="application/vnd.ms-package.xps-fixeddocument+xml"/>
            <Default Extension="fpage" ContentType="application/vnd.ms-package.xps-fixedpage+xml"/>
            <Default Extension="odttf" ContentType="application/vnd.ms-package.obfuscated-opentype"/>
            <Default Extension="ttf" ContentType="application/vnd.ms-opentype"/>
            <Default Extension="png" ContentType="image/png"/></Types>
            """);
        AddUnlessGiven("/_rels/.rels", Relationships(("fixedrepresentation", "/Documents.fdseq"),
            ("http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties", "docProps/core.xml")));
        AddUnlessGiven("/docProps/core.xml", """
            <cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/"
              xmlns:dcterms="http://purl.org/dc/terms/"><dc:title>Lease, first draft</dc:title><dc:creator>A. Writer</dc:creator>
              <dcterms:created>2026-12-01T10:30:00Z</dcterms:created></cp:coreProperties>
            """);
        AddUnlessGiven("/Documents.fdseq", $"<FixedDocumentSequence xmlns=\"{Namespace}\"><DocumentReference Source=\"Documents/1/FixedDocument.fdoc\"/></FixedDocumentSequence>");
        AddUnlessGiven("/Documents/1/FixedDocument.fdoc", $"<FixedDocument xmlns=\"{Namespace}\">" + string.Concat(_pages.Select((_, i) =>
            $"<PageContent Source=\"Pages/{i + 1}.fpage\">{(i == _pages.Count - 1 ? linkTargets : "")}</PageContent>")) + "</FixedDocument>");
        for (var i = 0; i < _pages.Count; i++)
        {
            AddUnlessGiven($"/Documents/1/Pages/{i + 1}.fpage", _pages[i]);
            AddUnlessGiven($"/Documents/1/Pages/_rels/{i + 1}.fpage.rels", Relationships([.. _parts
                .Where(p => p.Name.StartsWith("/Resources/", StringComparison.Ordinal)).Select(p => ("required-resource", p.Name))]));
        }
        if (Outline != null)
        {
            AddText("/Documents/1/_rels/FixedDocument.fdoc.rels", Relationships(("documentstructure", "Structure/DocStructure.struct")));
            AddText("/Documents/1/Structure/DocStructure.struct", $"""
                <DocumentStructure xmlns="{Namespace}/documentstructure"><DocumentStructure.Outline><DocumentOutline xml:lang="en-US">{Outline}</DocumentOutline></DocumentStructure.Outline></DocumentStructure>
                """);
        }
        foreach (var (name, data) in _parts)
            Add(name, data);
        return FilePath;
    }

    /// <summary>Convert it, save the PDF, and open that again, as the app does.</summary>
    public PdfDocument ToPdf(PackageLimits? limits = null, string linkTargets = "")
    {
        Save(linkTargets);
        using var document = XpsConverter.ToDocument(FilePath, ReadPicture, limits: limits);
        document.Save(PdfPath);
        return PdfDocument.Open(PdfPath);
    }

    public string PdfPath => Path.Combine(_folder, "document.pdf");

    /// <summary>A plain reader of pictures; the app has its own, which also reads TIFF.</summary>
    public static PackagePicture ReadPicture(byte[] file, string name)
    {
        using var bitmap = SKBitmap.Decode(file) ?? throw new InvalidDataException("Not a picture.");
        var rgb = new byte[bitmap.Width * bitmap.Height * 3];
        var alpha = new byte[bitmap.Width * bitmap.Height];
        for (var i = 0; i < alpha.Length; i++)
        {
            var color = bitmap.GetPixel(i % bitmap.Width, i / bitmap.Width);
            (rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2], alpha[i]) = (color.Red, color.Green, color.Blue, color.Alpha);
        }
        return new PackagePicture(PdfImage.FromRgb(bitmap.Width, bitmap.Height, rgb, alpha), null);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }
}
