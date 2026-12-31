using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Primitives;
using Excise.Rendering.Images.Decoding;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Imaging;

/// <summary>
/// #2104: the decode ceiling for the image codecs the renderer runs itself.
/// Each declares its geometry up front (a JPEG SOF, the image dictionary), so
/// each is refused from the declaration before anything is allocated, and the
/// refusal reaches the render as a diagnostic, not as a retry through Skia's
/// generic decode (which would allocate what was just refused) and not as a
/// silently missing image. The bombs are an 8x8 JPEG whose SOF is patched to
/// claim 60000 x 60000, so no test allocates the ceiling.
/// </summary>
[Trait("Kind", "Unit")]
public class DecodeCeilingRenderingTests
{
    [Fact]
    public void Dct_SofPastTheCeiling_IsRefusedByTheDecoder()
    {
        var bomb = PatchSofDimensions(EncodeJpeg(8, 8), 60_000, 60_000);

        var act = () => DctImageDecoder.Decode(new DctImageDecodeRequest(
            bomb, 8, 8, 8, 8, "DeviceRGB", 1, null, null, null, CancellationToken.None), out _);

        act.Should().Throw<PdfParseException>().Where(ex => ex.IsResourceGuard)
            .Which.Message.Should().Contain("decode ceiling");
    }

    [Fact]
    public void EncodedImage_FullDecodePastTheCeiling_IsRefused()
    {
        var bomb = PatchSofDimensions(EncodeJpeg(8, 8), 60_000, 60_000);

        var act = () => EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(bomb));

