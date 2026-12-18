using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2240: CCITT 1-bit images under every /BlackIs1 x /Decode combination
/// (ISO 32000-2 §7.4.6, §8.9.5.2, §8.9.6.2). The 8x1 Group 4 row <c>36 C0</c>
/// codes four white pixels then four black ones. /BlackIs1 only says which bit
/// the filter writes for black; /Decode then maps the bits, and a stencil mask
/// paints decoded 0.
/// <para>
/// Expected values are mutool 1.28.5, Ghostscript 10.08 and pdftocairo 26.09
/// renders of these exact files at 72 dpi. All three agreed on every row, and
/// no row was taken from excise.
/// </para>
/// </summary>
[Trait("Kind", "Unit")]
public class ImageMaskPolarityTests
{
    // Which half of the 8x1 image is dark in the references.
    public enum Ink { WhiteRunHalf, BlackRunHalf }

    public static IEnumerable<object[]> Cases()
    {
        // (ImageMask, BlackIs1, Decode, inked half)
        foreach (var imageMask in new[] { true, false })
        {
            yield return new object[] { imageMask, "absent", "absent", Ink.BlackRunHalf };
            yield return new object[] { imageMask, "absent", "[0 1]", Ink.BlackRunHalf };
            yield return new object[] { imageMask, "absent", "[1 0]", Ink.WhiteRunHalf };
            yield return new object[] { imageMask, "false", "absent", Ink.BlackRunHalf };
            yield return new object[] { imageMask, "false", "[0 1]", Ink.BlackRunHalf };
            yield return new object[] { imageMask, "false", "[1 0]", Ink.WhiteRunHalf };
            // The #2240 row: the filter writes black as 1, the default /Decode
            // keeps it 1, and a stencil paints 0, i.e. the white-coded runs.
            // A gray image shows 1 as white for the same reason.
            yield return new object[] { imageMask, "true", "absent", Ink.WhiteRunHalf };
            yield return new object[] { imageMask, "true", "[0 1]", Ink.WhiteRunHalf };
            yield return new object[] { imageMask, "true", "[1 0]", Ink.BlackRunHalf };
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void CcittImage_PolarityFollowsTheFilterOutputThroughDecode(
        bool imageMask, string blackIs1, string decode, Ink expected)
    {
        using var doc = PdfDocument.Open(CcittPdf(imageMask, blackIs1, decode));
        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        // The image spans x 100..180 and page y 100..140; pixels 0-3 are the
        // white run, 4-7 the black run, 10 pt each.
        var y = bitmap.Height - 120;
        var whiteRun = bitmap.GetPixel(115, y);
        var blackRun = bitmap.GetPixel(155, y);
        var (inked, clear) = expected == Ink.BlackRunHalf ? (blackRun, whiteRun) : (whiteRun, blackRun);

        // Fill colour 0 g for both kinds: the stencil paints black, the gray
        // image's 0 is black.
        inked.Green.Should().BeLessThan(40,
            $"ImageMask={imageMask} BlackIs1={blackIs1} Decode={decode}: the references ink the {expected}");
        clear.Green.Should().BeGreaterThan(215,
            $"ImageMask={imageMask} BlackIs1={blackIs1} Decode={decode}: the references leave the other half clear");
    }

    private static byte[] CcittPdf(bool imageMask, string blackIs1, string decode)
    {
        const string content = "0 g\nq\n80 0 0 40 100 100 cm\n/Im1 Do\nQ\n";
        var data = new byte[] { 0x36, 0xC0 };
        var kind = imageMask ? "/ImageMask true" : "/ColorSpace /DeviceGray";
        var blackIs1Entry = blackIs1 == "absent" ? "" : $" /BlackIs1 {blackIs1}";
        var decodeEntry = decode == "absent" ? "" : $" /Decode {decode}";

        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Contents 4 0 R " +
                "/Resources << /XObject << /Im1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            $"<< /Type /XObject /Subtype /Image /Width 8 /Height 1 {kind} /BitsPerComponent 1{decodeEntry} " +
                $"/Filter /CCITTFaxDecode /DecodeParms << /K -1 /Columns 8 /Rows 1{blackIs1Entry} >> " +
                $"/Length {data.Length} >>\nstream\n" + Encoding.Latin1.GetString(data) + "\nendstream",
        };

        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new int[objects.Length];
        for (var i = 0; i < objects.Length; i++)
        {
            offsets[i] = sb.Length;
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xref = sb.Length;
        sb.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            sb.Append($"{offset:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Root 1 0 R /Size {objects.Length + 1} >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }
}
