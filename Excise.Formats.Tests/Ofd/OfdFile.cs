using System.Formats.Asn1;
using System.IO.Compression;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Formats.Shared;
using SkiaSharp;
using Excise.Formats.Ofd;

namespace Excise.Formats.Tests.Ofd;

/// <summary>Writes small OFD documents for the tests, so that no file with personal data or an unclear licence is needed.</summary>
internal sealed class OfdFile : IDisposable
{
    public const string Namespace = "http://www.ofdspec.org/2016";

    /// <summary>The fonts every document has: 1 is embedded, 2 and 3 are only named.</summary>
    private const string Fonts = """
        <ofd:Fonts><ofd:Font ID="1" FontName="Liberation Sans"><ofd:FontFile>sans.ttf</ofd:FontFile></ofd:Font>
        <ofd:Font ID="2" FontName="宋体" FamilyName="宋体"/><ofd:Font ID="3" FontName="Times New Roman"/></ofd:Fonts>
        """;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"excise-ofd-{Guid.NewGuid():N}");
    private readonly List<(string Name, byte[] Data)> _parts = [];
    private readonly List<string> _pages = [];

    public OfdFile() => Directory.CreateDirectory(_folder);

    public string FilePath => Path.Combine(_folder, "document.ofd");
    public string PdfPath => Path.Combine(_folder, "document.pdf");

    /// <summary>More elements in the DocBody, and in the document's CommonData and Document elements.</summary>
    public string Body { get; init; } = "";
    public string Common { get; init; } = "";
    public string Document { get; init; } = "";

    /// <summary>More groups of resources.</summary>
    public string Resources { get; init; } = "";
    public string XmlNamespace { get; init; } = Namespace;

    public static byte[] SansFont()
    {
        using var resource = typeof(PdfDocument).Assembly.GetManifestResourceStream("StandardFonts/LiberationSans-Regular.ttf")!;
        using var copy = new MemoryStream();
        resource.CopyTo(copy);
        return copy.ToArray();
    }

    public static byte[] Picture(int width, int height, Func<int, int, SKColor> color, SKEncodedImageFormat format = SKEncodedImageFormat.Png)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                bitmap.SetPixel(x, y, color(x, y));
        }
        using var data = bitmap.Encode(format, 100);
        return data.ToArray();
    }

    /// <summary>Red and green over blue and yellow.</summary>
    public static byte[] Quarters() => Picture(80, 80, (x, y) =>
        y < 40 ? (x < 40 ? SKColors.Red : SKColors.Lime) : (x < 40 ? SKColors.Blue : SKColors.Yellow));

    /// <summary>The part of an electronic seal that matters here: its picture, in structures inside each other.</summary>
    public static byte[] Seal(string type, byte[] picture)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                writer.WriteCharacterString(UniversalTagNumber.IA5String, "ES");
                writer.WriteInteger(4);
            }
            using (writer.PushSequence())
            {
                writer.WriteCharacterString(UniversalTagNumber.IA5String, type);
                writer.WriteOctetString(picture);
                writer.WriteInteger(20);
                writer.WriteInteger(20);
            }
        }
        return writer.Encode();
    }

    public OfdFile Part(string name, byte[] data)
    {
        _parts.Add((name, data));
        return this;
    }

    /// <summary>An XML part. The prefix ofd is declared on its first element.</summary>
    public OfdFile Part(string name, string xml) => Part(name, Encoding.UTF8.GetBytes(Declare(xml)));

    private string Declare(string xml)
    {
        var end = xml.IndexOfAny([' ', '>', '/'], 1);
        return $"{xml[..end]} xmlns:ofd=\"{XmlNamespace}\"{xml[end..]}";
    }

    /// <summary>A page of 100 by 100 millimetres, with objects in a layer.</summary>
    public OfdFile Page(string objects, string more = "")
    {
        _pages.Add($"<ofd:Page>{more}<ofd:Content><ofd:Layer ID=\"100\">{objects}</ofd:Layer></ofd:Content></ofd:Page>");
        return this;
    }

    /// <summary>Write the package, and return where.</summary>
    public string Save()
    {
        File.Delete(FilePath);
        using var zip = ZipFile.Open(FilePath, ZipArchiveMode.Create);
        void Add(string name, byte[] data)
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(data);
        }
        void AddUnlessGiven(string name, Func<byte[]> data)
        {
            if (!_parts.Exists(p => p.Name == name))
                Add(name, data());
        }
        void AddText(string name, string text) => AddUnlessGiven(name, () => Encoding.UTF8.GetBytes(Declare(text)));

        AddText("OFD.xml", $"""
            <ofd:OFD Version="1.0" DocType="OFD"><ofd:DocBody><ofd:DocInfo><ofd:Title>Lease, first draft</ofd:Title><ofd:Author>A. Writer</ofd:Author>
            <ofd:CreationDate>2026-12-01</ofd:CreationDate></ofd:DocInfo><ofd:DocRoot>Doc_0/Document.xml</ofd:DocRoot>{Body}</ofd:DocBody></ofd:OFD>
            """);
        AddText("Doc_0/Document.xml", $"""
            <ofd:Document><ofd:CommonData><ofd:PageArea><ofd:PhysicalBox>0 0 100 100</ofd:PhysicalBox></ofd:PageArea><ofd:PublicRes>PublicRes.xml</ofd:PublicRes>{Common}</ofd:CommonData>
            <ofd:Pages>{string.Concat(_pages.Select((_, i) => $"<ofd:Page ID=\"{i + 11}\" BaseLoc=\"Pages/Page_{i}/Content.xml\"/>"))}</ofd:Pages>{Document}</ofd:Document>
            """);
        AddText("Doc_0/PublicRes.xml", $"""
            <ofd:Res BaseLoc="Res">{Fonts}<ofd:MultiMedias><ofd:MultiMedia ID="5" Type="Image"><ofd:MediaFile>quarters.png</ofd:MediaFile></ofd:MultiMedia></ofd:MultiMedias>{Resources}</ofd:Res>
            """);
        AddUnlessGiven("Doc_0/Res/sans.ttf", SansFont);
        AddUnlessGiven("Doc_0/Res/quarters.png", Quarters);
        for (var i = 0; i < _pages.Count; i++)
            AddText($"Doc_0/Pages/Page_{i}/Content.xml", _pages[i]);
        foreach (var (name, data) in _parts)
            Add(name, data);
        return FilePath;
    }

    /// <summary>Convert it, save the PDF, and open that again, as the app does.</summary>
    public PdfDocument ToPdf(PackageLimits? limits = null)
    {
        Save();
        using (var document = OfdConverter.ToDocument(FilePath, ReadPicture, limits: limits))
            document.Save(PdfPath);
        return PdfDocument.Open(PdfPath);
    }

    /// <summary>A plain reader of pictures; the app has its own, which also reads TIFF.</summary>
    public static PackagePicture ReadPicture(byte[] file, string name)
    {
        using var bitmap = SKBitmap.Decode(file) ?? throw new InvalidDataException("Not a picture.");
        var pixels = bitmap.Pixels;
        var rgb = pixels.SelectMany(p => new[] { p.Red, p.Green, p.Blue }).ToArray();
        return new PackagePicture(PdfImage.FromRgb(bitmap.Width, bitmap.Height, rgb, [.. pixels.Select(p => p.Alpha)]), null);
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
