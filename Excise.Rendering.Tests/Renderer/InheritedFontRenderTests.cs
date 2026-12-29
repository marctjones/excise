using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// Text drawn without a <c>Tf</c> of its own takes the font its content stream starts with
/// (#2813). Each page is compared with one that names the expected font at the text itself.
/// Ghostscript and mutool draw the same fonts; mutool alone differs for the soft mask, where
/// it takes the font at the paint.
/// </summary>
[Trait("Kind", "Unit")]
public class InheritedFontRenderTests
{
    private const string Fonts = "/Font << /A 6 0 R /B 7 0 R >>";
    private const string Text = "BT 20 40 Td (WAVE) Tj ET";
    private const string CmykPage = "/Group << /S /Transparency /CS /DeviceCMYK >>";

    [Theory]
    [InlineData("")]
    [InlineData(CmykPage)]
    public void AGroup_DrawsInTheFontAtItsInvocation(string pageGroup)
    {
        byte[] Build(string content, string text) => Pdf(pageGroup, content,
            $"{Fonts} /ExtGState << /H << /ca .5 >> >> /XObject << /X 8 0 R >>",
            Form("/Group << /S /Transparency >>", text));

        ShouldDrawAlike(Build("/A 36 Tf /H gs /X Do", Text), Build("/H gs /X Do", "/A 36 Tf " + Text));
    }

    [Fact]
    public void AGroupInAForm_FindsTheFontsOfTheForm()
    {
        byte[] Build(string groupResources) => Pdf(CmykPage, "/Y Do", "/XObject << /Y 9 0 R >>",
            Form("/Group << /S /Transparency >>" + groupResources, "/Q 36 Tf " + Text),
            Form("/Resources << /Font << /Q 6 0 R >> /ExtGState << /H << /ca .5 >> >> /XObject << /X 8 0 R >> >>", "/H gs /X Do"));

        ShouldDrawAlike(Build(""), Build("/Resources << /Font << /Q 6 0 R >> >>"));
    }

    [Fact]
    public void ATilingCell_StartsWithTheFontOfTheStreamThatSelectsIt()
    {
        // §8.7.3.3: the state at the start of the form the pattern is a resource of, not at the paint.
        byte[] Build(string cell) => Pdf("", "/A 36 Tf /X Do", $"{Fonts} /XObject << /X 9 0 R >>",
            Cell(cell),
            Form($"/Resources << {Fonts} /Pattern << /P 8 0 R >> >>", "/B 20 Tf /Pattern cs /P scn 0 0 200 100 re f"));

        ShouldDrawAlike(Build(Text), Build("/A 36 Tf " + Text));
    }

    [Fact]
    public void ATilingCellOfThePage_HasNoFontOfItsOwn()
    {
        using var page = Render(Pdf("", "/A 36 Tf /Pattern cs /P scn 0 0 200 100 re f",
            $"{Fonts} /Pattern << /P 8 0 R >>", Cell(Text)));

        InkIn(page, 0, 100).Should().Be(0);
    }

    [Fact]
    public void ASoftMaskGroup_DrawsInTheFontAtItsGs()
    {
        byte[] Build(string mask) => Pdf("", "/A 36 Tf /M gs /B 36 Tf 0 0 200 100 re f",
            $"{Fonts} /ExtGState << /M << /SMask << /S /Luminosity /G 8 0 R >> >> >>",
            Form("/Group << /S /Transparency /CS /DeviceGray >>", "1 g " + mask));

        ShouldDrawAlike(Build(Text), Build("/A 36 Tf " + Text));
    }

    [Fact]
    public void AFieldWithoutAFont_IsNotDrawnInTheLastFontOfThePage()
    {
        byte[] Build(string pageFont) => Pdf("/Annots [9 0 R]", $"BT /{pageFont} 12 Tf ET", Fonts, Form("", ""),
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (a) /F 4 /P 3 0 R /Rect [10 20 190 60] /V (WAVE iii) /DA (0 g) >>",
            $"/AcroForm << /Fields [9 0 R] /DR << {Fonts} >> >>");

        ShouldDrawAlike(Build("A"), Build("B"));
    }

    [Fact]
    public void AnAppearanceWithoutAFont_DrawsNoText()
    {
        using var page = Render(Pdf("/Annots [9 0 R]", "BT /A 36 Tf ET", Fonts, Form("", Text),
            "<< /Type /Annot /Subtype /Stamp /F 4 /P 3 0 R /Rect [0 0 200 100] /AP << /N 8 0 R >> >>"));

        InkIn(page, 0, 100).Should().Be(0);
    }

    [Fact]
    public void ATfWithoutAName_StillDrawsTheText()
    {
        using var page = Render(Pdf("", "BT 12 36 Tf 20 40 Td (WAVE) Tj ET", Fonts));

        InkIn(page, 0, 100).Should().BeGreaterThan(100);
    }

    private static void ShouldDrawAlike(byte[] actual, byte[] expected)
    {
        using var a = Render(actual);
        using var e = Render(expected);
        InkIn(e, 0, 100).Should().BeGreaterThan(50, "the expected page must show the text");
        a.Bytes.Should().Equal(e.Bytes);
    }

    private static SKBitmap Render(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 72 });
    }

    private static int InkIn(SKBitmap bitmap, int top, int bottom)
    {
        var count = 0;
        for (var y = top; y < bottom; y++)
            for (var x = 0; x < bitmap.Width; x++)
                if (bitmap.GetPixel(x, y).Red < 250)
                    count++;
        return count;
    }

    private static string Stream(string entries, string content) =>
        $"<< {entries} /Length {content.Length} >>\nstream\n{content}\nendstream";

    private static string Form(string entries, string content) =>
        Stream("/Type /XObject /Subtype /Form /BBox [0 0 200 100] " + entries, content);

    private static string Cell(string content) => Stream(
        "/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 200 100] /XStep 200 /YStep 100 /Resources << " + Fonts + " >>", content);

    private static byte[] Pdf(string page, string content, string resources, string object8 = "null", string object9 = "null", string catalog = "")
    {
        string[] bodies =
        [
            $"<< /Type /Catalog /Pages 2 0 R {catalog} >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R /Resources 5 0 R {page} >>",
            Stream("", content),
            $"<< {resources} >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Courier-Bold >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman >>",
            object8,
            object9,
        ];
        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < bodies.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(i + 1).Append(" 0 obj\n").Append(bodies[i]).Append("\nendobj\n");
        }

        var xref = pdf.Length;
        pdf.Append("xref\n0 ").Append(bodies.Length + 1).Append("\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append(offset.ToString("D10", System.Globalization.CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        pdf.Append("trailer\n<< /Size ").Append(bodies.Length + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF");
        return Encoding.Latin1.GetBytes(pdf.ToString());
    }
}