        act.Should().Throw<PdfParseException>().Where(ex => ex.IsResourceGuard);
    }

    /// <summary>Control: the unpatched JPEG decodes through the same paths.</summary>
    [Fact]
    public void Dct_OrdinaryJpeg_StillDecodes()
    {
        var jpeg = EncodeJpeg(8, 8);

        using var viaDct = DctImageDecoder.Decode(new DctImageDecodeRequest(
            jpeg, 8, 8, 8, 8, "DeviceRGB", 1, null, null, null, CancellationToken.None), out _);
        using var viaSkia = EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(jpeg));

        viaDct.Should().NotBeNull();
        viaSkia.Should().NotBeNull();
    }

    /// <summary>
    /// A declared <c>/ColorTransform</c> routes the image through libjpeg
    /// (<see cref="DctImageDecoder.Decode"/>), which would allocate the SOF's
    /// full size. Without one, a DeviceRGB JPEG goes to Skia's reduced-scale
    /// decode, which never decodes larger than 1/8 of a target-sized draw
    /// (at most 8192 x 8192 x 4 bytes for any JPEG), so it stays under the
    /// ceiling by construction and is not refused.
    /// </summary>
    [Fact]
    public void RenderingADctBomb_DrawsNothingAndReportsTheCeiling()
    {
        var bomb = PatchSofDimensions(EncodeJpeg(8, 8), 60_000, 60_000);
        var parms = new PdfDictionary();
        parms.SetInt("ColorTransform", 1);
        using var doc = PdfDocument.Open(SingleImageDocument(bomb, 8, 8, new PdfName("DeviceRGB"), parms));

        var diagnostics = Render(doc);

        diagnostics.Should().Contain(d => d.Contains("decode ceiling") && d.Contains("#2104"),
            $"the refusal must be reported, not vanish; diagnostics were: [{string.Join(" | ", diagnostics)}]");
    }

    /// <summary>
    /// The #2182 Indexed path sizes its sample buffer from the DICTIONARY's
    /// /Width and /Height, which an 8x8 JPEG does not bound.
    /// </summary>
    [Fact]
    public void RenderingAnIndexedDctImageWithHostileDimensions_DrawsNothingAndReportsTheCeiling()
    {
        var indexed = new PdfArray();
        indexed.Add((PdfObject)new PdfName("Indexed"));
        indexed.Add((PdfObject)new PdfName("DeviceRGB"));
        indexed.Add((PdfObject)new PdfInteger(1));
        indexed.Add((PdfObject)new PdfString(new byte[] { 0, 0, 0, 255, 255, 255 }));
        using var doc = PdfDocument.Open(SingleImageDocument(EncodeGrayJpeg(8, 8), 60_000, 60_000, indexed));

        var diagnostics = Render(doc);

        diagnostics.Should().Contain(d => d.Contains("decode ceiling") && d.Contains("#2104"),
            $"the refusal must be reported, not vanish; diagnostics were: [{string.Join(" | ", diagnostics)}]");
    }

    /// <summary>
    /// #2225: a progressive JPEG past the ceiling (12000 x 12000 CMYK, 576 MB
    /// at full size) that would fit at 1/8 cannot be decoded at a reduced cost
    /// (its coefficient buffers are full size), so it is drawn as a light-grey
    /// placeholder, reported, instead of vanishing. The JPEG is a real
    /// progressive CMYK JPEG whose SOF is patched, padded to hold one bit per
    /// block so it reads as an image and not a bomb; nothing decodes it.
    /// </summary>
    [Fact]
    public void RenderingAProgressiveJpegPastTheCeiling_DrawsAPlaceholderAndReportsIt()
    {
        var jpeg = Images.CeilingReducedJpegDecodeTests.PatchFrameDimensions(
            Images.CeilingReducedJpegDecodeTests.EncodeQuadrants(
                BitMiracle.LibJpeg.Classic.J_COLOR_SPACE.JCS_CMYK,
                Images.CeilingReducedJpegDecodeTests.CmykQuadrants,
                progressive: true),
            0xC2, 12_000, 12_000);
        jpeg = [.. jpeg, .. new byte[(1_500 * 1_500 / 8) + 1]];
        using var doc = PdfDocument.Open(SingleImageDocument(jpeg, 12_000, 12_000, new PdfName("DeviceCMYK")));

        var diagnostics = new List<string>();
        using var rendered = RenderBitmap(doc, diagnostics);

        diagnostics.Should().Contain(d => d.Contains("placeholder") && d.Contains("#2225"),
            $"diagnostics were: [{string.Join(" | ", diagnostics)}]");
        var pixel = rendered.GetPixel(30, 50);
        ((int)pixel.Red).Should().BeCloseTo(0xE6, 10, "the placeholder's light grey, not the white page");
        ((int)pixel.Green).Should().BeCloseTo(0xE6, 10);
        ((int)pixel.Blue).Should().BeCloseTo(0xE6, 10);
    }

    /// <summary>
    /// #2225, Skia's route (DeviceRGB, no /ColorTransform, drawn small): a
    /// 14000 x 14000 progressive JPEG needs 588 MB of coefficient buffers even
    /// for a 1/8 decode, so it is a placeholder; a 545-byte one declaring the
    /// same is a bomb and draws nothing. Neither is decoded.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RenderingAProgressiveRgbJpegPastTheCeiling_ThroughSkia(bool padded)
    {
        var jpeg = Images.CeilingReducedJpegDecodeTests.PatchFrameDimensions(
            Images.CeilingReducedJpegDecodeTests.EncodeQuadrants(
                BitMiracle.LibJpeg.Classic.J_COLOR_SPACE.JCS_RGB,
                Images.CeilingReducedJpegDecodeTests.RgbQuadrants,
                progressive: true,
                adobeRgb: false),
            0xC2, 14_000, 14_000);
        if (padded)
            jpeg = [.. jpeg, .. new byte[(1_750 * 1_750 / 8) + 1]];
        using var doc = PdfDocument.Open(SingleImageDocument(jpeg, 14_000, 14_000, new PdfName("DeviceRGB")));

        var diagnostics = new List<string>();
        using var rendered = RenderBitmap(doc, diagnostics);

        diagnostics.Should().Contain(d => d.Contains("decode ceiling"), $"diagnostics were: [{string.Join(" | ", diagnostics)}]");
        if (padded)
        {
            diagnostics.Should().Contain(d => d.Contains("placeholder") && d.Contains("#2225"));
            ((int)rendered.GetPixel(30, 50).Red).Should().BeCloseTo(0xE6, 10);
        }
        else
        {
            diagnostics.Should().NotContain(d => d.Contains("#2225"));
            rendered.GetPixel(30, 50).Should().Be(SKColors.White);
        }
    }

    /// <summary>Control for the placeholder: a bomb still draws nothing.</summary>
    [Fact]
    public void RenderingADctBomb_DrawsNoPlaceholder()
    {
        var bomb = PatchSofDimensions(EncodeJpeg(8, 8), 60_000, 60_000);
        var parms = new PdfDictionary();
        parms.SetInt("ColorTransform", 1);
        using var doc = PdfDocument.Open(SingleImageDocument(bomb, 8, 8, new PdfName("DeviceRGB"), parms));

        var diagnostics = new List<string>();
        using var rendered = RenderBitmap(doc, diagnostics);

        diagnostics.Should().NotContain(d => d.Contains("#2225"));
        rendered.GetPixel(30, 50).Should().Be(SKColors.White);
    }

    private static List<string> Render(PdfDocument doc)
    {
        var diagnostics = new List<string>();
        using var _ = RenderBitmap(doc, diagnostics);
        return diagnostics;
    }

    private static SKBitmap RenderBitmap(PdfDocument doc, List<string> diagnostics)
        => new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = 72, AntiAlias = false, BackgroundColor = SKColors.White, Diagnostics = diagnostics });

    private static byte[] SingleImageDocument(byte[] jpeg, int width, int height, PdfObject colorSpace,
        PdfDictionary? decodeParms = null)
    {
        var dict = new PdfDictionary();
        dict.SetName("Type", "XObject");
        dict.SetName("Subtype", "Image");
        dict.SetInt("Width", width);
        dict.SetInt("Height", height);
        dict.SetInt("BitsPerComponent", 8);
        dict["ColorSpace"] = colorSpace;
        dict.SetName("Filter", "DCTDecode");
        if (decodeParms != null)
            dict["DecodeParms"] = decodeParms;

        using var doc = PdfDocument.CreateNew();
        var imageRef = doc.AddIndirectObject(new PdfStream(dict, jpeg));
        var page = doc.Pages.AddBlank(100, 100);
        var xobjects = new PdfDictionary { ["Im0"] = imageRef };
        page.Dictionary["Resources"] = new PdfDictionary { ["XObject"] = xobjects };
        page.SetContentStreamBytes(Encoding.ASCII.GetBytes("q 80 0 0 80 10 10 cm /Im0 Do Q"));
        return doc.SaveToBytes();
    }

    /// <summary>Rewrites the baseline SOF0 frame's Y and X fields.</summary>
    private static byte[] PatchSofDimensions(byte[] jpeg, int width, int height)
    {
        var patched = (byte[])jpeg.Clone();
        for (var i = 2; i + 8 < patched.Length; i++)
        {
            if (patched[i] != 0xFF || patched[i + 1] != 0xC0)
                continue;

            // FF C0, Lf (2), P (1), Y (2), X (2)
            patched[i + 5] = (byte)(height >> 8);
            patched[i + 6] = (byte)height;
            patched[i + 7] = (byte)(width >> 8);
            patched[i + 8] = (byte)width;
            return patched;
        }

        throw new InvalidOperationException("precondition: Skia's JPEG encoder writes a baseline SOF0 frame");
    }

    private static byte[] EncodeJpeg(int width, int height)
    {
        using var bmp = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        bmp.Erase(new SKColor(200, 40, 64));
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 95);
        return data.ToArray();
    }

    private static byte[] EncodeGrayJpeg(int width, int height)
    {
        using var bmp = new SKBitmap(width, height, SKColorType.Gray8, SKAlphaType.Opaque);
        bmp.Erase(new SKColor(255, 255, 255));
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 95);
        return data.ToArray();
    }
}
