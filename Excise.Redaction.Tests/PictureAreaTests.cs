using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Xunit;

namespace Excise.Redaction.Tests;

/// <summary>
/// An area over the right half of a picture takes that half, wherever its pixels are: in the picture, in its mask, or
/// in the page itself. The pixels are letters, so a scan of the saved bytes finds what stayed.
/// </summary>
public class PictureAreaTests
{
    // Eight rows of 16 pixels at 8 bits, or 128 at one bit.
    private static readonly string Secret = Repeat("OPENOPENKESTREL!", 8);
    private static readonly string Plain = Repeat("LEFTLEFTSIDESIDE", 8);
    private static readonly PdfRectangle RightHalf = new(180, 590, 270, 690);

    private const string Gray = "/Type /XObject /Subtype /Image /Width 16 /Height 8 /BitsPerComponent 8 /ColorSpace /DeviceGray";
    private const string Stencil = "/Type /XObject /Subtype /Image /Width 128 /Height 8 /BitsPerComponent 1 /ImageMask true";

    [Theory]
    [InlineData("the picture", "/SMask 6 0 R")]
    [InlineData("the picture", "/Mask 6 0 R")]
    [InlineData("the picture", "/Mask [75 75]")]
    [InlineData("the mask", "/SMask 6 0 R")]
    [InlineData("the mask", "/Mask 6 0 R")]
    public void APictureWithAMask_LosesOnlyTheArea_InBoth(string holder, string mask)
    {
        var inMask = holder == "the mask";
        var pdf = Pdf("q 160 0 0 80 100 600 cm /Im Do Q", "/XObject << /Im 5 0 R >>",
            RawPdf.Stream(inMask ? Plain : Secret, $"{Gray} {mask}"),
            RawPdf.Stream(inMask ? Secret : Plain, mask.StartsWith("/S", StringComparison.Ordinal) ? Gray : Stencil));
        SavedPdfLeakScanner.FindTerm(pdf, "KESTREL").Should().NotBeEmpty("the control");

        using var document = PdfDocument.Open(pdf);
        document.GetPage(1).RedactArea(RightHalf, RedactionOptions.Default);
        var saved = document.SaveToBytes();

        SavedPdfLeakScanner.FindTerm(saved, "KESTREL").Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(saved, "OPENOPEN").Should().NotBeEmpty("the left half was not marked");
        if (inMask) SavedPdfLeakScanner.FindTerm(saved, "LEFTLEFT").Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("/W 16 /H 8 /BPC 8 /CS /G", false)]
    [InlineData("/Width 16 /Height 8 /BitsPerComponent 8 /ColorSpace /DeviceGray", false)]
    [InlineData("/W 16 /H 8 /BPC 8 /CS /Own", false)]
    [InlineData("/W 128 /H 8 /IM true", false)]
    [InlineData("/W 16 /H 8 /BPC 8 /CS /G /F /AHx", true)]
    public void APictureInThePageItself_LosesOnlyTheArea(string parameters, bool hex)
    {
        var data = hex ? Convert.ToHexString(Encoding.Latin1.GetBytes(Secret)) + ">" : Secret;
        var pdf = Pdf($"q 160 0 0 80 100 600 cm BI {parameters} ID {data} EI Q", "/ColorSpace << /Own [/CalGray << /WhitePoint [0.95 1 1.09] >>] >>");

        using var document = PdfDocument.Open(pdf);
        document.GetPage(1).RedactArea(RightHalf, RedactionOptions.Default);
        var saved = document.SaveToBytes();

        SavedPdfLeakScanner.FindTerm(saved, "KESTREL").Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(saved, "OPENOPEN").Should().NotBeEmpty("the left half was not marked");
        if (hex) Encoding.Latin1.GetString(saved).Should().NotContain(Convert.ToHexString("KESTREL"u8));
    }

    /// <summary>The mask may hold the word's ink, and the ink may reach out of the word's box.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWordOnAPictureWhoseInkIsNotLookedFor_TakesItWhole(bool inThePage)
    {
        var picture = inThePage ? $"BI /W 16 /H 8 /BPC 8 /CS /G ID {Secret} EI" : "/Im Do";
        var pdf = Pdf($"q 160 0 0 80 100 600 cm {picture} Q BT 3 Tr /F1 12 Tf 190 630 Td (Kestrel) Tj ET",
            "/Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> /XObject << /Im 5 0 R >>",
            RawPdf.Stream(Secret, $"{Gray} /SMask 6 0 R"), RawPdf.Stream(Plain, Gray));

        using var document = PdfDocument.Open(pdf);
        document.RedactText("Kestrel", RedactionOptions.Default);
        var saved = document.SaveToBytes();

        SavedPdfLeakScanner.FindTerm(saved, "KESTREL").Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(saved, "OPENOPEN").Should().BeEmpty();
    }

    [Fact]
    public void AMaskThatCannotBeRead_TakesThePictureWhole()
    {
        var pdf = Pdf("q 160 0 0 80 100 600 cm /Im Do Q", "/XObject << /Im 5 0 R >>",
            RawPdf.Stream(Plain, $"{Gray} /SMask 6 0 R"), RawPdf.Stream(Secret, $"{Gray} /Filter /JPXDecode"));

        using var document = PdfDocument.Open(pdf);
        document.GetPage(1).RedactArea(RightHalf, RedactionOptions.Default);
        var saved = document.SaveToBytes();

        SavedPdfLeakScanner.FindTerm(saved, "KESTREL").Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(saved, "LEFTLEFT").Should().BeEmpty();
    }

    private static string Repeat(string row, int rows) => string.Concat(Enumerable.Repeat(row, rows));

    private static byte[] Pdf(string content, string resources, params string[] more) => RawPdf.FromObjects([
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << {resources} >> >>",
        RawPdf.Stream(content), .. more]);
}
