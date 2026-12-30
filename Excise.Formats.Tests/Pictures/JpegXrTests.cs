using System.Security.Cryptography;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Objects.Primitives;
using Excise.Rendering;
using Excise.Formats.Pictures.JpegXr;
using SkiaSharp;
using Xunit;

using Excise.Formats.Tests.Xps;

namespace Excise.Formats.Tests.Pictures;

/// <summary>JPEG XR pictures (#2929), made with the encoder of jxrlib, Microsoft's reference library.</summary>
public class JpegXrTests
{
    private static byte[] File(string name)
    {
        using var resource = typeof(JpegXrTests).Assembly.GetManifestResourceStream(name + ".jxr")!;
        using var copy = new MemoryStream();
        resource.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>The bytes of the PDF image and of its soft mask.</summary>
    private static (int Width, int Height, byte[] Colors, byte[] Opacity) Decode(byte[] file)
    {
        using var document = PdfDocument.CreateNew();
        var image = JpegXrPicture.Read(file).ToImage(document);
        var stream = (PdfStream)document.Resolve(document.GetOrAddDrawnImage(image))!;
        var mask = stream.GetOptional("SMask") is { } smask ? (PdfStream)document.Resolve(smask) : null;
        return (image.Width, image.Height, stream.DecodedData.ToArray(), mask?.DecodedData.ToArray() ?? []);
    }

    /// <summary>Each hash is of the picture as jxrlib's own decoder writes it: the colours, then the opacity.</summary>
    [Theory]
    [InlineData("gray-lossless", 40, 24, "80320D4EED05F1D88D8B96B46ADAF3AAC60525E345459E8F6F051FFC7A39B914")]
    [InlineData("color-420-overlap", 72, 40, "0967321382B939EA398B418766DD6BAFB98AAD154C509F6DEBBBEB044167F2F4")]
    [InlineData("color-422-spatial", 40, 40, "68E7B3C0C42F72CFD07EC30B5000AE29B8B34252706716A2C75669CC7C4208A5")]
    [InlineData("color-tiles", 72, 56, "04AB87A91DFF7806FC003C18A9B3E83E5D368312F9354B3E23985D8D7B852409")]
    [InlineData("color-dc-lowpass", 40, 24, "6F076B9C8706E53CC5EBE161925DF15F8DD567D7C57DB4B25F130D1D9A6E4FE4")]
    [InlineData("cmyk", 40, 24, "70DA065B5548FAAA05A6001769B81B2CF8797E05E6E9A41B123A1B80C20C01E9")]
    [InlineData("alpha-inside", 40, 24, "4C6DD30EC3B48F5015CD2583FBE4BD1C89B49230B74F9E8BFDEA6A10E445CB78")]
    [InlineData("alpha-apart", 40, 24, "2FE7C6C55BFD2EB127CCD091155320ADC207EAF08282C63B063278D7873792A7")]
    [InlineData("first-version", 56, 40, "CB18E13521E9FE8846B998E591D2D87DA69146A1DD83DF0B2DACFEF824AE23ED")]
    public void APicture_ComesOutAsInJxrlib(string name, int width, int height, string hash)
    {
        var (w, h, colors, opacity) = Decode(File(name));
        (w, h).Should().Be((width, height));
        Convert.ToHexString(SHA256.HashData([.. colors, .. opacity])).Should().Be(hash);
    }

    /// <summary>Five bars. Floats store light, where 0.5 is a fairly bright gray and more than 1 is still white.</summary>
    [Theory]
    [InlineData("half", new[] { 0, 0, 188, 255, 255 })]
    [InlineData("sixteen", new[] { 0, 64, 128, 191, 255 })]
    public void DeepColors_BecomeEightBits(string name, int[] bars)
    {
        var (width, _, colors, _) = Decode(File(name));
        width.Should().Be(80);
        for (var bar = 0; bar < bars.Length; bar++)
            colors.AsSpan((bar * 16 + 8) * 3, 3).ToArray().Should().AllBeEquivalentTo((byte)bars[bar], $"bar {bar} has one gray");
    }

    /// <summary>What the file says about turning it: here a quarter to the right, and mirrored from top to bottom.</summary>
    [Theory]
    [InlineData(0, "RGBY")]
    [InlineData(1, "BYRG")]
    [InlineData(2, "GRYB")]
    [InlineData(4, "BRYG")]
    public void ATurnedPicture_IsUpright(byte turn, string corners)
    {
        var file = File("quarters");
        var tag = file.AsSpan().IndexOf([(byte)0x02, (byte)0xBC]);
        file[tag + 8] = turn;
        var (width, height, colors, _) = Decode(file);
        char At(int x, int y) => colors.AsSpan((y * width + x) * 3, 3) switch
        {
            [255, 0, 0] => 'R',
            [0, 255, 0] => 'G',
            [0, 0, 255] => 'B',
            [255, 255, 0] => 'Y',
            _ => '?',
        };
        new string([At(4, 4), At(width - 4, 4), At(4, height - 4), At(width - 4, height - 4)]).Should().Be(corners);
    }

    [Fact]
    public void ADamagedPicture_IsRefusedOrReadInPart()
    {
        foreach (var name in new[] { "color-420-overlap", "color-tiles", "alpha-inside", "first-version" })
        {
            var file = File(name);
            for (var i = 0; i < file.Length; i += 3)
            {
                var changed = (byte[])file.Clone();
                changed[i] ^= 0x55;
                foreach (var damaged in new[] { changed, file[..i] })
                {
                    try
                    {
                        JpegXrPicture.Read(damaged);
                    }
                    catch (InvalidDataException)
                    {
                        // Said on the page.
                    }
                }
            }
        }
    }

    [Fact]
    public void APictureOnAPage_IsDrawn()
    {
        using var file = new XpsFile().Part("/Resources/quarters.wdp", File("quarters")).Page(
            "<Path Data=\"M 0,0 H 400 V 300 H 0 z\"><Path.Fill><ImageBrush ImageSource=\"/Resources/quarters.wdp\" ViewboxUnits=\"Absolute\" "
            + "ViewportUnits=\"Absolute\" Viewbox=\"0,0,32,32\" Viewport=\"0,0,400,300\"/></Path.Fill></Path>");
        using var document = file.ToPdf();
        using var drawn = new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 96 });
        new[] { drawn.GetPixel(100, 75), drawn.GetPixel(300, 75), drawn.GetPixel(100, 225), drawn.GetPixel(300, 225) }
            .Should().Equal(SKColors.Red, SKColors.Lime, SKColors.Blue, SKColors.Yellow);
    }
}
