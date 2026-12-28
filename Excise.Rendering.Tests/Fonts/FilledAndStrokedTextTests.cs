using System.Globalization;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Fonts;

/// <summary>
/// Text that is filled and stroked in one color (Tr 2) is how simulated bold is
/// written. Its stroke has to follow the outline that was filled: when the two came
/// from different scalers, one of them hinted, light arcs showed between them.
/// </summary>
[Trait("Kind", "Unit")]
public class FilledAndStrokedTextTests
{
    private const int Dpi = 96;
    private const int Finer = 8;

    // Simple text shows one byte per glyph, Type0 text the glyph ids themselves
    // (DejaVuSans keeps ASCII order, 29 below the character code). Widths that differ
    // from the font's own do not matter here.
    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public void FillAndStrokeInOneColor_LeaveNoLightInsideTheLetters(bool type0, int lineWidth)
    {
        var path = TestRepoLayout.FindFile("Excise.Core.Tests", "Fixtures", "Fonts", "DejaVuSans.ttf");
        Assert.SkipWhen(path == null, "DejaVuSans.ttf fixture missing.");
        var pdf = Pdf(File.ReadAllBytes(path!), type0, lineWidth);

        using var page = Render(pdf, Dpi);
        // At eight times the size a hinted outline and the true one are practically the
        // same, so this says which pixels lie wholly inside the letters.
        using var fine = Render(pdf, Dpi * Finer);

        int inside = 0, light = 0;
        for (var y = 0; y < page.Height; y++)
            for (var x = 0; x < page.Width; x++)
            {
                if (!IsWhollyBlack(fine, x * Finer, y * Finer))
                    continue;
                inside++;
                if (page.GetPixel(x, y).Red > 80)
                    light++;
            }

        inside.Should().BeGreaterThan(1000, "the letters are drawn");
        light.Should().Be(0, "the stroke meets the fill everywhere along the outline");
    }

    private static bool IsWhollyBlack(SKBitmap fine, int left, int top)
    {
        for (var y = top; y < top + Finer; y++)
            for (var x = left; x < left + Finer; x++)
                if (x >= fine.Width || y >= fine.Height || fine.GetPixel(x, y).Red > 8)
                    return false;
        return true;
    }

    private static SKBitmap Render(byte[] pdf, int dpi)
    {
        using var document = PdfDocument.Open(pdf);
        return new SkiaRenderer().RenderPage(
            document.GetPage(1), new RenderOptions { Dpi = dpi, BackgroundColor = SKColors.White });
    }

    private static byte[] Pdf(byte[] ttf, bool type0, int lineWidth)
    {
        const string text = "BoldSage";
        var shown = string.Concat(text.Select(c => type0
            ? (c - 29).ToString("X4", CultureInfo.InvariantCulture)
            : ((int)c).ToString("X2", CultureInfo.InvariantCulture)));
        const string descriptor = "/FontDescriptor 6 0 R";
        var widths = string.Join(' ', Enumerable.Repeat("700", 95));

        var objects = new List<(string Dictionary, byte[]? Stream)>
        {
            ("/Type /Catalog /Pages 2 0 R", null),
            ("/Type /Pages /Kids [3 0 R] /Count 1", null),
            ("/Type /Page /Parent 2 0 R /MediaBox [0 0 360 90] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >>", null),
            ("", Encoding.ASCII.GetBytes($"0 g 0 G {lineWidth} w 2 Tr BT /F1 60 Tf 10 25 Td <{shown}> Tj ET")),
            (type0
                ? "/Type /Font /Subtype /Type0 /BaseFont /Test /Encoding /Identity-H /DescendantFonts [8 0 R]"
                : $"/Type /Font /Subtype /TrueType /BaseFont /Test /Encoding /WinAnsiEncoding /FirstChar 32 /LastChar 126 /Widths [{widths}] {descriptor}", null),
            ("/Type /FontDescriptor /FontName /Test /Flags 32 /FontBBox [-1200 -500 2500 1200] /ItalicAngle 0 "
                + "/Ascent 900 /Descent -250 /CapHeight 700 /StemV 90 /FontFile2 7 0 R", null),
            ($"/Length1 {ttf.Length}", ttf),
            ("/Type /Font /Subtype /CIDFontType2 /BaseFont /Test /DW 700 /CIDToGIDMap /Identity "
                + $"/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> {descriptor}", null),
        };

        using var output = new MemoryStream();
        void Write(string s) => output.Write(Encoding.ASCII.GetBytes(s));
        Write("%PDF-1.7\n");
        var offsets = new List<long>();
        foreach (var (dictionary, stream) in objects)
        {
            offsets.Add(output.Position);
            Write($"{offsets.Count} 0 obj\n<< {dictionary}{(stream == null ? "" : $" /Length {stream.Length}")} >>\n");
            if (stream != null)
            {
                Write("stream\n");
                output.Write(stream);
                Write("\nendstream\n");
            }
            Write("endobj\n");
        }
        var xref = output.Position;
        Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            Write($"{offset:D10} 00000 n \n");
        Write($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return output.ToArray();
    }
}
