using AwesomeAssertions;
using Excise.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Objects.Pictures;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.Core.Tests.Graphics;

/// <summary>
/// #1908: DrawImage places a <see cref="PdfImage"/> (RGB pixels or a JPEG) as an image
/// XObject in the page resources, one entry per distinct image, painted by
/// <c>q w 0 0 h x y cm /ImN Do Q</c>.
/// </summary>
public class PdfGraphicsImageTests
{
    /// <summary>The start of a JPEG: SOI, an APP0 segment, then a frame header. Enough for DrawImage, which reads only the header.</summary>
    private static byte[] JpegHeader(byte sof, int width, int height, int components, int precision = 8)
    {
        var bytes = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x4A, 0x46 };
        bytes.AddRange([0xFF, sof, 0x00, (byte)(8 + 3 * components), (byte)precision,
            (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, (byte)components]);
        for (int c = 0; c < components; c++)
            bytes.AddRange([(byte)(c + 1), 0x11, 0x00]);
        bytes.AddRange([0xFF, 0xD9]);
        return bytes.ToArray();
    }

    private static PdfImage Rgba() => PdfImage.FromRgb(2, 2, [255, 0, 0, 0, 255, 0, 0, 0, 255, 9, 9, 9], [255, 128, 0, 255]);

    private static PdfImage Opaque() => PdfImage.FromRgb(1, 1, [1, 2, 3]);

    private static PdfStream Image(PdfPage page, string name) => page.GetXObject(name).Should().BeOfType<PdfStream>().Subject;

    [Fact]
    public void DrawImage_PaintsTheUnitSquareMappedOntoTheBox()
    {
        using var doc = PdfDocument.CreateNew();
        var page = doc.Pages.AddBlank(200, 200);
        using var g = page.GetGraphics();

        g.DrawImage(Rgba(), 10, 20, 100, 50);

        g.GetOperators().Should().Be("q\n100 0 0 50 10 20 cm\n/Im1 Do\nQ\n");
    }

    [Fact]
    public void DrawImage_RgbWithAlpha_IsAnRgbImageWithItsAlphaAsSoftMask()
    {
        using var doc = PdfDocument.CreateNew();
        var page = doc.Pages.AddBlank(200, 200);
        using (var g = page.GetGraphics())
            g.DrawImage(Rgba(), 0, 0, 10, 10);

        var image = Image(page, "Im1");
        image.GetDirectNameOrNull("Subtype").Should().Be("Image");
        (image.GetDirectInt("Width"), image.GetDirectInt("Height"), image.GetDirectInt("BitsPerComponent")).Should().Be((2, 2, 8));
        image.GetDirectNameOrNull("ColorSpace").Should().Be("DeviceRGB");
        image.DecodedData.Should().Equal(255, 0, 0, 0, 255, 0, 0, 0, 255, 9, 9, 9);

        var mask = doc.Resolve(image.GetOptional("SMask")!).Should().BeOfType<PdfStream>().Subject;
        mask.GetDirectNameOrNull("ColorSpace").Should().Be("DeviceGray");
        mask.DecodedData.Should().Equal(255, 128, 0, 255);
    }

    [Fact]
    public void DrawImage_OpaqueRgb_HasNoSoftMask()
    {
        using var doc = PdfDocument.CreateNew();
        var page = doc.Pages.AddBlank(200, 200);
        using (var g = page.GetGraphics())
            g.DrawImage(Opaque(), 0, 0, 10, 10);

        Image(page, "Im1").ContainsKey("SMask").Should().BeFalse();
        Image(page, "Im1").DecodedData.Should().Equal(1, 2, 3);
    }

    [Theory]
    [InlineData(0xC0, 3, "DeviceRGB")]
    [InlineData(0xC2, 1, "DeviceGray")]
    public void DrawImage_Jpeg_IsEmbeddedAsIsWithDctDecode(byte sof, int components, string colorSpace)
    {
        var jpeg = JpegHeader(sof, 640, 480, components);
        using var doc = PdfDocument.CreateNew();
        var page = doc.Pages.AddBlank(200, 200);
        using (var g = page.GetGraphics())
            g.DrawImage(PdfImage.FromJpeg(jpeg), 0, 0, 10, 10);

        var image = Image(page, "Im1");
        image.GetDirectNameOrNull("Filter").Should().Be("DCTDecode");
        (image.GetDirectInt("Width"), image.GetDirectInt("Height")).Should().Be((640, 480));
        image.GetDirectNameOrNull("ColorSpace").Should().Be(colorSpace);
        image.EncodedData.Should().Equal(jpeg);
    }

