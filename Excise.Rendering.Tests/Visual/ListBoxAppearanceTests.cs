using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Forms;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Visual;

[Trait("Kind", "Unit")]
public class ListBoxAppearanceTests
{
    [Fact]
    public void ListBoxWithoutAnAppearance_DrawsItsOptions_AndHighlightsTheChosenOne()
    {
        var pdf = new RawPdf(" ");
        pdf.Set(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [7 0 R] /DA (/F1 12 Tf 0 g) >> >>");
        pdf.Set(3, RawPdf.Page("/Annots [7 0 R]"));
        pdf.Set(7, """
            << /Type /Annot /Subtype /Widget /FT /Ch /Ff 0 /T (Fruit)
               /Opt [(Apple) (Banana) (Cherry)] /V (Banana)
               /Rect [72 600 200 680] /DA (/F1 12 Tf 0 g) >>
            """);

        using var document = PdfDocument.Open(pdf.Build());
        using var bitmap = new SkiaRenderer().RenderPage(
            document.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        // The widget sits at PDF y 600..680, so from the top of a 792-point page it is y 112..192.
        var ink = 0;
        var highlight = 0;
        for (var y = 112; y < 192; y++)
        for (var x = 72; x < 200; x++)
        {
            var pixel = bitmap.GetPixel(x, y);
            if (pixel != SKColors.White) ink++;
            if (pixel.Red < 40 && pixel.Green < 40 && pixel.Blue < 40) highlight++;
        }

        ink.Should().BeGreaterThan(80, "the options are drawn");
        highlight.Should().BeGreaterThan(40, "the chosen row is highlighted");
    }

    [Fact]
    public void ListBoxOptions_HaveTheColourTheFormAsksFor_AndTheChosenOneIsWhiteOnBlack()
    {
        var pdf = new RawPdf(" ");
        pdf.Set(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [7 0 R] >> >>");
        pdf.Set(3, RawPdf.Page("/Annots [7 0 R]"));
        pdf.Set(7, """
            << /Type /Annot /Subtype /Widget /FT /Ch /T (Fruit) /Opt [(Apple) (Banana)] /V (Banana)
               /Rect [72 600 200 680] /DA (/F1 12 Tf 0 0 1 rg) >>
            """);

        using var document = PdfDocument.Open(pdf.Build());
        using var bitmap = new SkiaRenderer().RenderPage(
            document.GetPage(1),
            new RenderOptions { Dpi = 288, BackgroundColor = SKColors.White });

        // Rows are 14.4 points high from the top of the field, y 112 on a 792-point page.
        Colors(bitmap, 113, 125).Should().Contain(SKColors.Blue).And.NotContain(SKColors.Black);
        Colors(bitmap, 128, 140).Should().Contain(SKColors.Black).And.Contain(SKColors.White).And.NotContain(SKColors.Blue);
    }

    private static HashSet<SKColor> Colors(SKBitmap bitmap, int top, int bottom, int right = 199)
    {
        var colors = new HashSet<SKColor>();
        for (var y = top * 4; y < bottom * 4; y++)
        for (var x = 73 * 4; x < right * 4; x++)
            colors.Add(bitmap.GetPixel(x, y));
        return colors;
    }

    [Theory]
    [InlineData("/FT /Ch /Ff 0 /Opt [(Apple) (Banana)]")]
    [InlineData("/FT /Tx /V (Apple)")]
    public void AFieldWithoutAnAppearance_DrawsItsTextOverItsBackground(string field)
    {
        var pdf = new RawPdf(" ");
        pdf.Set(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [7 0 R] /DA (/F1 12 Tf 0 g) >> >>");
        pdf.Set(3, RawPdf.Page("/Annots [7 0 R]"));
        pdf.Set(7, $"<< /Type /Annot /Subtype /Widget /T (Fruit) /Rect [72 600 200 680] /MK << /BG [1 1 0] >> /DA (/F1 12 Tf 0 g) {field} >>");

        using var document = PdfDocument.Open(pdf.Build());
        using var bitmap = new SkiaRenderer().RenderPage(
            document.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var dark = 0;
        for (var y = 112; y < 192; y++)
        for (var x = 72; x < 200; x++)
            if (bitmap.GetPixel(x, y).Red < 100) dark++;
        bitmap.GetPixel(190, 180).Should().Be(new SKColor(255, 255, 0));
        dark.Should().BeGreaterThan(20, "the text is over the background");
    }

    /// <summary>
    /// A field shown in one or more places can keep its type, value, /DA and /Q apart from its widgets
    /// (§12.7.4.1), and the form can hold the last two. Nothing was drawn for such a field. mutool and
    /// Poppler draw the text, and Poppler and Ghostscript follow the form's /Q.
    /// </summary>
    [Theory]
    [InlineData("/FT /Tx /V (Apple) /DA (/F1 12 Tf 0 0 1 rg) /Q 2", "", "")]
    [InlineData("/FT /Tx /V (Apple)", "", "/DA (/F1 12 Tf 0 0 1 rg) /Q 2")]
    [InlineData("/FT /Tx /V (Apple) /Q 2", "/DA (/F1 12 Tf 0 0 1 rg)", "/Q 0")]
    public void AWidgetApartFromItsField_DrawsTheFieldsText(string field, string widget, string form)
    {
        var pdf = new RawPdf(" ");
        pdf.Set(1, $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [8 0 R] {form} >> >>");
        pdf.Set(3, RawPdf.Page("/Annots [7 0 R]"));
        pdf.Set(7, $"<< /Type /Annot /Subtype /Widget /Parent 8 0 R /Rect [72 600 200 680] {widget} >>");
        pdf.Set(8, $"<< /T (Fruit) /Kids [7 0 R] {field} >>");

        using var document = PdfDocument.Open(pdf.Build());
        using var bitmap = new SkiaRenderer().RenderPage(
            document.GetPage(1),
            new RenderOptions { Dpi = 288, BackgroundColor = SKColors.White });

        Colors(bitmap, 113, 191).Should().Contain(SKColors.Blue).And.NotContain(SKColors.Black);
        Colors(bitmap, 113, 191, right: 136).Should().Equal([SKColors.White], "the text is at the right");
        document.GetAcroForm()!.FindField("Fruit")!.TextOnPage("Apple").Should().Be("Apple");
    }

    [Fact]
    public void ACheckBoxApartFromItsField_DrawsItsMark()
    {
        var pdf = new RawPdf(" ");
        pdf.Set(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [8 0 R] >> >>");
        pdf.Set(3, RawPdf.Page("/Annots [7 0 R]"));
        pdf.Set(7, "<< /Type /Annot /Subtype /Widget /Parent 8 0 R /AS /Yes /Rect [72 600 200 680] >>");
        pdf.Set(8, "<< /T (Fruit) /FT /Btn /V /Yes /Kids [7 0 R] >>");

        using var document = PdfDocument.Open(pdf.Build());
        using var bitmap = new SkiaRenderer().RenderPage(
            document.GetPage(1),
            new RenderOptions { Dpi = 288, BackgroundColor = SKColors.White });

        Colors(bitmap, 113, 191).Should().Contain(SKColors.Black);
    }

    [Fact]
    public void ATurnOf90_SwapsThePageSize()
    {
        var pdf = new RawPdf("Hello");
        using var document = PdfDocument.Open(pdf.Build());
        using var bitmap = new SkiaRenderer().RenderPage(
            document.GetPage(1),
            new RenderOptions { Dpi = 72, Turn = 90, BackgroundColor = SKColors.White });

        bitmap.Width.Should().Be(792);
        bitmap.Height.Should().Be(612);
    }
}
