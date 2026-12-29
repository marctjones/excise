// Translated from Microsoft's jxrlib and changed for Excise. See LICENSE-jxrlib.md.

namespace Excise.Formats.Pictures.JpegXr;

/// <summary>Where the bands of a tile are read. They are one and the same if the file keeps them together.</summary>
internal sealed record JpegXrTileReaders(
    JpegXrBitReader Dc, JpegXrBitReader? Lowpass, JpegXrBitReader? Highpass, JpegXrBitReader? Flexbits)
{
    public bool AreTogether => ReferenceEquals(Dc, Lowpass);
}

/// <summary>A part of a picture, in macroblocks of 16 x 16 pixels.</summary>
internal readonly record struct JpegXrArea(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

/// <summary>
/// Decodes one tile up to the coefficients of each 4 x 4 block: reads them, adds what is predicted from
/// the macroblocks to the left and above, and undoes the coarser of the two transforms.
/// </summary>
internal sealed class JpegXrTile
{
    private const int DirectionWeight = 4;

    private readonly JpegXrPlane _plane;
    private readonly JpegXrChannel[] _output;
    private readonly JpegXrArea _area;
    private readonly JpegXrTileReaders _readers;
    private readonly JpegXrCoefficients _coefficients;
    private readonly JpegXrBlockPattern _blockPattern = new();

    /// <summary>What later macroblocks need of the row above and of this row, by channel and column.</summary>
    private Neighbour[][] _above;
    private Neighbour[][] _row;

    private readonly int[][] _samples;
    private readonly int[][] _coarse;
    private readonly int[] _patterns = new int[16];
    private readonly int[] _steps;

    private JpegXrQuantizer? _dc;
    private JpegXrQuantizer? _lowpass;
    private JpegXrQuantizer? _highpass;
    private int _lowpassIndex;
    private int _highpassIndex;

    public JpegXrTile(JpegXrPlane plane, JpegXrChannel[] output, JpegXrArea area, JpegXrTileReaders readers, int trimmedBits)
    {
        _plane = plane;
        _output = output;
        _area = area;
        _readers = readers;
        _coefficients = new(plane, readers, trimmedBits);
        _above = NewRow();
        _row = NewRow();
        _samples = [.. output.Select(channel => new int[channel.BlocksAcross * channel.BlocksDown * 16])];
        _coarse = [.. output.Select(_ => new int[16])];
        _steps = new int[plane.Channels];
        (_dc, _lowpass, _highpass) = (plane.Dc, plane.Lowpass, plane.Highpass);
    }

    private enum Direction
    {
        FromLeft = 0,
        FromAbove = 1,
        FromBoth = 2,
        None = 3,
    }

    private struct Neighbour
    {
        public int Dc;
        public int LowpassIndex;
        public int Pattern;

        /// <summary>The first row of coarse coefficients, and the first column.</summary>
        public (int A, int B, int C) Row, Column;

        /// <summary>For 4:2:2, the difference between the upper and the lower half.</summary>
        public int Halves;
    }

    private Neighbour[][] NewRow() => [.. _output.Select(_ => new Neighbour[_area.Width])];

    // ── What the tile states ────────────────────────────────────────────────

    public void ReadDcHeader() => _dc ??= new([JpegXrQuantizer.ReadSteps(_readers.Dc, _plane, highpass: false)]);

    public void ReadLowpassHeader()
    {
        if (_lowpass == null)
            _lowpass = _readers.Lowpass!.ReadFlag() ? _dc : ReadQuantizer(_readers.Lowpass, highpass: false);
    }

    public void ReadHighpassHeader()
    {
        if (_highpass == null)
            _highpass = _readers.Highpass!.ReadFlag() ? _lowpass! with { IndexBits = 0 } : ReadQuantizer(_readers.Highpass, highpass: true);
    }

    private JpegXrQuantizer ReadQuantizer(JpegXrBitReader reader, bool highpass)
    {
        var steps = new int[reader.Read(4) + 1][];
        for (var i = 0; i < steps.Length; i++)
            steps[i] = JpegXrQuantizer.ReadSteps(reader, _plane, highpass);
        return new(steps);
    }

    private static int ReadIndex(JpegXrBitReader reader, JpegXrQuantizer quantizer)
    {
        if (quantizer.IndexBits == 0 || !reader.ReadFlag())
            return 0;
        var index = reader.Read(quantizer.IndexBits) + 1;
        return index < quantizer.Steps.Length
            ? index
            : throw new InvalidDataException("A macroblock of the JPEG XR picture names a quantizer that is not there.");
    }

    // ── Macroblocks ─────────────────────────────────────────────────────────

    /// <summary>Decodes the macroblock at a place counted from the tile's corner. They come row by row.</summary>
    public void ReadMacroblock(int x, int y)
    {
        if (x == 0)
            (_above, _row) = (_row, _above);
        foreach (var samples in _samples)
            Array.Clear(samples);
        foreach (var coarse in _coarse)
            Array.Clear(coarse);
        var adapt = (x & 15) == 0 || x == _area.Width - 1;
        if ((x & 15) == 0)
            _coefficients.ResetScans();

        ReadIndexesTogether();
        _coefficients.ReadDc(_coarse, adapt);
        if (_plane.Bands < JpegXrBands.DcOnly)
        {
            if (!_readers.AreTogether)
                _lowpassIndex = ReadIndex(_readers.Lowpass!, _lowpass!);
            _coefficients.ReadLowpass(_coarse, adapt);
        }

        var direction = AddPrediction(x, y);
        for (var channel = 0; channel < _coarse.Length; channel++)
            RememberCoarse(channel, ref _row[channel][x]);
        Dequantize();
        if (_plane.Bands < JpegXrBands.NoHighpass)
            ReadHighpass(x, y, direction, adapt);

        for (var channel = 0; channel < _output.Length; channel++)
        {
            JpegXrTransform.InvertCoarse(_samples[channel], _output[channel], _plane.Scaled, channel > 0);
            _output[channel].Store(_area.Left + x, _area.Top + y, _samples[channel], _highpass?.Steps[_highpassIndex][HighpassChannel(channel)]);
        }
    }

    /// <summary>The first version of the format looks up the thinned out channels one too low.</summary>
    private int HighpassChannel(int channel) => _plane.Subsampled && channel > 0 ? channel - 1 : channel;

    private void ReadIndexesTogether()
    {
        _lowpassIndex = _highpassIndex = 0;
        if (!_readers.AreTogether)
            return;
        if (_plane.Bands < JpegXrBands.DcOnly)
            _lowpassIndex = ReadIndex(_readers.Dc, _lowpass!);
        if (_plane.Bands < JpegXrBands.NoHighpass)
            _highpassIndex = ReadIndex(_readers.Dc, _highpass!);
    }

    private void Dequantize()
    {
        for (var channel = 0; channel < _coarse.Length; channel++)
        {
            var coarse = _coarse[channel];
            var samples = _samples[channel];
            samples[0] = coarse[0] * _dc!.Steps[0][channel];
            if (_plane.Bands == JpegXrBands.DcOnly)
                continue;
            var step = _lowpass!.Steps[_lowpassIndex][channel];
            var order = JpegXrTransform.CoarseOrder(_output[channel]);
            for (var i = 1; i < order.Length; i++)
                samples[order[i] * 16] = coarse[i] * step;
        }
    }

    private void ReadHighpass(int x, int y, Direction direction, bool adapt)
    {
        if (!_readers.AreTogether)
            _highpassIndex = ReadIndex(_readers.Highpass!, _highpass!);
        if (_highpass!.IndexBits == 0 && _highpass.Steps.Length > 1)
            _highpassIndex = _lowpassIndex;

        _coefficients.ReadBlockPatterns(_patterns);
        for (var channel = 0; channel < _output.Length; channel++)
        {
            var output = _output[channel];
            var blocks = output.BlocksAcross * output.BlocksDown;
            // The nearest block: at the right end of the first row to the left, or first in the last row above.
            var (left, above) = blocks switch { 16 => (5, 10), 8 => (1, 6), _ => (1, 2) };
            var isSet = x > 0 ? (_row[channel][x - 1].Pattern >> left & 1) != 0
                : y == 0 || (_above[channel][x].Pattern >> above & 1) != 0;
            _patterns[channel] = _blockPattern.Predict(_patterns[channel], blocks, channel > 0 ? 1 : 0, isSet);
            _row[channel][x].Pattern = _patterns[channel];
        }

        _highpass.Steps[_highpassIndex].CopyTo(_steps, 0);
        _coefficients.ReadHighpass(_samples, _patterns, _steps, direction == Direction.FromAbove, adapt);
        for (var channel = 0; channel < _output.Length; channel++)
            PredictHighpass(_samples[channel], _output[channel], direction);
    }

    /// <summary>Adds to each block what its neighbour in the same macroblock has along the edge between them.</summary>
    private static void PredictHighpass(int[] samples, JpegXrChannel output, Direction direction)
    {
        if (direction is not (Direction.FromLeft or Direction.FromAbove))
            return;
        var fromLeft = direction == Direction.FromLeft;
        var distance = fromLeft ? output.BlocksDown * 16 : 16;
        ReadOnlySpan<int> places = fromLeft ? [1, 5, 6] : [2, 9, 10];
        for (var block = 16; block < samples.Length; block += 16)
        {
            if (fromLeft ? block < distance : block / 16 % output.BlocksDown == 0)
                continue;
            foreach (var place in places)
                samples[block + place] += samples[block + place - distance];
        }
    }

    // ── Prediction of the coarse coefficients ───────────────────────────────

    /// <returns>Which way the finer coefficients are predicted.</returns>
    private Direction AddPrediction(int x, int y)
    {
        var direction = ChooseDirection(x, y);
        // The other coarse coefficients are predicted only between macroblocks of one quantizer.
        var isAlike = direction switch
        {
            Direction.FromAbove => _above[0][x].LowpassIndex == _lowpassIndex,
            Direction.FromLeft => _row[0][x - 1].LowpassIndex == _lowpassIndex,
            _ => false,
        };
        for (var channel = 0; channel < _coarse.Length; channel++)
        {
            var coarse = _coarse[channel];
            var isThin = _plane.Subsampled && channel > 0;
            ref readonly var left = ref _row[channel][Math.Max(x - 1, 0)];
            ref readonly var above = ref _above[channel][x];
            coarse[0] += direction switch
            {
                Direction.FromLeft => left.Dc,
                Direction.FromAbove => above.Dc,
                Direction.FromBoth => (left.Dc + above.Dc + (isThin ? 1 : 0)) >> 1,
                _ => 0,
            };
            if (isThin && _plane.Color == JpegXrColor.Yuv422)
                AddHalves(coarse, left, above, direction, isAlike);
            else if (isAlike && direction == Direction.FromAbove)
                AddColumn(coarse, above.Column, isThin);
            else if (isAlike)
                AddRow(coarse, left.Row, isThin);
        }
        return ChooseHighpassDirection();
    }

    private static void AddRow(int[] coarse, (int A, int B, int C) row, bool isThin)
    {
        coarse[1] += row.A;
        if (isThin)
            return;
        coarse[2] += row.B;
        coarse[3] += row.C;
    }

    private static void AddColumn(int[] coarse, (int A, int B, int C) column, bool isThin)
    {
        if (isThin)
        {
            coarse[2] += column.A;
            return;
        }
        coarse[4] += column.A;
        coarse[8] += column.B;
        coarse[12] += column.C;
    }

    /// <summary>4:2:2 keeps two sets of four coarse coefficients, one below the other.</summary>
    private static void AddHalves(int[] coarse, in Neighbour left, in Neighbour above, Direction direction, bool isAlike)
    {
        if (isAlike && direction == Direction.FromAbove)
        {
            coarse[4] += above.Halves;
            coarse[2] += above.Column.B;
            coarse[6] += coarse[2];
        }
        else if (isAlike)
        {
            coarse[4] += left.Halves;
            coarse[1] += left.Row.A;
            coarse[5] += left.Row.B;
        }
        else if (direction == Direction.FromAbove)
        {
            coarse[6] += coarse[2];
        }
    }

    private void RememberCoarse(int channel, ref Neighbour kept)
    {
        var coarse = _coarse[channel];
        kept.Dc = coarse[0];
        kept.LowpassIndex = _lowpassIndex;
        if (channel == 0 || !_plane.Subsampled)
        {
            kept.Row = (coarse[1], coarse[2], coarse[3]);
            kept.Column = (coarse[4], coarse[8], coarse[12]);
        }
        else if (_plane.Color == JpegXrColor.Yuv420)
        {
            kept.Row.A = coarse[1];
            kept.Column.A = coarse[2];
        }
        else
        {
            kept.Row = (coarse[1], coarse[5], 0);
            kept.Column = (coarse[2], coarse[6], 0);
            kept.Halves = coarse[4];
        }
    }

    /// <summary>Follows the edges that the macroblocks around this one show.</summary>
    private Direction ChooseDirection(int x, int y)
    {
        if (x == 0)
            return y == 0 ? Direction.None : Direction.FromAbove;
        if (y == 0)
            return Direction.FromLeft;

        int across = 0, down = 0;
        var channels = UsesThreeChannels ? 3 : 1;
        for (var channel = 0; channel < channels; channel++)
        {
            var corner = _above[channel][x - 1].Dc;
            var weight = channel > 0 || !UsesThreeChannels ? 1 : _plane.Color switch
            {
                JpegXrColor.Yuv420 => 8,
                JpegXrColor.Yuv422 => 4,
                _ => 2,
            };
            across += Size(corner - _row[channel][x - 1].Dc) * weight;
            down += Size(corner - _above[channel][x].Dc) * weight;
        }
        return Stronger(across, down);
    }

    private Direction ChooseHighpassDirection()
    {
        var y = _coarse[0];
        var across = Size(y[1]) + Size(y[2]) + Size(y[3]);
        var down = Size(y[4]) + Size(y[8]) + Size(y[12]);
        if (UsesThreeChannels)
        {
            foreach (var chroma in (ReadOnlySpan<int[]>)[_coarse[1], _coarse[2]])
            {
                across += Size(chroma[1]);
                down += Size(chroma[_plane.Subsampled ? 2 : 4]);
                if (_plane.Color != JpegXrColor.Yuv422)
                    continue;
                across += Size(chroma[5]);
                down += Size(chroma[6]);
            }
        }
        return Stronger(across, down);
    }

    private bool UsesThreeChannels => _plane.Color is not (JpegXrColor.Gray or JpegXrColor.Channels);

    private static Direction Stronger(int across, int down) =>
        across * DirectionWeight < down ? Direction.FromAbove : down * DirectionWeight < across ? Direction.FromLeft : Direction.FromBoth;

    /// <summary>The value without its sign, also for the one number that has no counterpart.</summary>
    private static int Size(int value) => value < 0 ? -value : value;
}
