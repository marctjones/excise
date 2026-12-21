using AwesomeAssertions;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2357: the soft mask reaches the composite as an 8-bit alpha plane. A /Luminosity mask's
/// value is the Rec. 709 luminosity of its colour (§11.6.5.2; the weights of Skia's luma
/// filter, which it replaces), an /Alpha mask's its alpha, and /TR maps the value afterwards.
/// Expected values: 0.2126 R + 0.7152 G + 0.0722 B, rounded, worked by hand. (mutool 1.23
/// ignores /TR, so the transfer cases are worked from §11.6.5.2, not read from it.)
/// </summary>
[Trait("Kind", "Unit")]
public sealed class SoftMaskAlphaPlaneTests
{
    private static readonly (SKColor Color, byte Luminosity)[] Samples =
    [
        (new SKColor(255, 0, 0), 54),      // 54.213
        (new SKColor(0, 255, 0), 182),     // 182.376
        (new SKColor(0, 0, 255), 18),      // 18.411
        (new SKColor(128, 128, 128), 128),
        (SKColors.White, 255),
        (SKColors.Black, 0),
    ];

    [Theory]
    [InlineData(SKColorType.Rgba8888, SKAlphaType.Opaque)]
    [InlineData(SKColorType.Bgra8888, SKAlphaType.Opaque)]
    [InlineData(SKColorType.Rgba8888, SKAlphaType.Premul)]
    [InlineData(SKColorType.Rgba8888, SKAlphaType.Unpremul)]
    [InlineData(SKColorType.Rgb565, SKAlphaType.Opaque)]
    public void LuminosityMask_IsTheRec709LuminosityOfEachPixel(SKColorType type, SKAlphaType alphaType)
    {
        if (type == SKColorType.Rgb565)
        {
            // Not a format the renderer makes: the general read must still give luminosity.
            using var coarse = Row(type, alphaType, SKColors.White, SKColors.Black);
            using var coarsePlane = RenderContext.CreateSoftMaskAlphaPlane(coarse, luminosity: true, transfer: null);
            coarsePlane.GetPixel(0, 0).Alpha.Should().Be(255);
            coarsePlane.GetPixel(1, 0).Alpha.Should().Be(0);
            return;
        }

        using var mask = Row(type, alphaType, Samples.Select(s => s.Color).ToArray());
        using var plane = RenderContext.CreateSoftMaskAlphaPlane(mask, luminosity: true, transfer: null);

        plane.ColorType.Should().Be(SKColorType.Alpha8);
        for (var x = 0; x < Samples.Length; x++)
            plane.GetPixel(x, 0).Alpha.Should().Be(Samples[x].Luminosity, $"{Samples[x].Color}");
    }

    [Fact]
    public void LuminosityMask_ReadsATranslucentPixelsUnpremultipliedColour()
    {
        // Skia's luma filter works on unpremultiplied colour: half-transparent green is
        // still green, luminosity 182, not that of the premultiplied (0, 128, 0).
        using var mask = Row(SKColorType.Rgba8888, SKAlphaType.Premul, new SKColor(0, 255, 0, 128));

        using var plane = RenderContext.CreateSoftMaskAlphaPlane(mask, luminosity: true, transfer: null);

        ((int)plane.GetPixel(0, 0).Alpha).Should().BeInRange(181, 183);
    }

    [Theory]
    [InlineData(SKColorType.Rgba8888)]
    [InlineData(SKColorType.Bgra8888)]
    public void AlphaMask_IsTheAlphaChannel(SKColorType type)
    {
        using var mask = Row(type, SKAlphaType.Premul,
            new SKColor(255, 0, 0, 0), new SKColor(0, 0, 0, 64), new SKColor(10, 20, 30, 255));

        using var plane = RenderContext.CreateSoftMaskAlphaPlane(mask, luminosity: false, transfer: null);

        plane.GetPixel(0, 0).Alpha.Should().Be(0);
        plane.GetPixel(1, 0).Alpha.Should().Be(64);
        plane.GetPixel(2, 0).Alpha.Should().Be(255);
    }