    [Fact]
    public void DrawImage_EqualImagesTwice_AddOneXObject_EvenAcrossGraphicsContexts()
    {
        using var doc = PdfDocument.CreateNew();
        var page = doc.Pages.AddBlank(200, 200);
        using (var g = page.GetGraphics())
        {
            g.DrawImage(Rgba(), 0, 0, 10, 10);
            g.DrawImage(Rgba(), 50, 50, 10, 10);
            g.DrawImage(Opaque(), 0, 0, 10, 10);
            g.GetOperators().Should().Contain("/Im1 Do\nQ\nq\n10 0 0 10 50 50 cm\n/Im1 Do").And.Contain("/Im2 Do");
        }
        using (var g = page.GetGraphics())
        {
            g.DrawImage(Rgba(), 0, 0, 10, 10);
            g.GetOperators().Should().Contain("/Im1 Do");
        }

        page.GetXObject("Im3").Should().BeNull();
    }

    /// <summary>Image XObject streams in a saved file, counted from its bytes (streams are never inside object streams).</summary>
    private static int ImageStreamsIn(byte[] pdf) =>
        System.Text.RegularExpressions.Regex.Matches(System.Text.Encoding.Latin1.GetString(pdf), @"/Subtype\s*/Image\b").Count;

    [Fact]
    public void DrawImage_EqualImagesOnThreePages_ShareOneXObject_AndTwoImagesStayTwo()
    {
        byte[] saved;
        using (var doc = PdfDocument.CreateNew())
        {
            for (int i = 0; i < 3; i++)
            {
                using var g = doc.Pages.AddBlank(200, 200).GetGraphics();
                g.DrawImage(Rgba(), 0, 0, 10, 10);
                if (i == 2)
                    g.DrawImage(Opaque(), 0, 0, 10, 10);
            }
            saved = doc.SaveToBytes();
        }

        // One RGB image and its soft mask, plus the opaque image: not 3 x 2 + 1.
        ImageStreamsIn(saved).Should().Be(3);
        using var reopened = PdfDocument.Open(saved);
        var shared = Enumerable.Range(1, 3)
            .Select(n => reopened.GetPage(n).Resources!.ResolveDictionary(reopened, "XObject")!.GetOptional("Im1"))
            .Should().AllBeOfType<PdfReference>().Subject.Cast<PdfReference>().ToList();
        shared.Select(r => r.ObjectNum).Distinct().Should().ContainSingle();
        Image(reopened.GetPage(3), "Im2").DecodedData.Should().Equal(1, 2, 3);
    }

    [Fact]
    public void DrawImage_AfterThePagesHoldingTheSharedImageAreRemoved_StillWritesIt()
    {
        byte[] saved;
        using (var doc = PdfDocument.CreateNew())
        {
            for (int i = 0; i < 2; i++)
                using (var g = doc.Pages.AddBlank(200, 200).GetGraphics())
                    g.DrawImage(Rgba(), 0, 0, 10, 10);
            doc.Pages.AddBlank(200, 200);
            doc.Pages.RemoveAt(0);
            doc.Pages.RemoveAt(0);
            using (var g = doc.GetPage(1).GetGraphics())
                g.DrawImage(Rgba(), 0, 0, 10, 10);
            saved = doc.SaveToBytes();
        }

        using var reopened = PdfDocument.Open(saved);
        var image = Image(reopened.GetPage(1), "Im1");
        image.DecodedData.Should().Equal(255, 0, 0, 0, 255, 0, 0, 0, 255, 9, 9, 9);
        reopened.Resolve(image.GetOptional("SMask")!).Should().BeOfType<PdfStream>()
            .Which.DecodedData.Should().Equal(255, 128, 0, 255);
    }

