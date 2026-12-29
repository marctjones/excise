using System.Numerics;
using Excise.Formats.DjVu.Coding;

namespace Excise.Formats.DjVu.Color;

/// <summary>
/// The wavelet coefficients of one color component (10.4 and 10.5 of the DjVu 3 reference). Every pass over
/// a band of coefficients halves the step they are known to.
/// </summary>
internal sealed class WaveletPlane
{
    public const int BlockSize = 32;
    private const int BucketSize = 16;
    private const int BucketsPerBlock = 64;

    /// <summary>A coefficient takes part once its step is below this; until then its value cannot be coded.</summary>
    private const int LargestStep = 0x8000;

    // Table 2: the buckets of each band.
    private static readonly int[] FirstBucket = [0, 1, 2, 3, 4, 8, 12, 16, 32, 48];
    private static readonly int[] BucketCount = [1, 1, 1, 1, 4, 4, 4, 16, 16, 16];

    // Table 3 for band 0, the only band whose coefficients have different steps.
    private static readonly int[] StepOfFirstBucket = [0, 1, 2, 3, 4, 4, 4, 4, 5, 5, 5, 5, 6, 6, 6, 6];

    // Table 4. Bands 1 to 9 use entries 7 to 15.
    private readonly int[] _steps =
    [
        0x4000, 0x8000, 0x8000, 0x10000, 0x10000, 0x10000, 0x20000, 0x20000,
        0x20000, 0x40000, 0x40000, 0x40000, 0x80000, 0x40000, 0x40000, 0x80000,
    ];

    private readonly int _width;
    private readonly int _height;
    private readonly int _blockColumns;

    // Most buckets of the fine bands stay zero, so only those that hold something are stored.
    private readonly short[]?[] _buckets;

    // Contexts: decode buckets, decode coefficients (band, band active, coarser neighbours), activate, increase.
    private byte _anyBucket;
    private readonly byte[] _bucketContexts = new byte[10 * 8];
    private readonly byte[] _activate = new byte[16];
    private byte _increase;

    private int _band;

    public WaveletPlane(int width, int height)
    {
        _width = width;
        _height = height;
        _blockColumns = (width + BlockSize - 1) / BlockSize;
        var rows = (height + BlockSize - 1) / BlockSize;
        _buckets = new short[]?[_blockColumns * rows * BucketsPerBlock];
    }

    /// <summary>Decodes this component's part of one slice, which updates one band in every block.</summary>
    public void DecodeSlice(ZpDecoder zp)
    {
        if (IsCoded())
        {
            for (var block = 0; block < _buckets.Length; block += BucketsPerBlock)
                DecodeBlock(zp, _buckets.AsSpan(block, BucketsPerBlock));
        }

        if (_band == 0)
        {
            for (var i = 0; i < 7; i++)
                _steps[i] >>= 1;
        }
        else
        {
            _steps[_band + 6] >>= 1;
        }
        _band = (_band + 1) % 10;
    }

    private bool IsCoded() => _band == 0
        ? _steps.AsSpan(0, 7).IndexOfAnyInRange(1, LargestStep - 1) >= 0
        : _steps[_band + 6] is > 0 and < LargestStep;

    private void DecodeBlock(ZpDecoder zp, Span<short[]?> block)
    {
        var first = FirstBucket[_band];
        var count = BucketCount[_band];
        // One bit per coefficient, for those already active (not zero) and those that may become so.
        Span<ushort> active = stackalloc ushort[count];
        Span<ushort> potential = stackalloc ushort[count];
        var coded = CodedCoefficients();
        var bandActive = false;
        for (var i = 0; i < count; i++)
        {
            var nonZero = block[first + i] is { } values ? NonZero(values) : 0;
            active[i] = (ushort)(nonZero & coded);
            potential[i] = (ushort)(~nonZero & coded);
            bandActive |= active[i] != 0;
        }

        if (count < 16 || bandActive || zp.Decode(ref _anyBucket) != 0)
            DecodeNewlyActive(zp, block, active, potential, bandActive);

        for (var i = 0; i < count; i++)
        {
            if (active[i] != 0)
                DecodePreviouslyActive(zp, block[first + i]!, active[i]);
        }
    }

    /// <summary>The coefficients of a bucket of this band whose step is in range, one bit each.</summary>
    private int CodedCoefficients()
    {
        if (_band != 0)
            return 0xFFFF;
        var coded = 0;
        for (var i = 0; i < BucketSize; i++)
        {
            if (_steps[StepOfFirstBucket[i]] is > 0 and < LargestStep)
                coded |= 1 << i;
        }
        return coded;
    }

    private static int NonZero(short[] values)
    {
        var bits = 0;
        for (var i = 0; i < values.Length; i++)
        {
            if (values[i] != 0)
                bits |= 1 << i;
        }
        return bits;
    }

