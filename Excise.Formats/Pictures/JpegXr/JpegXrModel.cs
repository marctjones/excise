// Translated from Microsoft's jxrlib and changed for Excise. See LICENSE-jxrlib.md.

namespace Excise.Formats.Pictures.JpegXr;

/// <summary>
/// How many low bits of a band's coefficients are stored plainly. It follows the number of coefficients
/// that were not zero, for the first channel and for the others.
/// </summary>
internal sealed class JpegXrBitModel
{
    private const int Target = 70;

    private static readonly int[] DcWeights = [0, 240, 120, 80, 60, 48, 40, 34, 30, 27, 24, 22, 20, 18, 17, 16];
    private static readonly int[] LowpassWeights = [0, 12, 6, 4, 3, 2, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1];
    private static readonly int[] HighpassWeights = [0, 16, 8, 5, 4, 3, 3, 2, 2, 2, 2, 1, 1, 1, 1, 1];

    private readonly int[] _state = new int[2];
    private readonly int[] _weights;
    private readonly int _shift;

    private JpegXrBitModel(int bits, int first, int others, int shift, JpegXrPlane plane)
    {
        Bits = [bits, bits];
        _weights = plane.Channels == 1 ? [first] : [first, others];
        _shift = shift;
    }

    /// <summary>The bits stored plainly: for the first channel, then for the others.</summary>
    public int[] Bits { get; }

    public static JpegXrBitModel Dc(JpegXrPlane plane) =>
        new(8, 240, plane.Subsampled ? 120 : DcWeights[plane.Channels - 1], 0, plane);

    public static JpegXrBitModel Lowpass(JpegXrPlane plane) =>
        new(4, 12, plane.Color switch
        {
            JpegXrColor.Yuv420 => 37,
            JpegXrColor.Yuv422 => 18,
            _ => LowpassWeights[plane.Channels - 1],
        }, 0, plane);

    public static JpegXrBitModel Highpass(JpegXrPlane plane) =>
        new(0, 1, plane.Color switch
        {
            JpegXrColor.Yuv420 => 2,
            JpegXrColor.Yuv422 => 1,
            _ => HighpassWeights[plane.Channels - 1],
        }, plane.Subsampled ? 0 : 4, plane);

    /// <summary>Takes in the coefficients of one macroblock that were not zero.</summary>
    public void Update(int first, int others)
    {
        Follow(0, first * _weights[0]);
        if (_weights.Length > 1)
            Follow(1, (others * _weights[1]) >> _shift);
    }

    private void Follow(int index, int mean)
    {
        var delta = (mean - Target) >> 2;
        if (delta <= -8)
        {
            _state[index] += Math.Max(delta + 4, -16);
            if (_state[index] >= -8)
                return;
            _state[index] = Bits[index] == 0 ? -8 : 0;
            Bits[index] = Math.Max(Bits[index] - 1, 0);
        }
        else if (delta >= 8)
        {
            _state[index] += Math.Min(delta - 4, 15);
            if (_state[index] <= 8)
                return;
            _state[index] = Bits[index] >= 15 ? 8 : 0;
            Bits[index] = Math.Min(Bits[index] + 1, 15);
        }
    }
}

/// <summary>The order in which coefficients are stored. A position moves forward as it is used more.</summary>
internal sealed class JpegXrScan
{
    private readonly int[] _positions;
    private readonly int[] _uses = new int[16];

    public JpegXrScan(ReadOnlySpan<int> positions) => _positions = positions.ToArray();

    /// <summary>Forgets how often the positions were used, but not their order.</summary>
    public void ResetUses()
    {
        _uses[0] = short.MaxValue;
        for (var i = 1; i < 16; i++)
            _uses[i] = 34 - 2 * i;
    }

    /// <summary>The coefficient at a place in the order, which then counts as used.</summary>
    public int Use(int place)
    {
        var position = _positions[place];
        _uses[place]++;
        if (place > 0 && _uses[place] > _uses[place - 1])
        {
            (_uses[place], _uses[place - 1]) = (_uses[place - 1], _uses[place]);
            (_positions[place], _positions[place - 1]) = (_positions[place - 1], _positions[place]);
        }
        return position;
    }
}

/// <summary>Predicts which blocks of a macroblock hold highpass coefficients.</summary>
internal sealed class JpegXrBlockPattern
{
    private const int Average = 3;

    private readonly int[] _set = [-4, -4];
    private readonly int[] _clear = [4, 4];
    private readonly Prediction[] _prediction = new Prediction[2];

    private enum Prediction
    {
        Neighbour,
        None,
        Inverted,
    }

    /// <param name="difference">The stored pattern, a bit for each block.</param>
    /// <param name="blocks">Blocks of this channel in a macroblock: 16, 8 or 4.</param>
    /// <param name="chroma">1 for all but the first channel.</param>
    /// <param name="neighbour">Whether the nearest block of the macroblock beside it, or above, holds any.</param>
    public int Predict(int difference, int blocks, int chroma, bool neighbour)
    {
        var pattern = _prediction[chroma] switch
        {
            Prediction.Neighbour => FromNeighbour(difference, blocks, neighbour),
            Prediction.Inverted => difference ^ ((1 << blocks) - 1),
            _ => difference,
        };

        var count = System.Numerics.BitOperations.PopCount((uint)pattern) * (16 / blocks);
        _set[chroma] = Math.Clamp(_set[chroma] + count - Average, -16, 15);
        _clear[chroma] = Math.Clamp(_clear[chroma] + 16 - count - Average, -16, 15);
        if (_set[chroma] < 0)
            _prediction[chroma] = _set[chroma] < _clear[chroma] ? Prediction.None : Prediction.Inverted;
        else
            _prediction[chroma] = _clear[chroma] < 0 ? Prediction.Inverted : Prediction.Neighbour;
        return pattern;
    }

    private static int FromNeighbour(int pattern, int blocks, bool neighbour)
    {
        pattern ^= neighbour ? 1 : 0;
        pattern ^= 0x02 & (pattern << 1);
        if (blocks == 16)
        {
            pattern ^= 0x10 & (pattern << 3);
            pattern ^= 0x20 & (pattern << 1);
            pattern ^= (pattern & 0x33) << 2;
            pattern ^= (pattern & 0xcc) << 6;
            pattern ^= (pattern & 0x3300) << 2;
            return pattern;
        }
        pattern ^= (pattern & 0x3) << 2;
        if (blocks == 8)
        {
            pattern ^= (pattern & 0xc) << 2;
            pattern ^= (pattern & 0x30) << 2;
        }
        return pattern;
    }
}
