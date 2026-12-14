using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Parsing;
using Excise.Core.Primitives;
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

    private static List<string> Render(PdfDocument doc)
    {
        var diagnostics = new List<string>();
        using var _ = new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = 72, AntiAlias = false, BackgroundColor = SKColors.White, Diagnostics = diagnostics });
        return diagnostics;
    }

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