    private int StepOf(int coefficient) => _steps[_band == 0 ? StepOfFirstBucket[coefficient] : _band + 6];

    private void DecodeNewlyActive(ZpDecoder zp, Span<short[]?> block, ReadOnlySpan<ushort> active,
        ReadOnlySpan<ushort> potential, bool bandActive)
    {
        var first = FirstBucket[_band];
        // The decisions for all buckets come before the coefficients of the first one.
        var chosen = 0;
        for (var i = 0; i < potential.Length; i++)
        {
            if (potential[i] == 0)
                continue;
            var context = (_band * 8) + (bandActive ? 4 : 0) + (_band == 0 ? 0 : CoarserContext(block, first + i));
            if (zp.Decode(ref _bucketContexts[context]) != 0)
                chosen |= 1 << i;
        }

        for (var i = 0; i < potential.Length; i++)
        {
            if ((chosen & (1 << i)) == 0)
                continue;
            var activeContext = active[i] != 0 ? 8 : 0;
            var left = BitOperations.PopCount(potential[i]);
            for (int bits = potential[i]; bits != 0; bits &= bits - 1)
            {
                var coefficient = BitOperations.TrailingZeroCount(bits);
                if (zp.Decode(ref _activate[activeContext + Math.Min(7, left)]) != 0)
                {
                    var step = StepOf(coefficient);
                    var value = step + (step >> 1);
                    var bucket = block[first + i] ??= new short[BucketSize];
                    bucket[coefficient] = (short)(zp.DecodeRaw() != 0 ? -value : value);
                    left = 0;
                }
                else if (left > 0)
                {
                    left--;
                }
            }
        }
    }

    /// <summary>How many of the four coefficients that cover the same area at the next coarser scale are not zero, up to 3.</summary>
    private static int CoarserContext(Span<short[]?> block, int bucket)
    {
        if (block[bucket >> 2] is not { } coarser)
            return 0;
        var count = 0;
        foreach (var value in coarser.AsSpan((bucket & 3) * 4, 4))
        {
            if (value != 0)
                count++;
        }
        return Math.Min(count, 3);
    }

    private void DecodePreviouslyActive(ZpDecoder zp, short[] values, int active)
    {
        for (; active != 0; active &= active - 1)
        {
            var coefficient = BitOperations.TrailingZeroCount(active);
            var step = StepOf(coefficient);
            var value = (int)values[coefficient];
            var size = Math.Abs(value);
            var up = size <= 3 * step ? zp.Decode(ref _increase) : zp.DecodeRaw();
            // With a step of 1 the value stays as it is or goes down by one.
            size += (step >> 1) - (up != 0 ? 0 : step);
            values[coefficient] = (short)(value < 0 ? -size : size);
        }
    }

    /// <summary>
    /// The component's values, rounded to -128 to 127, rows from the bottom (10.6).
    /// </summary>
    public sbyte[] Reconstruct()
    {
        var pixels = new short[_width * _height];
        for (var block = 0; block * BucketsPerBlock < _buckets.Length; block++)
            Spread(block, pixels);
        InverseWavelet.Apply(pixels, _width, _height);

        var rounded = new sbyte[pixels.Length];
        for (var i = 0; i < rounded.Length; i++)
            rounded[i] = (sbyte)Math.Clamp((pixels[i] + 32) >> 6, -128, 127);
        return rounded;
    }

    /// <summary>
    /// Puts the coefficients of a block where the transform expects them (10.6.3). The bits of the index, from
    /// the lowest up, are in turn a column bit and a row bit, from the highest down.
    /// </summary>
    private void Spread(int block, short[] pixels)
    {
        var left = block % _blockColumns * BlockSize;
        var bottom = block / _blockColumns * BlockSize;
        for (var bucket = 0; bucket < BucketsPerBlock; bucket++)
        {
            if (_buckets[(block * BucketsPerBlock) + bucket] is not { } values)
                continue;
            for (var i = 0; i < BucketSize; i++)
            {
                var index = (bucket * BucketSize) + i;
                var x = left + Columns[index];
                var y = bottom + Columns[index >> 1];
                if (x < _width && y < _height)
                    pixels[(y * _width) + x] = values[i];
            }
        }
    }

    /// <summary>The column (0 to 31) of each coefficient. The row is the column of the index shifted down one bit.</summary>
    private static readonly byte[] Columns = MakeColumns();

    private static byte[] MakeColumns()
    {
        var columns = new byte[1024];
        for (var i = 0; i < columns.Length; i++)
        {
            for (var bit = 0; bit < 5; bit++)
                columns[i] |= (byte)(((i >> (2 * bit)) & 1) << (4 - bit));
        }
        return columns;
    }
}
