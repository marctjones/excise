using Excise.Objects;
using Excise.Rendering.Images.Decoding;
using AwesomeAssertions;
using BitMiracle.LibJpeg.Classic;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>The limits in <see cref="LibJpegGuard"/> and the decoding bugs fixed in Excise.LibJpeg (#2579-#2582, #2585).</summary>
public sealed class LibJpegGuardTests
{
    private const int Size = 64;

    [Fact]
    public void ProgressiveWithRestartMarkers_DecodesLikeTheSameImageWithoutThem()
    {
        var restarts = Encode(compressor => compressor.Restart_interval = 1);
        restarts.AsSpan().IndexOf([(byte)0xFF, (byte)0xD0]).Should().BePositive("precondition: it has restart markers");

        var expected = Reduce(Encode());
        expected.Should().NotBeNull();
        Reduce(restarts).Should().Equal(expected);

        using var bitmap = DctImageDecoder.Decode(Request(restarts), out _);
        using var plain = DctImageDecoder.Decode(Request(Encode()), out _);
        bitmap!.Bytes.Should().Equal(plain!.Bytes);
    }

    [Theory]
    [InlineData(1, 3)]
    [InlineData(1, 4)]
    [InlineData(3, 1)]
    public void ChromaSubsampledByThreeOrFour_KeepsItsColours(int h, int v)
    {
        (byte R, byte G, byte B)[] quadrants = [(200, 40, 40), (40, 160, 40), (40, 40, 200), (180, 180, 40)];
        var jpeg = Encode(
            compressor =>
            {
                compressor.Component_info[0].H_samp_factor = h;
                compressor.Component_info[0].V_samp_factor = v;
                // Else chroma at 1/4 height needs an 8x16 transform the encoder does not have.
                compressor.do_fancy_downsampling = false;
            },
            (x, y) => quadrants[(y < Size / 2 ? 0 : 2) + (x < Size / 2 ? 0 : 1)]);

        var samples = Reduce(jpeg);

        samples.Should().NotBeNull();
        for (var q = 0; q < 4; q++)
        {
            // Well away from the edges between the colours.
            var offset = (((q < 2 ? 8 : 56) * Size) + (q % 2 == 0 ? 8 : 56)) * 3;
            ((int)samples![offset]).Should().BeCloseTo(quadrants[q].R, 12);
            ((int)samples[offset + 1]).Should().BeCloseTo(quadrants[q].G, 12);
            ((int)samples[offset + 2]).Should().BeCloseTo(quadrants[q].B, 12);
        }
    }

    [Fact]
    public void SamplesPastWhite_StayWhite()
    {
        var jpeg = Encode(pixel: (_, _) => (255, 255, 255));
        // Raise the luma table's first step from 8 to 24: white becomes 509, which clamps to 255.
        var table = jpeg.AsSpan().IndexOf([(byte)0xFF, (byte)0xDB]) + 5; // FF DB, length, table number
        jpeg[table].Should().Be(8, "precondition: quality 75");
        jpeg[table] = 24;

        Reduce(jpeg).Should().OnlyContain(sample => sample == 255);
    }

    [Fact]
    public void MoreScansThanTheLimit_AreRefusedByEveryDecoder()
    {
        var jpeg = Encode();
        var lastScan = jpeg.AsSpan().LastIndexOf([(byte)0xFF, (byte)0xDA]);
        var scan = jpeg[lastScan..^2];
        byte[] many = [.. jpeg[..^2], .. Enumerable.Repeat(scan, LibJpegGuard.MaxScans).SelectMany(s => s), 0xFF, 0xD9];

        var viaLibJpeg = () => DctImageDecoder.Decode(Request(many), out _);
        var asPicture = () => EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(many));

        viaLibJpeg.Should().Throw<PdfParseException>().Where(ex => ex.IsResourceGuard);
        asPicture.Should().Throw<PdfParseException>().Where(ex => ex.IsResourceGuard);
        Reduce(many).Should().BeNull();
    }

    [Fact]
    public void ProgressiveCutShort_DrawsWhatItHas_AndReduceFileSizeLeavesItAlone()
    {
        var jpeg = Encode();
        var lastScan = jpeg.AsSpan().LastIndexOf([(byte)0xFF, (byte)0xDA]);
        var cut = jpeg[..(lastScan + 12)];

        using var bitmap = DctImageDecoder.Decode(Request(cut), out var failure);

        bitmap.Should().NotBeNull();
        failure.Should().Be(DctImageDecoder.DctDecodeFailure.None);
        Reduce(cut).Should().BeNull();
    }

    private static DctImageDecodeRequest Request(byte[] jpeg)
        => new(jpeg, Size, Size, Size, Size, "DeviceRGB", 1, null, null, null, CancellationToken.None);

    private static byte[]? Reduce(byte[] jpeg)
        => PdfImageCodecs.CreateJpegCodec().Decode(jpeg, Size, Size, 3, colorTransform: null);

    /// <summary>A progressive YCbCr JPEG: a 4:2:0 gradient unless told otherwise.</summary>
    private static byte[] Encode(
        Action<jpeg_compress_struct>? configure = null, Func<int, int, (byte R, byte G, byte B)>? pixel = null)
    {
        using var output = new MemoryStream();
        var compressor = new jpeg_compress_struct();
        compressor.jpeg_stdio_dest(output);
        compressor.Image_width = Size;
        compressor.Image_height = Size;
        compressor.Input_components = 3;
        compressor.In_color_space = J_COLOR_SPACE.JCS_RGB;
        compressor.jpeg_set_defaults();
        compressor.jpeg_simple_progression();
        configure?.Invoke(compressor);
        compressor.jpeg_start_compress(true);
        var row = new[] { new byte[Size * 3] };
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < row[0].Length; x++)
                row[0][x] = (byte)((x * 5) ^ (y * 7));
            for (var x = 0; pixel != null && x < Size; x++)
                (row[0][x * 3], row[0][(x * 3) + 1], row[0][(x * 3) + 2]) = pixel(x, y);
            compressor.jpeg_write_scanlines(row, 1);
        }

        compressor.jpeg_finish_compress();
        return output.ToArray();
    }
}
