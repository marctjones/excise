using System.Text;
using AwesomeAssertions;
using SkiaSharp;
using Xunit;
using static Excise.Rendering.Tests.Graphics.NonIsolatedGroupFixtures;

namespace Excise.Rendering.Tests.Graphics;

/// <summary>
/// #2357: a non-isolated group under a blending <c>/BM</c> is drawn twice (colour, then
/// alpha), and the second pass reuses the soft masks the first pass made: a luminosity mask
/// group, an image's own <c>/SMask</c> composition, and those of a nested group of the same
/// kind. The expected colours are MuPDF's (<c>mutool draw -r 72</c>) for this file, so the
/// reused masks are checked against an independent renderer, not against excise.
/// </summary>
[Trait("Kind", "Unit")]
public sealed class SoftMaskPassReuseTests
{
    private const int Tolerance = 5;

    [Theory]
    [InlineData(30, 45, 96, 96, 127, "the masked blue rect under the 0.25 mask, over the grey bar")]
    [InlineData(80, 45, 31, 31, 127, "the masked blue rect under the 0.75 mask, over the grey bar")]
    [InlineData(80, 32, 63, 63, 0, "the masked blue rect over the yellow page")]
    [InlineData(40, 15, 192, 255, 0, "the nested group's masked green rect under the 0.25 mask")]
    [InlineData(100, 15, 63, 255, 0, "the nested group's masked green rect under the 0.75 mask")]
    [InlineData(135, 75, 255, 191, 0, "the image's red half under its own 0x40 mask")]
    [InlineData(165, 75, 62, 255, 0, "the image's green half under its own 0xC0 mask")]
    public void MasksReusedByTheAlphaPass_MatchMuPdf(int x, int y, byte red, byte green, byte blue, string what)
    {
        using var page = RenderWithExcise(GroupWithMaskedContentUnderMultiply());

        var actual = page.GetPixel(x, y);
        var expected = new SKColor(red, green, blue);
        Math.Abs(actual.Red - expected.Red).Should().BeLessThanOrEqualTo(Tolerance, what);
        Math.Abs(actual.Green - expected.Green).Should().BeLessThanOrEqualTo(Tolerance, what);
        Math.Abs(actual.Blue - expected.Blue).Should().BeLessThanOrEqualTo(Tolerance, what);
    }

    [Fact]
    public void RenderingTheGroupTwice_GivesTheSameBytes()
    {
        var pdf = GroupWithMaskedContentUnderMultiply();
        using var first = RenderWithExcise(pdf);
        using var second = RenderWithExcise(pdf);

        second.Bytes.Should().Equal(first.Bytes, "masks reused within one render must not leak into the next");
    }

    /// <summary>
    /// Yellow page, grey bar (y 45..65), then a non-isolated group invoked with
    /// <c>/BM /Multiply</c> whose resources name a <c>/BM /Screen</c> state (so its contents
    /// may blend and it takes the two-pass composite). Inside: a blue rect under a luminosity
    /// mask (0.25 left of x 50, 0.75 right), a 2x1 red/green image with an 8-bit
    /// <c>/SMask</c> (0x40, 0xC0), and a nested group of the same kind with a masked green rect.
    /// </summary>
    internal static byte[] GroupWithMaskedContentUnderMultiply()
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R "
                + "/Resources << /XObject << /F 7 0 R >> /ExtGState << /M 5 0 R >> >> >>",
            Stream("", "1 1 0 rg 0 0 200 100 re f 0.5 0.5 0.5 rg 10 45 180 20 re f /M gs /F Do"),
            "<< /Type /ExtGState /BM /Multiply >>",
            "<< /Type /ExtGState /SMask << /Type /Mask /S /Luminosity /G 8 0 R >> >>",
            Stream("/Type /XObject /Subtype /Form /BBox [0 0 200 100] /Group << /S /Transparency >> "
                + "/Resources << /ExtGState << /S 6 0 R /M 5 0 R /X 12 0 R >> /XObject << /Im 9 0 R /F2 11 0 R >> >>",
                "q /S gs 0 0 1 rg 10 40 90 30 re f Q q 60 0 0 30 120 10 cm /Im Do Q /M gs /F2 Do"),
            Stream("/Type /XObject /Subtype /Form /BBox [0 0 200 100] /Group << /S /Transparency /CS /DeviceGray >>",
                "0.25 g 0 0 50 100 re f 0.75 g 50 0 150 100 re f"),
            Stream("/Type /XObject /Subtype /Image /Width 2 /Height 1 /ColorSpace /DeviceRGB "
                + "/BitsPerComponent 8 /Filter /ASCIIHexDecode /SMask 10 0 R", "ff000000ff00>"),
            Stream("/Type /XObject /Subtype /Image /Width 2 /Height 1 /ColorSpace /DeviceGray "
                + "/BitsPerComponent 8 /Filter /ASCIIHexDecode", "40c0>"),
            Stream("/Type /XObject /Subtype /Form /BBox [0 0 200 100] /Group << /S /Transparency >> "
                + "/Resources << /ExtGState << /S 6 0 R /X 12 0 R >> >>", "q /S gs 0 1 0 rg 30 75 140 20 re f Q"),
            "<< /Type /ExtGState /BM /Screen >>",
        };

        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(sb.Length);
            sb.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");
        }

        var xref = sb.Length;
        sb.Append("xref\n0 ").Append(objects.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            sb.Append(offset.ToString("D10", System.Globalization.CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(objects.Count + 1)
          .Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    private static string Stream(string dictionaryEntries, string content)
        => $"<< {dictionaryEntries} /Length {content.Length} >>\nstream\n{content}\nendstream";
}
