using System;
using System.Linq;
using AwesomeAssertions;
using Excise.Objects.Filters.Ccitt;
using Excise.Objects.Filters.Jbig2;
using Xunit;

namespace Excise.Objects.Tests.Filters;

/// <summary>Our Group 4 data read back by our decoder, which is tested against files by other programs.</summary>
public class CcittFaxEncoderTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(7, 5)]
    [InlineData(8, 5)]
    [InlineData(333, 60)]
    [InlineData(5300, 12)]
    public void Any_picture_comes_back_the_same(int width, int height)
    {
        var random = new Random(width);
        foreach (var changes in new[] { 0.0, 0.003, 0.05, 0.5 })
        {
            foreach (var startBlack in new[] { false, true })
            {
                var bits = Picture(width, height, () => random.NextDouble() < changes, startBlack);
                Jbig2MmrDecoder.Decode(CcittFaxEncoder.EncodeGroup4(bits, width, height), width, height).Should().Equal(bits);
            }
        }
    }

    [Fact]
    public void Rows_that_repeat_take_one_bit_each()
    {
        var bits = Enumerable.Repeat(new byte[] { 0x0F, 0xFF }, 800).SelectMany(row => row).ToArray();

        // 800 rows with one change each: two codes of one bit, and three bytes for the end.
        CcittFaxEncoder.EncodeGroup4(bits, 16, 800).Length.Should().BeInRange(200, 206);
    }

    /// <summary>Rows that mostly follow the one above, as in real pages, with runs that change color at random.</summary>
    private static byte[] Picture(int width, int height, Func<bool> change, bool startBlack)
    {
        var stride = (width + 7) / 8;
        var bits = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            var flip = startBlack && y == 0;
            for (var x = 0; x < width; x++)
            {
                flip ^= change();
                var above = y > 0 && (bits[((y - 1) * stride) + (x / 8)] & (0x80 >> (x % 8))) != 0;
                if (above ^ flip)
                    bits[(y * stride) + (x / 8)] |= (byte)(0x80 >> (x % 8));
            }
        }
        return bits;
    }
}
