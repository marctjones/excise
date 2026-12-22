using AwesomeAssertions;
using BitMiracle.LibJpeg.Classic;
using Excise.Core.Parsing;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>The limits around LibJpeg.NET: <see cref="LibJpegGuard"/> (#2579-#2582).</summary>
public sealed class LibJpegGuardTests
{
    private const int Size = 64;

    [Fact]
    public void ProgressiveWithRestartInterval_IsDeclinedOnBothPaths()
    {
        var jpeg = Encode();
        // A DRI segment (interval 4) right after SOI.
        byte[] restart = [.. jpeg[..2], 0xFF, 0xDD, 0x00, 0x04, 0x00, 0x04, .. jpeg[2..]];

        DctImageDecoder.Decode(Request(restart), out var failure).Should().BeNull();
        failure.Should().Be(DctImageDecoder.DctDecodeFailure.UnsupportedByLibrary);
        Reduce(restart).Should().BeNull();
        Reduce(jpeg).Should().NotBeNull("precondition: only the restart interval is unsupported");
    }

    [Theory]
    [InlineData(0x13)]
    [InlineData(0x14)]
    [InlineData(0x31)]
    public void SamplingRatioTheLibraryGetsWrong_IsDeclined(byte lumaSampling)
    {
        var jpeg = Encode();
        var frame = jpeg.AsSpan().IndexOf([(byte)0xFF, (byte)0xC2]);
        jpeg[frame + 11] = lumaSampling; // FF C2, Lf, P, Y, X, Nf, C1, then H1V1

        DctImageDecoder.Decode(Request(jpeg), out var failure).Should().BeNull();
        failure.Should().Be(DctImageDecoder.DctDecodeFailure.UnsupportedByLibrary);
        Reduce(jpeg).Should().BeNull();
    }

    [Fact]
    public void MoreScansThanTheLimit_AreRefusedByEveryDecoder()
    {
        var jpeg = Encode();
        var lastScan = jpeg.AsSpan().LastIndexOf([(byte)0xFF, (byte)0xDA]);
        var scan = jpeg[lastScan..^2];
        byte[] many = [.. jpeg[..^2], .. Enumerable.Repeat(scan, LibJpegGuard.MaxScans).SelectMany(s => s), 0xFF, 0xD9];

        var viaLibJpeg = () => DctImageDecoder.Decode(Request(many), out _);
        var viaSkia = () => EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(many));

        viaLibJpeg.Should().Throw<PdfParseException>().Where(ex => ex.IsResourceGuard);
        viaSkia.Should().Throw<PdfParseException>().Where(ex => ex.IsResourceGuard);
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

    /// <summary>A progressive 4:2:0 YCbCr gradient.</summary>
    private static byte[] Encode()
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
        compressor.jpeg_start_compress(true);
        var row = new[] { new byte[Size * 3] };
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < row[0].Length; x++)
                row[0][x] = (byte)((x * 5) ^ (y * 7));
            compressor.jpeg_write_scanlines(row, 1);
        }

        compressor.jpeg_finish_compress();
        return output.ToArray();
    }
}