    [Fact]
    public void DrawImage_AfterItsCachedXObjectIsRemoved_RebuildsTheImage()
    {
        using var doc = PdfDocument.CreateNew();
        var image = Rgba();
        var first = doc.Pages.AddBlank(200, 200);
        using (var graphics = first.GetGraphics())
            graphics.DrawImage(image, 0, 0, 10, 10);

        var removed = first.Resources!.ResolveDictionary(doc, "XObject")!
            .GetOptional("Im1").Should().BeOfType<PdfReference>().Subject;
        doc.RemoveObject(removed.ObjectNum);

        var second = doc.Pages.AddBlank(200, 200);
        using (var graphics = second.GetGraphics())
            graphics.DrawImage(image, 0, 0, 10, 10);

        var rebuilt = second.Resources!.ResolveDictionary(doc, "XObject")!
            .GetOptional("Im1").Should().BeOfType<PdfReference>().Subject;
        rebuilt.ObjectNum.Should().NotBe(removed.ObjectNum);
        doc.Resolve(rebuilt).Should().BeOfType<PdfStream>()
            .Which.GetDirectNameOrNull("Subtype").Should().Be("Image");
    }

    [Theory]
    [InlineData("replace")]
    [InlineData("dictionary")]
    [InlineData("pixels")]
    [InlineData("mask-remove")]
    [InlineData("mask-replace")]
    [InlineData("mask-pixels")]
    public void DrawImage_AfterItsSharedImageOrMaskIsChanged_RebuildsOriginalContent(string mutation)
    {
        // #1919: the root reference and all dependent content must still match.
        using var doc = PdfDocument.CreateNew();
        var first = doc.Pages.AddBlank(200, 200);
        using (var graphics = first.GetGraphics())
            graphics.DrawImage(Rgba(), 0, 0, 10, 10);
        var oldReference = (PdfReference)first.Resources!.ResolveDictionary(doc, "XObject")!["Im1"];
        var oldImage = Image(first, "Im1");
        var maskReference = (PdfReference)oldImage["SMask"];
        switch (mutation)
        {
            case "replace": doc.ReplaceIndirectObject(oldReference.ObjectNum, new PdfDictionary()); break;
            case "dictionary": oldImage.SetName("ColorSpace", "DeviceGray"); break;
            case "pixels": oldImage.DecodedData[0] = 0; break;
            case "mask-remove": doc.RemoveObject(maskReference.ObjectNum); break;
            case "mask-replace": doc.ReplaceIndirectObject(maskReference.ObjectNum, new PdfStream([0, 0, 0, 0])); break;
            case "mask-pixels": ((PdfStream)doc.Resolve(maskReference)).DecodedData[0] = 0; break;
        }

        var second = doc.Pages.AddBlank(200, 200);
        using (var graphics = second.GetGraphics())
            graphics.DrawImage(Rgba(), 0, 0, 10, 10);
        var newReference = (PdfReference)second.Resources!.ResolveDictionary(doc, "XObject")!["Im1"];
        newReference.ObjectNum.Should().NotBe(oldReference.ObjectNum);
        var rebuilt = Image(second, "Im1");
        rebuilt.GetDirectNameOrNull("ColorSpace").Should().Be("DeviceRGB");
        rebuilt.DecodedData.Should().Equal(255, 0, 0, 0, 255, 0, 0, 0, 255, 9, 9, 9);
        ((PdfStream)doc.Resolve(rebuilt["SMask"])).DecodedData.Should().Equal(255, 128, 0, 255);

        using var reopened = PdfDocument.Open(doc.SaveToBytes());
        Image(reopened.GetPage(2), "Im1").DecodedData.Should().Equal(rebuilt.DecodedData);
    }

    [Fact]
    public void DrawImage_SkipsXObjectNamesAlreadyOnThePage()
    {
        using var doc = PdfDocument.CreateNew();
        var page = doc.Pages.AddBlank(200, 200);
        var xobjects = new PdfDictionary();
        xobjects["Im1"] = new PdfStream();
        var resources = new PdfDictionary();
        resources["XObject"] = xobjects;
        page.Dictionary["Resources"] = resources;

        using var g = page.GetGraphics();
        g.DrawImage(Rgba(), 0, 0, 10, 10);

        g.GetOperators().Should().Contain("/Im2 Do");
        xobjects.Keys.Select(k => k.Value).Should().Equal("Im1", "Im2");
    }

