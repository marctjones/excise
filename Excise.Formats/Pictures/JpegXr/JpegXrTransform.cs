// Translated from Microsoft's jxrlib and changed for Excise. See LICENSE-jxrlib.md.

namespace Excise.Formats.Pictures.JpegXr;

/// <summary>
/// Undoes the two transforms: one over the coarse coefficients of a macroblock, one over each block of
/// 4 x 4 samples. They are exact whole number steps, so that a picture stored without loss comes back.
/// </summary>
internal static class JpegXrTransform
{
    private static readonly int[] Order444 = [0, 8, 4, 13, 2, 15, 3, 14, 1, 12, 5, 9, 7, 11, 6, 10];
    private static readonly int[] Order422 = [0, 4, 1, 5, 2, 6, 3, 7];
    private static readonly int[] Order420 = [0, 2, 1, 3];

    /// <summary>The block that each coarse coefficient of a macroblock belongs to.</summary>
    public static int[] CoarseOrder(JpegXrChannel channel) =>
        (channel.BlocksAcross * channel.BlocksDown) switch { 16 => Order444, 8 => Order422, _ => Order420 };

    /// <summary>Turns the coarse coefficients of a macroblock into the first coefficient of each block.</summary>
    /// <param name="p">The macroblock, 16 numbers for each block.</param>
    /// <param name="channel">The channel it belongs to.</param>
    /// <param name="scaled">Whether the samples carry extra bits.</param>
    /// <param name="chroma">Whether it is not the first channel.</param>
    public static void InvertCoarse(int[] p, JpegXrChannel channel, bool scaled, bool chroma)
    {
        if (channel.BlocksAcross == 2)
        {
            if (channel.BlocksDown == 4)
            {
                p[0] -= (p[32] + 1) >> 1;
                p[32] += p[0];
                Butterfly(ref p[0], ref p[64], ref p[16], ref p[80]);
                Butterfly(ref p[32], ref p[96], ref p[48], ref p[112]);
            }
            else
            {
                Butterfly(ref p[0], ref p[32], ref p[16], ref p[48]);
            }
        }
        else
        {
            InvertOdd(ref p[32], ref p[48], ref p[96], ref p[112]);
            InvertOdd(ref p[128], ref p[192], ref p[144], ref p[208]);
            InvertOddOdd(ref p[160], ref p[224], ref p[176], ref p[240]);
            ButterflyUp(ref p[0], ref p[64], ref p[16], ref p[80]);
            Butterfly(ref p[0], ref p[192], ref p[48], ref p[240]);
            Butterfly(ref p[64], ref p[128], ref p[112], ref p[176]);
            Butterfly(ref p[16], ref p[208], ref p[32], ref p[224]);
            Butterfly(ref p[80], ref p[144], ref p[96], ref p[160]);
        }
        if (scaled && chroma)
            for (var i = 0; i < p.Length; i += 16)
                p[i] *= 2;
    }

    /// <summary>Turns the coefficients of every block of a channel into samples.</summary>
    public static void InvertBlocks(JpegXrChannel channel, CancellationToken cancellation)
    {
        var width = channel.Width;
        Span<int> p = stackalloc int[16];
        var cell = JpegXrChannel.Cell;
        for (var top = 0; top < channel.Height; top += 4)
        {
            cancellation.ThrowIfCancellationRequested();
            var rows = channel.Samples.AsSpan(top * width, 4 * width);
            for (var left = 0; left < width; left += 4)
            {
                for (var i = 0; i < 16; i++)
                    p[i] = rows[(cell[i] >> 2) * width + left + (cell[i] & 3)];
                InvertBlock(p);
                for (var i = 0; i < 16; i++)
                    rows[(cell[i] >> 2) * width + left + (cell[i] & 3)] = p[i];
            }
        }
    }

    private static void InvertBlock(Span<int> p)
    {
        ButterflyUp(ref p[0], ref p[1], ref p[2], ref p[3]);
        InvertOdd(ref p[5], ref p[4], ref p[7], ref p[6]);
        InvertOdd(ref p[10], ref p[8], ref p[11], ref p[9]);
        InvertOddOdd(ref p[15], ref p[14], ref p[13], ref p[12]);
        for (var i = 0; i < 4; i++)
            Butterfly(ref p[i], ref p[i + 4], ref p[i + 8], ref p[i + 12]);
    }

    /// <summary>The 2 x 2 transform, which is its own inverse.</summary>
    public static void Butterfly(ref int a, ref int b, ref int c, ref int d)
    {
        a += d;
        b -= c;
        var half = (a - b) >> 1;
        (c, d) = (half - d, half - c);
        a -= d;
        b += c;
    }

    private static void ButterflyUp(ref int a, ref int b, ref int c, ref int d)
    {
        a += d;
        b -= c;
        var half = (a - b + 1) >> 1;
        (c, d) = (half - d, half - c);
        a -= d;
        b += c;
    }

    private static void InvertOdd(ref int a, ref int b, ref int c, ref int d)
    {
        b += d;
        a -= c;
        d -= b >> 1;
        c += (a + 1) >> 1;

        a -= (b * 3 + 4) >> 3;
        b += (a * 3 + 4) >> 3;
        c -= (d * 3 + 4) >> 3;
        d += (c * 3 + 4) >> 3;

        c -= (b + 1) >> 1;
        d = ((a + 1) >> 1) - d;
        b += c;
        a -= d;
    }

    private static void InvertOddOdd(ref int a, ref int b, ref int c, ref int d)
    {
        d += a;
        c -= b;
        var half1 = d >> 1;
        var half2 = c >> 1;
        a -= half1;
        b += half2;

        a -= (b * 3 + 3) >> 3;
        b += (a * 3 + 3) >> 2;
        a -= (b * 3 + 4) >> 3;

        b -= half2;
        a += half1;
        c += b;
        d -= a;
        (b, c) = (-b, -c);
    }
}
