using System.Text;
using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;

namespace Excise.Rendering.Tests.RendererMigration;

/// <summary>
/// One-page PDF fixtures for the renderer-migration safety net (#2386).
/// Every test in this folder states what a page must LOOK like, derived from
/// ISO 32000-2, never how the renderer gets there, so the tests keep passing
/// while the renderer's text and graphics state move into the walker.
/// Each expectation was checked against mutool, pdftocairo and Ghostscript;
/// where they disagree the test says so, and known excise defects are skipped
/// with their issue number.
/// </summary>
internal sealed class MigrationFixture
{
    private readonly List<(string Dict, byte[]? Stream)> _objects = new();

    public MigrationFixture(double width = 200, double height = 200)
    {
        Width = width;
        Height = height;
        // 1 catalog, 2 pages, 3 page; the content stream is added last.
        _objects.Add(("<< /Type /Catalog /Pages 2 0 R >>", null));
        _objects.Add(("<< /Type /Pages /Kids [3 0 R] /Count 1 >>", null));
        _objects.Add(("", null));
    }

    public double Width { get; }

    /// <summary>Extra catalog entries, such as <c>/OCProperties</c> or <c>/AcroForm</c>.</summary>
    public string CatalogExtra { get; set; } = "";

    public double Height { get; }

    /// <summary>Adds an object and returns its number.</summary>
    public int Add(string dict, byte[]? stream = null)
    {
        _objects.Add((dict, stream));
        return _objects.Count;
    }

    public int AddStream(string dict, string content) => Add(dict, Encoding.Latin1.GetBytes(content));

    /// <summary>A form XObject with the given content and extra dictionary entries.</summary>
    public int AddForm(string bbox, string content, string extra = "") =>
        AddStream($"<< /Type /XObject /Subtype /Form /BBox [{bbox}] {extra} >>", content);

