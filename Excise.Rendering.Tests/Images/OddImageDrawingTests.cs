using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Filters;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>Images from real files that other PDF tools drew better than Excise did.</summary>
[Trait("Kind", "Unit")]
public class OddImageDrawingTests
{
    /// <summary>
    /// A /Mask without /ImageMask true is a picture: its white shows the image. MuPDF, PDFium, Poppler and pdf.js agree.
    /// </summary>
    [Theory]
    [InlineData("", 0xF0, true)]
    [InlineData("", 0x0F, false)]
    [InlineData("/ImageMask true", 0xF0, false)]
    [InlineData("/ImageMask true", 0x0F, true)]
    public void AMask_ShowsTheImageWhereItSays(string entry, byte row, bool leftIsShown)
    {
        var pdf = WithImage("/Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /Mask 8 0 R", [0]);
        pdf.SetStream(8, $"/Type /XObject /Subtype /Image /Width 8 /Height 1 /BitsPerComponent 1 {entry}"
            + (entry.Length == 0 ? " /ColorSpace /DeviceGray" : ""), [row]);

        using var page = Render(pdf);

        IsDark(page, 20, 50).Should().Be(leftIsShown);
        IsDark(page, 80, 50).Should().Be(!leftIsShown);
    }

    /// <summary>The rows before the damage are drawn, and the rest is left white.</summary>
    [Fact]
    public void AnImageWithDamagedData_ShowsItsFirstRows()
    {
        var samples = new byte[200 * 200];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = (byte)(i * 7919 % 97 / 4); // dark, and not one long run
        var data = BasicStreamFilters.EncodeFlate(samples);
        data.AsSpan(data.Length / 2).Fill(0xFF);

        using var page = Render(WithImage(
            "/Width 200 /Height 200 /BitsPerComponent 8 /ColorSpace /DeviceGray /Filter /FlateDecode", data));

        IsDark(page, 50, 5).Should().BeTrue("the first rows are whole");
        IsDark(page, 50, 97).Should().BeFalse("the last rows are lost");
    }

    private static RawPdf WithImage(string entries, byte[] data)
    {
        var pdf = new RawPdf();
        pdf.Set(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /XObject << /X 7 0 R >> >> /Contents 5 0 R >>");
        pdf.SetStream(5, "", "100 0 0 100 0 0 cm /X Do");
        pdf.SetStream(7, "/Type /XObject /Subtype /Image " + entries, data);
        return pdf;
    }

    private static SKBitmap Render(RawPdf pdf)
    {
        using var document = PdfDocument.Open(pdf.Build());
        return new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 72 });
    }

    private static bool IsDark(SKBitmap page, int x, int y) => page.GetPixel(x, y).Red < 128;
}
