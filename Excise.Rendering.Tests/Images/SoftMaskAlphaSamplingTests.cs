using Excise.Objects.Primitives;
using Excise.Rendering.Images;
using Xunit;

namespace Excise.Rendering.Tests.Images;

[Trait("Kind", "Unit")]
public class SoftMaskAlphaSamplingTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ByteAndIntSamplingMatchIndependentGridGolden(bool reverseDecode, bool truncated)
    {
        byte[] bytes = truncated ? [0, 64, 128] : [0, 64, 128, 255];
        var integers = bytes.Select(value => (int)value).ToArray();
        var stream = new PdfStream();
        if (reverseDecode)
            stream["Decode"] = new PdfArray(new PdfInteger(1), new PdfInteger(0));
        byte[] expected = (reverseDecode, truncated) switch
        {
            (false, false) => [0, 64, 64, 128, 255, 255],
            (false, true) => [0, 64, 64, 128, 0, 0],
            (true, false) => [255, 191, 191, 127, 0, 0],
            _ => [255, 191, 191, 127, 255, 255]
        };
        Assert.Equal(expected, SoftMaskSamples.CreateSoftMaskAlpha<byte>(bytes, 2, 2, 3, 2, null, stream));
        Assert.Equal(expected, SoftMaskSamples.CreateSoftMaskAlpha<int>(integers, 2, 2, 3, 2, null, stream));
    }

    [Fact]
    public void DownsamplingUsesPixelCentersAndDecodeRange()
    {
        var stream = new PdfStream();
        stream["Decode"] = new PdfArray(new PdfReal(0.25), new PdfReal(0.75));
        Assert.Equal(new byte[] { 191 }, SoftMaskSamples.CreateSoftMaskAlpha<byte>([0, 64, 128, 255], 2, 2, 1, 1, null, stream));
        Assert.Equal(new byte[] { 64, 96, 128, 191 },
            SoftMaskSamples.CreateSoftMaskAlpha<int>([0, 64, 128, 255], 2, 2, 2, 2, null, stream));
    }

    [Fact]
    public void OutOfRangeIntSamplesKeepLegacyClampingAndEmptyInputUsesZero()
    {
        var stream = new PdfStream();
        Assert.Equal(new byte[] { 0, 255 }, SoftMaskSamples.CreateSoftMaskAlpha<int>([-5, 300], 2, 1, 2, 1, null, stream));
        Assert.Equal(new byte[] { 0, 0 }, SoftMaskSamples.CreateSoftMaskAlpha<byte>([], 2, 1, 2, 1, null, stream));
    }

    [Fact]
    public void SamplingAllocatesOnlyTheSmallTargetBuffer()
    {
        var stream = new PdfStream();
        var source = new int[2048 * 2048];
        SoftMaskSamples.CreateSoftMaskAlpha<int>(source, 2048, 2048, 64, 64, null, stream);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var alpha = SoftMaskSamples.CreateSoftMaskAlpha<int>(source, 2048, 2048, 64, 64, null, stream);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(4096, alpha.Length);
        Assert.True(allocated < 8192, $"Target-only allocation expected, got {allocated} bytes");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReducedOneBitMaskAveragesTheSamplesItCovers(bool reverseDecode)
    {
        // #2594: an 8x8 mask with one painted row (y = 2) and one painted column (x = 5),
        // reduced to 2x2. Picking one sample per target pixel loses the row or the column.
        byte[] data = [0x04, 0x04, 0xFF, 0x04, 0x04, 0x04, 0x04, 0x04];
        byte[] decodeTable = reverseDecode ? [255, 0] : [0, 255];

        var alpha = SoftMaskSamples.AverageOneBitSoftMask(data, 8, 8, 2, 2, decodeTable, CancellationToken.None);

        // Painted samples of 16: 4, 7, 0, 4.
        int[] painted = [4, 7, 0, 4];
        Assert.Equal(painted.Length, alpha.Length);
        for (var i = 0; i < painted.Length; i++)
        {
            var expected = 255.0 * (reverseDecode ? 16 - painted[i] : painted[i]) / 16;
            Assert.InRange(alpha[i], expected - 0.5, expected + 0.5);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReducedEightBitMaskAveragesTheSamplesItCovers(bool reverseDecode)
    {
        // #2594: 5 columns to 2, so the middle column is shared equally by both targets.
        byte[] data =
        [
            0, 0, 200, 0, 100,
            0, 50, 200, 0, 100,
        ];
        var decodeTable = Enumerable.Range(0, 256).Select(i => (byte)(reverseDecode ? 255 - i : i)).ToArray();

        var alpha = SoftMaskSamples.AverageEightBitSoftMask(data, 5, 2, 2, 1, decodeTable, CancellationToken.None);

        // Left: (0 + 0 + 100 + 0 + 50 + 100) / 5 = 50. Right: (100 + 0 + 100) * 2 / 5 = 80.
        Assert.Equal(reverseDecode ? new byte[] { 205, 175 } : new byte[] { 50, 80 }, alpha);
    }
}
