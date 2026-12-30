using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Annotations;

/// <summary>Form fields whose files leave the drawing to the reader. What is drawn has to be found too, so that it can be redacted.</summary>
[Trait("Kind", "Unit")]
public class FieldsDrawnByReaderTests
{
    /// <summary>LibreOffice 6 writes only a list box's background, and asks for the rest with /NeedAppearances.</summary>
    [Theory]
    [InlineData("true", "1 1 1 rg 0 0 100 60 re f /Tx BMC EMC", true)]
    [InlineData("false", "1 1 1 rg 0 0 100 60 re f /Tx BMC EMC", false)]
    [InlineData("true", "BT /F1 1 Tf (.) Tj ET", false)]
    public void AListBoxWithoutRows_ShowsThemWhenTheFormAsks(string needed, string drawing, bool showsRows)
    {
        var pdf = Form($"/NeedAppearances {needed}",
            "/FT /Ch /Opt [(First row) (Second row)] /AP << /N 8 0 R >>");
        pdf.SetStream(8, "/Type /XObject /Subtype /Form /BBox [0 0 100 60] /Resources << /Font << /F1 6 0 R >> >>", drawing);

        using var document = PdfDocument.Open(pdf.Build());

        (DarkPixels(document) > 50).Should().Be(showsRows);
    }

    [Theory]
    [InlineData("/MK << /CA (Reset) >>", true)]
    [InlineData("/MK << /CA (Reset) /TP 1 >>", false)]
    [InlineData("", false)]
    public void APushButtonWithoutADrawing_ShowsItsCaption(string looks, bool showsCaption)
    {
        using var document = PdfDocument.Open(Form("", $"/FT /Btn /Ff 65536 {looks}").Build());

        (DarkPixels(document) > 20).Should().Be(showsCaption);
        if (showsCaption)
            document.GetPage(1).Text.Should().Contain("Reset");
    }

    private static RawPdf Form(string form, string field)
    {
        var pdf = new RawPdf();
        pdf.Set(1, $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [7 0 R] {form} /DA (/F1 12 Tf 0 g) /DR << /Font << /F1 6 0 R >> >> >> >>");
        pdf.Set(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 120 80] /Annots [7 0 R] >>");
        pdf.Set(7, $"<< /Type /Annot /Subtype /Widget /T (a) /F 4 /Rect [10 10 110 70] {field} >>");
        return pdf;
    }

    private static int DarkPixels(PdfDocument document)
    {
        using var page = new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 72 });
        return page.Pixels.Count(p => p.Red < 128);
    }
}