    /// <summary>
    /// A Type 3 font whose glyphs are named g0..gN for codes 65.. ('A'..),
    /// each from <paramref name="charProcs"/>, under a 1/1000 font matrix.
    /// </summary>
    public int AddType3Font(string[] charProcs, double[] widths, string fontMatrix = "0.001 0 0 0.001 0 0",
        string bbox = "0 0 1000 1000", string extra = "")
    {
        var procRefs = new StringBuilder();
        var differences = new StringBuilder("65");
        for (var i = 0; i < charProcs.Length; i++)
        {
            var proc = AddStream("<< >>", charProcs[i]);
            procRefs.Append($" /g{i} {proc} 0 R");
            differences.Append($" /g{i}");
        }

        var w = string.Join(' ', widths.Select(x => x.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return Add($"<< /Type /Font /Subtype /Type3 /FontBBox [{bbox}] /FontMatrix [{fontMatrix}] " +
                   $"/CharProcs <<{procRefs} >> /Encoding << /Type /Encoding /Differences [{differences}] >> " +
                   $"/FirstChar 65 /LastChar {64 + charProcs.Length} /Widths [{w}] {extra} >>");
    }

    /// <summary>LiberationMono (every advance 600/1000 em) embedded as a simple TrueType font.</summary>
    public int AddEmbeddedMono(bool withWidths = true, bool symbolic = false)
    {
        var program = Add("<< >>", LoadFont("Excise.Rendering", "Resources", "StandardFonts", "LiberationMono-Regular.ttf"));
        var descriptor = Add($"<< /Type /FontDescriptor /FontName /MonoTest /Flags {(symbolic ? 5 : 33)} /FontBBox [-20 -300 620 900] " +
                             $"/ItalicAngle 0 /Ascent 830 /Descent -300 /CapHeight 660 /StemV 80 /FontFile2 {program} 0 R >>");
        var widths = withWidths ? $"/FirstChar 32 /LastChar 126 /Widths [{string.Join(' ', Enumerable.Repeat(600, 95))}]" : "";
        var encoding = symbolic ? "" : "/Encoding /WinAnsiEncoding";
        return Add($"<< /Type /Font /Subtype /TrueType /BaseFont /MonoTest {encoding} {widths} " +
                   $"/FontDescriptor {descriptor} 0 R >>");
    }

    /// <summary>
    /// DejaVuSans as a CIDFontType2 under Identity-H or Identity-V with an
    /// identity CID-to-GID map, so a two-byte code IS a DejaVuSans glyph id.
    /// </summary>
    public int AddIdentityType0(bool vertical = false, string widths = "/DW 1000", string cidToGid = "/CIDToGIDMap /Identity")
    {
        var program = Add("<< >>", LoadFont("Excise.Core.Tests", "Fixtures", "Fonts", "DejaVuSans.ttf"));
        var descriptor = Add("<< /Type /FontDescriptor /FontName /DejaVuTest /Flags 4 /FontBBox [-1021 -463 1793 1232] " +
                             $"/ItalicAngle 0 /Ascent 928 /Descent -236 /CapHeight 729 /StemV 80 /FontFile2 {program} 0 R >>");
        var cidFont = Add("<< /Type /Font /Subtype /CIDFontType2 /BaseFont /DejaVuTest " +
                          "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> " +
                          $"/FontDescriptor {descriptor} 0 R {cidToGid} {widths} >>");
        return Add($"<< /Type /Font /Subtype /Type0 /BaseFont /DejaVuTest /Encoding /Identity-{(vertical ? "V" : "H")} " +
                   $"/DescendantFonts [{cidFont} 0 R] >>");
    }

    public byte[] Build(string resources, string content, string pageExtra = "")
    {
        var contents = AddStream("<< >>", content);
        _objects[0] = ($"<< /Type /Catalog /Pages 2 0 R {CatalogExtra} >>", null);
        _objects[2] = ($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {Num(Width)} {Num(Height)}] " +
                       $"/Resources << {resources} >> /Contents {contents} 0 R {pageExtra} >>", null);

        using var ms = new MemoryStream();
        void W(string s)
        {
            var b = Encoding.Latin1.GetBytes(s);
            ms.Write(b, 0, b.Length);
        }

        W("%PDF-1.7\n");
        var offsets = new long[_objects.Count + 1];
        for (var i = 0; i < _objects.Count; i++)
        {
            offsets[i + 1] = ms.Position;
            var (dict, stream) = _objects[i];
            if (stream != null)
            {
                var close = dict.LastIndexOf(">>", StringComparison.Ordinal);
                dict = dict[..close] + $" /Length {stream.Length} " + dict[close..];
            }

            W($"{i + 1} 0 obj\n{dict}\n");
            if (stream != null)
            {
                W("stream\n");
                ms.Write(stream, 0, stream.Length);
                W("\nendstream\n");
            }

            W("endobj\n");
        }

        var xref = ms.Position;
        W($"xref\n0 {_objects.Count + 1}\n0000000000 65535 f \n");
        for (var n = 1; n <= _objects.Count; n++)
            W($"{offsets[n]:D10} 00000 n \n");
        W($"trailer\n<< /Root 1 0 R /Size {_objects.Count + 1} >>\nstartxref\n{xref}\n%%EOF\n");
        return ms.ToArray();
    }

    /// <summary>A page holding only <paramref name="content"/> and <paramref name="resources"/>.</summary>
    public static byte[] Page(string content, string resources = "", double width = 200, double height = 200) =>
        new MigrationFixture(width, height).Build(resources, content);

    public static SKBitmap Render(byte[] pdf, RenderOptions? options = null)
    {
        using var doc = PdfDocument.Open(pdf);
        return new SkiaRenderer().RenderPage(doc.GetPage(1),
            options ?? new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });
    }

    private static byte[] LoadFont(params string[] segments)
    {
        var path = TestRepoLayout.FindFile(segments)
            ?? throw new FileNotFoundException(TestRepoLayout.AbsenceReason("font fixture", Path.Combine(segments)));
        return File.ReadAllBytes(path);
    }

