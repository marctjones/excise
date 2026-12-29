using Excise.Formats.DjVu.Coding;

namespace Excise.Formats.DjVu.Mask;

/// <summary>
/// One integer context of JB2 (11.2.2 and 11.2.5): a tree of binary decisions that gives the sign, then the
/// range (0, 1-2, 3-6, 7-14, ...), then the bits within the range. Every node of the tree has its own state.
/// </summary>
internal sealed class NumberContext
{
    private const int Ranges = 18;

    private byte _sign;
    private readonly byte[] _ranges = new byte[2 * Ranges];
    private readonly byte[]?[] _values = new byte[]?[2 * Ranges];

    /// <summary>Decodes a number from low to high. A decision those two settle is not in the data.</summary>
    public int Decode(ZpDecoder zp, int low, int high)
    {
        if (low >= high)
            return low;

        var negative = low < 0 && (high < 0 || zp.Decode(ref _sign) == 0);
        // v is n, or -n - 1 when n is negative.
        var least = negative ? Math.Max(0, -high - 1) : Math.Max(0, low);
        var most = negative ? -low - 1 : high;
        var tree = negative ? 0 : Ranges;

        var range = 0;
        var start = 0;
        while (range < Ranges - 1)
        {
            var end = start + (1 << range) - 1;
            if (most <= end || (least <= end && zp.Decode(ref _ranges[tree + range]) == 0))
                break;
            start = end + 1;
            range++;
        }

        var value = start;
        if (range > 0)
        {
            var nodes = _values[tree + range] ??= new byte[1 << range];
            var node = 1;
            for (var half = 1 << (range - 1); half > 0; half >>= 1)
            {
                var middle = value + half;
                var bit = least >= middle ? 1 : most < middle ? 0 : zp.Decode(ref nodes[node]);
                node = (node << 1) | bit;
                if (bit != 0)
                    value = middle;
            }
        }
        return negative ? -value - 1 : value;
    }

    public void Reset()
    {
        _sign = 0;
        Array.Clear(_ranges);
        Array.Clear(_values);
    }
}