    [Fact]
    public void DrawImage_AfterATranslucentFill_PaintsAtFullOpacity()
    {
        using var doc = PdfDocument.CreateNew();
        var page = doc.Pages.AddBlank(200, 200);
        using var g = page.GetGraphics();
        g.DrawRectangle(0, 0, 5, 5, new PdfBrush(PdfColor.Red) { Opacity = 0.5 });
        g.DrawImage(Rgba(), 0, 0, 10, 10);

        g.GetOperators().Should().EndWith("f\n/GS2 gs\nq\n10 0 0 10 0 0 cm\n/Im1 Do\nQ\n");
        page.GetExtGState("GS2")!.GetOptional("ca")!.GetInt().Should().Be(1);
    }

    [Fact]
    public void DrawImage_SurvivesSaveAndReopen()
    {
        byte[] saved;
        using (var doc = PdfDocument.CreateNew())
        {
            var page = doc.Pages.AddBlank(200, 200);
            using (var g = page.GetGraphics())
                g.DrawImage(Rgba(), 10, 20, 100, 50);
            saved = doc.SaveToBytes();
        }

        using var reopened = PdfDocument.Open(saved);
        var p = reopened.GetPage(1);
        System.Text.Encoding.Latin1.GetString(p.GetContentStreamBytes()).Should().Contain("q\n100 0 0 50 10 20 cm\n/Im1 Do\nQ\n");
        var image = Image(p, "Im1");
        image.DecodedData.Should().Equal(255, 0, 0, 0, 255, 0, 0, 0, 255, 9, 9, 9);
        reopened.Resolve(image.GetOptional("SMask")!).Should().BeOfType<PdfStream>()
            .Which.DecodedData.Should().Equal(255, 128, 0, 255);
    }

    /// <summary>#2906: every reader of a JPEG's segments passes over what lies between them, as decoders do.</summary>
    [Fact]
    public void Jpeg_WithStrayBytesBetweenItsSegments_IsRead_AndLosesThemWithItsMetadata()
    {
        byte[] start = [0xFF, 0xD8], stray = [1, 2, 0xFF, 0x00, 3, 0xFF], end = [0xFF, 0xD9];
        byte[] jfif = [0xFF, 0xE0, 0, 16, .. "JFIF\0"u8, 1, 1, 2, 0, 100, 0, 50, 0, 0];
        byte[] comment = [0xFF, 0xFE, 0, 8, .. "SECRET"u8];
        byte[] frame = JpegHeader(0xC0, 10, 20, 3)[2..^2];
        byte[] scan = [0xFF, 0xDA, 0, 3, 7, 5, 0xFF, 0, 6, 0xFF, 0xD0, 8];
        byte[] jpeg = [.. start, .. jfif, .. stray, .. comment, .. stray, .. frame, .. scan, .. end, .. "AFTER"u8];

        var image = PdfImage.FromJpeg(jpeg);
        (image.Width, image.Height).Should().Be((10, 20));
        JpegSegmentReader.ReadDensity(jpeg).Should().Be((254.0, 127.0));
        JpegMetadata.Strip(jpeg).Should().Equal([.. start, .. jfif, .. frame, .. scan, .. end]);
        JpegMetadata.Strip([.. start, .. jfif, .. frame, .. scan]).Should().Equal([.. start, .. jfif, .. frame, .. scan, .. end], "a JPEG cut short is finished");
    }

    [Theory]
    [InlineData("MM\0*\0\0\0\b\0\u0001\u0001\u0012\0\u0003\0\0\0\u0001\0\u0006\0\0", 6)]
    [InlineData("II*\0\b\0\0\0\u0001\0\u0012\u0001\u0003\0\u0001\0\0\0\u0003\0\0\0", 3)]
    [InlineData("MM\0*\0\0\0\b\0\u0001\u0001\u0012\0\u0003\0\0\0\u0001\0\u0009\0\0", 1)] // there is no 9
    [InlineData("MM\0*\0\0\0\b\0\u0001\u0001\u0012\0\u0003", 1)] // cut short
    [InlineData("MM\0*\u007F\0\0\b\0\u0001\u0001\u0012", 1)] // the directory is outside
    public void Jpeg_SaysWhichWayUpItGoes(string exif, int orientation)
    {
        byte[] body = [.. "Exif\0\0"u8, .. System.Text.Encoding.Latin1.GetBytes(exif)];
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xFE, 0, 3, 1, 0xFF, 0xE1, 0, (byte)(body.Length + 2), .. body, .. JpegHeader(0xC0, 10, 20, 3)[2..]];