    private static string Num(double v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Pixel measurements in PDF units: every helper takes PDF (bottom-left) coordinates at 72 dpi.</summary>
internal static class Ink
{
    public static bool IsInk(SKColor c) => c.Red < 200 || c.Green < 200 || c.Blue < 200;

    public static bool IsRed(SKColor c) => c.Red > 180 && c.Green < 90 && c.Blue < 90;

    public static bool IsGreen(SKColor c) => c.Green > 100 && c.Red < 90 && c.Blue < 90;

    public static bool IsBlue(SKColor c) => c.Blue > 180 && c.Red < 90 && c.Green < 90;

    public static bool IsBlack(SKColor c) => c.Red < 80 && c.Green < 80 && c.Blue < 80;

    /// <summary>The pixel whose centre is nearest PDF point (x, y) on a page of the bitmap's height.</summary>
    public static SKColor At(SKBitmap bitmap, double pdfX, double pdfY, int dpi = 72)
    {
        var s = dpi / 72.0;
        var px = Math.Clamp((int)Math.Floor(pdfX * s), 0, bitmap.Width - 1);
        var py = Math.Clamp((int)Math.Floor(bitmap.Height - pdfY * s), 0, bitmap.Height - 1);
        return bitmap.GetPixel(px, py);
    }

    /// <summary>Bounds of matching pixels as a PDF-space rectangle (left, bottom, right, top), or null.</summary>
    public static (double Left, double Bottom, double Right, double Top)? Bounds(
        SKBitmap bitmap, Func<SKColor, bool>? match = null, int dpi = 72,
        (double Left, double Bottom, double Right, double Top)? within = null)
    {
        match ??= IsInk;
        var s0 = dpi / 72.0;
        var (x0, x1, y0, y1) = within is { } w
            ? ((int)Math.Ceiling(w.Left * s0), (int)Math.Floor(w.Right * s0), (int)Math.Ceiling(bitmap.Height - w.Top * s0), (int)Math.Floor(bitmap.Height - w.Bottom * s0))
            : (0, bitmap.Width, 0, bitmap.Height);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (var y = Math.Max(0, y0); y < Math.Min(bitmap.Height, y1); y++)
            for (var x = Math.Max(0, x0); x < Math.Min(bitmap.Width, x1); x++)
            {
                if (!match(bitmap.GetPixel(x, y))) continue;
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
            }

        if (maxX < 0) return null;
        var s = dpi / 72.0;
        return (minX / s, (bitmap.Height - maxY - 1) / s, (maxX + 1) / s, (bitmap.Height - minY) / s);
    }

    public static int Count(SKBitmap bitmap, Func<SKColor, bool>? match = null)
    {
        match ??= IsInk;
        var n = 0;
        for (var y = 0; y < bitmap.Height; y++)
            for (var x = 0; x < bitmap.Width; x++)
                if (match(bitmap.GetPixel(x, y))) n++;
        return n;
    }

    /// <summary>
    /// The left edges of the dark runs along PDF row <paramref name="pdfY"/>, in PDF units:
    /// where each glyph's ink starts on that scanline.
    /// </summary>
    public static List<double> RunStarts(SKBitmap bitmap, double pdfY, Func<SKColor, bool>? match = null, int dpi = 72)
    {
        match ??= IsInk;
        var s = dpi / 72.0;
        var py = Math.Clamp((int)Math.Floor(bitmap.Height - pdfY * s), 0, bitmap.Height - 1);
        var starts = new List<double>();
        var inside = false;
        for (var x = 0; x < bitmap.Width; x++)
        {
            var on = match(bitmap.GetPixel(x, py));
            if (on && !inside) starts.Add(x / s);
            inside = on;
        }

        return starts;
    }

    /// <summary>The top edges of the dark runs down PDF column <paramref name="pdfX"/>, as distances from the page top.</summary>
    public static List<double> ColumnRunStarts(SKBitmap bitmap, double pdfX, int dpi = 72)
    {
        var s = dpi / 72.0;
        var px = Math.Clamp((int)Math.Floor(pdfX * s), 0, bitmap.Width - 1);
        var starts = new List<double>();
        var inside = false;
        for (var y = 0; y < bitmap.Height; y++)
        {
            var on = IsInk(bitmap.GetPixel(px, y));
            if (on && !inside) starts.Add(y / s);
            inside = on;
        }

        return starts;
    }
}
