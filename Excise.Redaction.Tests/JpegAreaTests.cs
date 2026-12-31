using System.Text;
using AwesomeAssertions;
using BitMiracle.LibJpeg.Classic;
using Excise.Core.Document;
using Excise.Objects.Pictures;
using Excise.Objects.Primitives;
using Excise.Redaction.Pictures;
using Excise.TestSupport;
using Xunit;

namespace Excise.Redaction.Tests;

/// <summary>#1195 for JPEGs: only the area goes, and what stays isn't compressed again.</summary>
public class JpegAreaTests
{
    private const int Width = 160, Height = 96;

    [Theory]
    [InlineData(1, 1, false)]
    [InlineData(3, 1, false)]
    [InlineData(3, 2, false)]
    [InlineData(3, 2, true)]
    [InlineData(4, 1, false)]
    [InlineData(4, 2, false)]
    public void WhatWasUnderTheArea_IsNotInTheResult(int components, int sampling, bool progressive)
    {
        // Whole blocks, so nothing of the area is in a block that stays.
        PixelBox area = new(48, 32, 96, 64);
        var one = Jpeg(components, sampling, progressive, area, seed: 1);
        var other = Jpeg(components, sampling, progressive, area, seed: 2);
        one.Should().NotEqual(other);

        var blanked = JpegArea.Blank(one, Width, Height, components, [area]);

        blanked.Should().NotBeNull();
        JpegArea.Blank(other, Width, Height, components, [area]).Should().Equal(blanked);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 2)]
    [InlineData(4, 1)]
    public void ThePictureAroundTheArea_KeepsItsPixels(int components, int sampling)
    {
        PixelBox area = new(51, 37, 90, 58);
        var jpeg = Jpeg(components, sampling, false, area, seed: 1);

        var blanked = JpegArea.Blank(jpeg, Width, Height, components, [area])!;

        blanked.Length.Should().BeLessThan(jpeg.Length);
        var before = JpegArea.Brightness(jpeg, Width, Height, components, null)!;
        var after = JpegArea.Brightness(blanked, Width, Height, components, null)!;
        var inside = new List<byte>();
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
            {
                var (was, now) = (before[y * Width + x], after[y * Width + x]);
                if (x >= area.Left && x < area.Right && y >= area.Top && y < area.Bottom)
                {
                    // Off the edge, where a whole block goes black.
                    if (x is >= 56 and < 88 && y is >= 40 and < 56) inside.Add(now);
                }
                else if (x < 48 || x >= 96 || y < 32 || y >= 64) now.Should().Be(was, "({0},{1}) is in a block of its own", x, y);
                else Math.Abs(now - was).Should().BeLessThan(40, "({0},{1}) is only coded again", x, y);
            }
        inside.Should().OnlyContain(b => b < 3);
    }

    [Fact]
    public void WhatStandsBesideThePicture_Goes_AndTheColorsKeepTheirMeaning()
    {
        PixelBox area = new(48, 32, 96, 64);
        var plain = Jpeg(3, 1, false, area, seed: 1);
        byte[] adobe = [0xFF, 0xEE, 0, 14, .. "Adobe"u8, 0, 100, 0, 0, 0, 0, 0];
        byte[] thumbnail = [0xFF, 0xE0, 0, 10, .. "JFXX\0"u8, 0x10, 1, 2];
        byte[] exif = [0xFF, 0xE1, 0, 10, .. "Zanzibar"u8];
        byte[] jpeg = [.. plain[..2], .. adobe, .. thumbnail, .. exif, .. plain[2..]];

        var blanked = JpegArea.Blank(jpeg, Width, Height, 3, [area])!;

        var markers = new List<byte>();
        var reader = new JpegSegmentReader(blanked);
        while (reader.Read()) markers.Add(reader.Marker);
        markers.Count(m => m == JpegSegmentReader.App14).Should().Be(1);
        markers.Count(m => m == JpegSegmentReader.App0).Should().Be(1, "only JFIF, without the small picture");
        var text = Encoding.Latin1.GetString(blanked);
        text.Should().NotContain("JFXX").And.NotContain("Zanzibar").And.Contain("Adobe");
    }

    [Fact]
    public void ADamagedOrDifferentJpeg_IsNotEdited()
    {
        PixelBox area = new(48, 32, 96, 64);
        var jpeg = Jpeg(3, 1, false, area, seed: 1);

        JpegArea.Blank(jpeg, Width + 1, Height, 3, [area]).Should().BeNull();
        JpegArea.Blank(jpeg, Width, Height, 1, [area]).Should().BeNull();
        JpegArea.Blank(jpeg[..(jpeg.Length / 2)], Width, Height, 3, [area]).Should().BeNull();
        JpegArea.Blank([1, 2, 3], Width, Height, 3, [area]).Should().BeNull();
    }

    [Theory]
    [InlineData("/DeviceRGB", true)]
    [InlineData("[/ICCBased 6 0 R]", true)]
    [InlineData("[/Separation /Spot /DeviceRGB 6 0 R]", false)]
    public void AnAreaOnAPage_TakesOnlyThatPartOfThePicture(string colorSpace, bool partly)
    {
        PixelBox secret = new(48, 32, 96, 64);
        var jpeg = Jpeg(3, 2, false, secret, seed: 1);
        using var document = PdfDocument.Open(RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /XObject << /Im 5 0 R >> >> >>",
            RawPdf.Stream($"q {Width} 0 0 {Height} 100 500 cm /Im Do Q"),
            RawPdf.Stream(Encoding.Latin1.GetString(jpeg),
                $"/Type /XObject /Subtype /Image /Width {Width} /Height {Height} /BitsPerComponent 8 /ColorSpace {colorSpace} /Filter /DCTDecode"),
            RawPdf.Stream("no profile", "/N 3")]));

        document.GetPage(1).RedactArea(new PdfRectangle(148.25, 532.25, 195.75, 563.75), RedactionOptions.Default);

        using var saved = PdfDocument.Open(document.SaveToBytes());
        var page = saved.GetPage(1);
        var pictures = page.GetContentStream().Operators.Where(o => o.Name == "Do").ToList();
        pictures.Should().HaveCount(partly ? 1 : 0);
        if (!partly) return;
        var image = (PdfStream)page.GetXObject(pictures[0].GetName(0)!)!;
        image.Filters.Should().Equal("DCTDecode");
        image.DecodedData.Should().Equal(JpegArea.Blank(jpeg, Width, Height, 3, [secret]));
    }

    /// <summary>A picture with soft shades, and in the area other pixels for each seed.</summary>
    private static byte[] Jpeg(int components, int sampling, bool progressive, PixelBox area, int seed)
    {
        var random = new Random(seed);
        var compressor = new jpeg_compress_struct();
        using var output = new MemoryStream();
        compressor.jpeg_stdio_dest(output);
        (compressor.Image_width, compressor.Image_height, compressor.Input_components) = (Width, Height, components);
        compressor.In_color_space = components switch { 1 => J_COLOR_SPACE.JCS_GRAYSCALE, 3 => J_COLOR_SPACE.JCS_RGB, _ => J_COLOR_SPACE.JCS_CMYK };
        compressor.jpeg_set_defaults();
        if (components == 4 && sampling == 2) compressor.jpeg_set_colorspace(J_COLOR_SPACE.JCS_YCCK);
        compressor.jpeg_set_quality(85, true);
        compressor.Component_info[0].H_samp_factor = compressor.Component_info[0].V_samp_factor = sampling;
        if (progressive) compressor.jpeg_simple_progression();
        compressor.jpeg_start_compress(true);
        for (var y = 0; y < Height; y++)
        {
            var row = new byte[Width * components];
            for (var x = 0; x < Width; x++)
                for (var c = 0; c < components; c++)
                    row[x * components + c] = x >= area.Left && x < area.Right && y >= area.Top && y < area.Bottom
                        ? (byte)random.Next(256)
                        : (byte)(150 + 50 * Math.Sin((x + 2 * y * (c + 1)) / 25.0));
            compressor.jpeg_write_scanlines([row], 1);
        }
        compressor.jpeg_finish_compress();
        return output.ToArray();
    }
}
