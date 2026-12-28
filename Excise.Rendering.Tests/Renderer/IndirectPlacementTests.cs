using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// A form or a tiling pattern is drawn in the same place whether its /Matrix, /BBox and steps are written in
/// its dictionary or are objects of their own (ISO 32000-2 §7.3.10).
/// </summary>
[Trait("Kind", "Unit")]
public class IndirectPlacementTests
{
    private const string Form = "/Type /XObject /Subtype /Form";
    private const string Tiling = "/PatternType 1 /PaintType 1 /TilingType 1";

    [Theory]
    [InlineData(Form, "/Matrix 6 0 R /BBox 7 0 R")]
    [InlineData(Form, "/Matrix [8 0 R 0 0 8 0 R 9 0 R 10 0 R] /BBox [0 0 9 0 R 9 0 R]")]
    [InlineData(Form + " /Group << /S /Transparency >>", "/Matrix 6 0 R /BBox 7 0 R")]
    [InlineData(Tiling, "/Matrix 6 0 R /BBox 7 0 R /XStep 10 0 R /YStep 9 0 R")]
    [InlineData(Tiling, "/Matrix [8 0 R 0 0 8 0 R 9 0 R 10 0 R] /BBox [0 0 9 0 R 9 0 R] /XStep 10 0 R /YStep 9 0 R")]
    public void IndirectPlacement_DrawsAsADirectOne(string kind, string placement)
    {
        const string direct = "/Matrix [2 0 0 2 20 30] /BBox [0 0 20 20] /XStep 30 /YStep 20";
        using var expected = Render(kind, direct);
        using var actual = Render(kind, placement);

        expected.GetPixel(30, 100 - 40).Should().Be(new SKColor(255, 0, 0), "the square starts at 20, 30");
        expected.GetPixel(70, 100 - 40).Should().Be(SKColors.White, "/BBox clips the square at 60");
        actual.Bytes.Should().Equal(expected.Bytes);
    }

    private static SKBitmap Render(string kind, string placement)
    {
        const string page = "/Pattern cs /X scn 0 0 100 100 re f";
        const string square = "1 0 0 rg 0 0 50 50 re f";
        var content = kind == Tiling ? page : "/X Do";
        var category = kind == Tiling ? "Pattern" : "XObject";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R "
                + $"/Resources << /{category} << /X 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            $"<< {kind} {placement} /Resources << >> /Length {square.Length} >>\nstream\n{square}\nendstream",
            "[2 0 0 2 20 30]", "[0 0 20 20]", "2", "20", "30",
        ];

        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        foreach (var body in objects)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{offsets.Count} 0 obj\n{body}\nendobj\n");
        }

        var start = pdf.Length;
        pdf.Append($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer << /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF");

        using var doc = PdfDocument.Open(Encoding.ASCII.GetBytes(pdf.ToString()));
        return new SkiaRenderer().RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 72 });
    }
}