    [Fact]
    public void AlphaMask_OfAnOpaqueBitmap_IsOpaque()
    {
        using var mask = Row(SKColorType.Rgba8888, SKAlphaType.Opaque, SKColors.Black);

        using var plane = RenderContext.CreateSoftMaskAlphaPlane(mask, luminosity: false, transfer: null);

        plane.GetPixel(0, 0).Alpha.Should().Be(255);
    }

    [Fact]
    public void TransferFunction_MapsTheComputedValue()
    {
        var inverse = Enumerable.Range(0, 256).Select(i => (byte)(255 - i)).ToArray();
        using var mask = Row(SKColorType.Rgba8888, SKAlphaType.Opaque, SKColors.White, new SKColor(255, 0, 0));

        using var plane = RenderContext.CreateSoftMaskAlphaPlane(mask, luminosity: true, transfer: inverse);

        plane.GetPixel(0, 0).Alpha.Should().Be(0);
        plane.GetPixel(1, 0).Alpha.Should().Be(255 - 54);
    }

    /// <summary>
    /// A red (or CMYK 0 1 1 0) square under a 0.75 grey luminosity mask on white paper. With an
    /// inverting /TR (Type 2, C0 1, C1 0) the mask value is 0.25: 0.75 × 255 + 0.25 × red.
    /// /TR /Identity leaves 0.75. The CMYK fill exercises the DeviceCMYK page path, whose
    /// red is the profile's (237, 28, 36): 0.75 × 255 + 0.25 × that is (251, 198, 200).
    /// </summary>
    [Theory]
    [InlineData("/TR << /FunctionType 2 /Domain [0 1] /C0 [1] /C1 [0] /N 1 >>", "1 0 0 rg", 255, 191, 191)]
    [InlineData("/TR /Identity", "1 0 0 rg", 255, 64, 64)]
    [InlineData("/TR << /FunctionType 2 /Domain [0 1] /C0 [1] /C1 [0] /N 1 >>", "0 1 1 0 k", 251, 198, 200)]
    public void TransferFunction_AppliesToTheRenderedMask(string transfer, string fill, byte red, byte green, byte blue)
    {
        var pdf = Pdf(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R /Resources << /ExtGState << /S 5 0 R >> >> >>",
            Stream("", $"/S gs {fill} 10 10 80 80 re f"),
            $"<< /Type /ExtGState /SMask << /Type /Mask /S /Luminosity /G 6 0 R {transfer} >> >>",
            Stream("/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Group << /S /Transparency /CS /DeviceGray >>",
                "0.75 g 0 0 100 100 re f"));

        using var page = Graphics.NonIsolatedGroupFixtures.RenderWithExcise(pdf);

        var actual = page.GetPixel(50, 50);
        ((int)actual.Red).Should().BeInRange(red - 2, red + 2);
        ((int)actual.Green).Should().BeInRange(green - 2, green + 2);
        ((int)actual.Blue).Should().BeInRange(blue - 2, blue + 2);
    }

    private static string Stream(string dictionaryEntries, string content)
        => $"<< {dictionaryEntries} /Length {content.Length} >>\nstream\n{content}\nendstream";

    private static byte[] Pdf(params string[] objects)
    {
        var sb = new System.Text.StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(sb.Length);
            sb.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");
        }

        var xref = sb.Length;
        sb.Append("xref\n0 ").Append(objects.Length + 1).Append("\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            sb.Append(offset.ToString("D10", System.Globalization.CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(objects.Length + 1)
          .Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return System.Text.Encoding.ASCII.GetBytes(sb.ToString());
    }

    private static SKBitmap Row(SKColorType type, SKAlphaType alphaType, params SKColor[] colors)
    {
        var bitmap = new SKBitmap(new SKImageInfo(colors.Length, 1, type, alphaType));
        for (var x = 0; x < colors.Length; x++)
            bitmap.SetPixel(x, 0, colors[x]);
        return bitmap;
    }
}