        JpegSegmentReader.ReadOrientation(jpeg).Should().Be(orientation);
        JpegSegmentReader.ReadOrientation(JpegHeader(0xC0, 10, 20, 3)).Should().Be(1);
    }

    [Fact]
    public void Jpeg_WhoseSegmentsCannotBeFollowed_IsNotStripped()
    {
        byte[] scan = [0xFF, 0xDA, 0, 3, 7, 5];
        foreach (byte[] damaged in (byte[][])[[0xFF, 0xD8, 1, 2, 3], [0xFF, 0xD8, .. scan, 0xFF, 0xC4, 0, 1, 9], [0xFF, 0xD8, 0xFF, 0xD9]])
            FluentActions.Invoking(() => JpegMetadata.Strip(damaged)).Should().Throw<ArgumentException>();
    }

    public static TheoryData<string, byte[]> Unsupported => new()
    {
        { "not an image", [1, 2, 3, 4] },
        { "PNG", [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A] },
        { "CMYK JPEG", JpegHeader(0xC0, 10, 10, 4) },
        { "12-bit JPEG", JpegHeader(0xC1, 10, 10, 3, precision: 12) },
        { "lossless JPEG", JpegHeader(0xC3, 10, 10, 3) },
        { "JPEG with its height in a DNL segment", JpegHeader(0xC0, 10, 0, 3) },
    };

    [Theory]
    [MemberData(nameof(Unsupported))]
    public void FromJpeg_UnsupportedImage_Throws(string what, byte[] bytes) =>
        FluentActions.Invoking(() => PdfImage.FromJpeg(bytes)).Should().Throw<ArgumentException>(what);

    [Theory]
    [InlineData(0, 1, 0, null)]
    [InlineData(2, 2, 11, null)]
    [InlineData(2, 2, 13, null)]
    [InlineData(2, 2, 12, 3)]
    [InlineData(2, 2, 12, 5)]
    public void FromRgb_SizeAndLengthsMustAgree(int width, int height, int rgbLength, int? alphaLength) =>
        FluentActions.Invoking(() => PdfImage.FromRgb(width, height, new byte[rgbLength], alphaLength is { } a ? new byte[a] : null))
            .Should().Throw<ArgumentException>();

    [Fact]
    public void FromRgb_CopiesItsPixels_SoLaterChangesToTheArrayDoNotReachTheImage()
    {
        byte[] rgb = [1, 2, 3];
        var image = PdfImage.FromRgb(1, 1, rgb);
        rgb[0] = 99;
        using var doc = PdfDocument.CreateNew();
        var page = doc.Pages.AddBlank(200, 200);
        using (var g = page.GetGraphics())
            g.DrawImage(image, 0, 0, 10, 10);

        Image(page, "Im1").DecodedData.Should().Equal(1, 2, 3);
    }

    [Fact]
    public void Identity_DependsOnSizeAndAlpha_NotOnlyOnTheRgbBytes()
    {
        byte[] six = [1, 2, 3, 4, 5, 6];
        var identities = new[]
        {
            PdfImage.FromRgb(2, 1, six).Identity,
            PdfImage.FromRgb(1, 2, six).Identity,
            PdfImage.FromRgb(2, 1, six, [255, 0]).Identity,
            PdfImage.FromRgb(2, 1, six, [255, 1]).Identity,
        };
        identities.Should().OnlyHaveUniqueItems();
        PdfImage.FromRgb(2, 1, (byte[])six.Clone()).Identity.Should().Be(identities[0]);
    }

    [Fact]
    public void MixedDrawingWithImages_EveryPathObjectIsWellFormed()
    {
        using var doc = PdfDocument.CreateNew();
        var page = doc.Pages.AddBlank(200, 200);
        using var g = page.GetGraphics();
        g.SaveState();
        g.ClipRectangle(0, 0, 100, 100);
        g.DrawImage(Rgba(), 0, 0, 50, 50);
        g.DrawCircle(50, 50, 20, PdfBrush.Blue, PdfPen.Black);
        g.MoveTo(0, 0);
        g.DrawImage(Rgba(), 10, 10, 50, 50);
        g.LineTo(10, 10);
        g.Stroke(PdfPen.Black);
        g.RestoreState();

        PdfGraphicsOperatorOrderTests.AssertPathObjectsWellFormed(g.GetOperators());
    }
}
