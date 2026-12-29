// Translated from Microsoft's jxrlib and changed for Excise. See LICENSE-jxrlib.md.

namespace Excise.Formats.Pictures.JpegXr;

/// <summary>
/// Reads the coefficients of one picture in one tile, macroblock by macroblock, with all the codes and
/// counts that adapt along the way.
/// </summary>
internal sealed class JpegXrCoefficients
{
    private static readonly int[] ScanAcross = [0, 1, 4, 5, 2, 8, 6, 9, 3, 12, 10, 7, 13, 11, 14, 15];
    private static readonly int[] ScanDown = [0, 4, 8, 5, 1, 12, 9, 6, 2, 13, 3, 15, 7, 10, 14, 11];

    /// <summary>Where the transform expects each coefficient of a block.</summary>
    private static readonly int[] TransformOrder = [0, 5, 1, 6, 10, 12, 8, 14, 2, 4, 3, 7, 9, 13, 11, 15];

    /// <summary>The blocks of a macroblock in the order they are stored, by their place in the buffer.</summary>
    private static readonly int[] BlockOrder = [0, 4, 1, 5, 8, 12, 9, 13, 2, 6, 3, 7, 10, 14, 11, 15];

    private static readonly int[] BlockOrder422 = [0, 4, 1, 5, 2, 6, 3, 7];
    private static readonly int[] BlockOrder420 = [0, 2, 1, 3];

    private static readonly int[] TwoOfFour = [6, 9, 10, 12];
    private static readonly int[] PatternOfOnes = [0, 15, 3, 12, 1, 2, 4, 8, 5, 6, 9, 10, 7, 11, 13, 14];

    private readonly JpegXrPlane _plane;
    private readonly JpegXrTileReaders _readers;
    private readonly int _trimmedBits;

    // The codes of the DC band, the lowpass band and the highpass band.
    private readonly AdaptiveHuffman _run = new(5);
    private readonly AdaptiveHuffman _chromaBlocks = new(4);
    private readonly AdaptiveHuffman _dcPresence = new(8);
    private readonly AdaptiveHuffman[] _dcLevel = [new(7), new(7)];
    private readonly BandCodes _lowpass = new();
    private readonly BandCodes _highpass = new();
    private readonly AdaptiveHuffman _pattern;
    private readonly AdaptiveHuffman _patternOfFour = new(5);

    private readonly JpegXrBitModel _dcModel;
    private readonly JpegXrBitModel _lowpassModel;
    private readonly JpegXrBitModel _highpassModel;
    private readonly JpegXrScan _lowpassScan = new(ScanAcross);
    private readonly JpegXrScan _acrossScan = new(InTransformOrder(ScanAcross));
    private readonly JpegXrScan _downScan = new(InTransformOrder(ScanDown));
    private int _countFull = 1;
    private int _countEmpty = 1;

    /// <param name="plane">The picture.</param>
    /// <param name="readers">Where the bands of this tile are.</param>
    /// <param name="trimmedBits">How many of the lowest bits the file leaves out.</param>
    public JpegXrCoefficients(JpegXrPlane plane, JpegXrTileReaders readers, int trimmedBits)
    {
        _plane = plane;
        _readers = readers;
        _trimmedBits = trimmedBits;
        _pattern = new(HasSeparateChroma ? 9 : 5);
        _dcModel = JpegXrBitModel.Dc(plane);
        _lowpassModel = JpegXrBitModel.Lowpass(plane);
        _highpassModel = JpegXrBitModel.Highpass(plane);
    }

    private bool HasSeparateChroma => _plane.Color is JpegXrColor.Yuv420 or JpegXrColor.Yuv422 or JpegXrColor.Yuv444;

    /// <summary>Starts counting anew, as every sixteenth macroblock does.</summary>
    public void ResetScans()
    {
        _lowpassScan.ResetUses();
        _acrossScan.ResetUses();
        _downScan.ResetUses();
    }

    // ── DC ──────────────────────────────────────────────────────────────────

    /// <summary>Reads the first coefficient of each channel.</summary>
    public void ReadDc(int[][] coarse, bool adapt)
    {
        var reader = _readers.Dc;
        var present = HasSeparateChroma ? _dcPresence.ReadUncounted(reader) : 0;
        int first = 0, others = 0;
        for (var channel = 0; channel < _plane.Channels; channel++)
        {
            var chroma = channel > 0 ? 1 : 0;
            var isPresent = HasSeparateChroma ? (present >> (2 - channel) & 1) != 0 : reader.ReadFlag();
            var value = 0;
            if (isPresent)
            {
                value = ReadLevel(reader, _dcLevel[HasSeparateChroma ? chroma : 0]) - 1;
                if (chroma == 0)
                    first++;
                else
                    others++;
            }
            var bits = _dcModel.Bits[chroma];
            value = (value << bits) | reader.Read(bits);
            coarse[channel][0] = value != 0 && reader.ReadFlag() ? -value : value;
        }
        _dcModel.Update(first, others);

        if (adapt && _plane.Bands == JpegXrBands.DcOnly)
            foreach (var level in _dcLevel)
                level.Adapt();
    }

    // ── Lowpass ─────────────────────────────────────────────────────────────

    /// <summary>Reads the other coarse coefficients, one for each block of 4 x 4 samples.</summary>
    public void ReadLowpass(int[][] coarse, bool adapt)
    {
        var reader = _readers.Lowpass!;
        var groups = _plane.Subsampled ? 2 : _plane.Channels;
        var present = HasSeparateChroma ? ReadLowpassPattern(reader, groups) : 0;
        if (!HasSeparateChroma)
            for (var channel = 0; channel < groups; channel++)
                present |= reader.Read(1) << channel;

        int first = 0, others = 0;
        for (var group = 0; group < groups; group++)
        {
            var bits = _lowpassModel.Bits[group > 0 ? 1 : 0];
            var together = _plane.Subsampled && group > 0;
            if ((present >> group & 1) != 0)
            {
                var count = together ? ReadLowpassPair(reader, coarse) : ReadLowpassBlock(reader, coarse[group], group > 0);
                if (group == 0)
                    first += count;
                else
                    others += count;
            }
            if (bits == 0)
                continue;
            var last = together ? _plane.BlocksAcross(1) * _plane.BlocksDown(1) : 16;
            for (var i = 1; i < last; i++)
            {
                Refine(reader, ref coarse[group][i], bits);
                if (together)
                    Refine(reader, ref coarse[2][i], bits);
            }
        }
        _lowpassModel.Update(first, others);

        if (!adapt)
            return;
        foreach (var level in _dcLevel)
            level.Adapt();
        _lowpass.Adapt();
    }

    private int ReadLowpassPattern(JpegXrBitReader reader, int groups)
    {
        var full = groups * 4 - 5; // 3 for two groups, 7 for three
        int pattern;
        if (_countEmpty <= 0 || _countFull < 0)
        {
            pattern = 0;
            if (reader.ReadFlag())
            {
                var rest = reader.Read(groups - 1);
                pattern = rest == 0 ? 1 : rest * 2 + reader.Read(1);
            }
            if (_countFull < _countEmpty)
                pattern = full - pattern;
        }
        else
        {
            pattern = reader.Read(groups);
        }
        _countFull = Math.Clamp(_countFull + (pattern == full ? -3 : 1), -8, 7);
        _countEmpty = Math.Clamp(_countEmpty + (pattern == 0 ? -3 : 1), -8, 7);
        return pattern;
    }

    private int ReadLowpassBlock(JpegXrBitReader reader, int[] coarse, bool chroma)
    {
        var run = new Run(this, _lowpass, reader, chroma, 1);
        do
        {
            run.Next();
            coarse[_lowpassScan.Use(run.Place)] = run.Level;
        }
        while (!run.IsLast);
        return run.Count;
    }

    /// <summary>The two thinned out channels share one sequence, taking turns.</summary>
    private int ReadLowpassPair(JpegXrBitReader reader, int[][] coarse)
    {
        var is420 = _plane.Color == JpegXrColor.Yuv420;
        ReadOnlySpan<int> order = is420 ? [1, 2, 3] : [4, 1, 2, 3, 5, 6, 7];
        var start = is420 ? 10 : 2;
        var run = new Run(this, _lowpass, reader, true, start);
        do
        {
            run.Next();
            var place = run.Place - start;
            coarse[1 + (place & 1)][order[place >> 1]] = run.Level;
        }
        while (!run.IsLast);
        return run.Count;
    }

    private static void Refine(JpegXrBitReader reader, ref int value, int bits)
    {
        if (value > 0)
            value = (value << bits) + reader.Read(bits);
        else if (value < 0)
            value = (value << bits) - reader.Read(bits);
        else
            value = reader.ReadSigned(bits);
    }

    // ── Highpass ────────────────────────────────────────────────────────────

    /// <summary>Reads which blocks hold highpass coefficients, as the difference from what is expected.</summary>
    public void ReadBlockPatterns(int[] patterns)
    {
        var reader = _readers.Highpass!;
        Array.Clear(patterns);
        var groups = HasSeparateChroma ? 1 : _plane.Channels;
        for (var group = 0; group < groups; group++)
        {
            var quarters = ReadFour(reader, _patternOfFour.Read(reader), 1);
            for (var quarter = 0; quarter < 4; quarter++)
                if ((quarters >> quarter & 1) != 0)
                    ReadQuarter(reader, patterns, group, quarter);
        }
    }

    private void ReadQuarter(JpegXrBitReader reader, int[] patterns, int group, int quarter)
    {
        var value = _pattern.Read(reader) + 1;
        var chroma = 0;
        if (value >= 6)
        {
            chroma = reader.ReadFlag() ? 1 : reader.ReadFlag() ? 2 : 3;
            if (value == 9 && !reader.ReadFlag())
                value = reader.ReadFlag() ? 10 : 11;
            value -= 6;
        }
        // How many of the four blocks: none, all, pairs beside each other, one, other pairs, three.
        var (offset, bits) = value switch { 0 => (0, 0), 1 => (4, 2), 2 => (2, 1), 3 => (8, 2), 4 => (12, 2), _ => (1, 0) };
        patterns[group] |= PatternOfOnes[offset + reader.Read(bits)] << (quarter * 4);

        for (var i = 0; i < 2; i++)
        {
            if ((chroma >> i & 1) == 0)
                continue;
            patterns[1 + i] |= _plane.Color switch
            {
                JpegXrColor.Yuv444 => ReadFour(reader, _chromaBlocks.ReadUncounted(reader), 0) << (quarter * 4),
                JpegXrColor.Yuv420 => 1 << quarter,
                _ => (reader.ReadFlag() ? 1 : reader.ReadFlag() ? 4 : 5) << (quarter + (quarter & 2)),
            };
        }
    }

    /// <summary>Which of four are set, from how many are.</summary>
    /// <param name="reader">Where the rest of the answer is.</param>
    /// <param name="symbol">The number set.</param>
    /// <param name="one">The symbol that means one.</param>
    private static int ReadFour(JpegXrBitReader reader, int symbol, int one)
    {
        switch (symbol - one)
        {
            case -1:
                return 0;
            case 0:
                return 1 << reader.Read(2);
            case 1:
                var pair = reader.Read(2);
                return pair switch { 0 => 3, 1 => 5, _ => TwoOfFour[pair * 2 + reader.Read(1) - 4] };
            case 2:
                return 0xf ^ (1 << reader.Read(2));
            default:
                return 0xf;
        }
    }

    /// <summary>Reads the finer coefficients of a macroblock, and multiplies them by their steps.</summary>
    /// <param name="samples">The macroblock: for each channel its blocks, column by column, 16 numbers each.</param>
    /// <param name="patterns">Which blocks hold any.</param>
    /// <param name="steps">The step of each channel.</param>
    /// <param name="scanDown">Whether the edges in it run across, so that the scan runs down.</param>
    /// <param name="adapt">Whether the codes may change after it.</param>
    public void ReadHighpass(int[][] samples, int[] patterns, int[] steps, bool scanDown, bool adapt)
    {
        var scan = scanDown ? _downScan : _acrossScan;
        int first = 0, others = 0;
        for (var channel = 0; channel < _plane.Channels; channel++)
        {
            var chroma = channel > 0;
            var order = BlocksOf(channel);
            for (var i = 0; i < order.Length; i++)
            {
                var block = samples[channel].AsSpan(order[i] * 16, 16);
                var count = ReadBlock(block, (patterns[channel] >> i & 1) != 0, steps[channel], scan, chroma);
                if (chroma)
                    others += count;
                else
                    first += count;
            }
        }
        _highpassModel.Update(first, others);

        if (!adapt)
            return;
        _pattern.Adapt();
        _patternOfFour.Adapt();
        _highpass.Adapt();
    }

    private int[] BlocksOf(int channel) => channel == 0 ? BlockOrder : _plane.Color switch
    {
        JpegXrColor.Yuv420 => BlockOrder420,
        JpegXrColor.Yuv422 => BlockOrder422,
        _ => BlockOrder,
    };

    private int ReadBlock(Span<int> block, bool isPresent, int step, JpegXrScan scan, bool chroma)
    {
        var bits = _highpassModel.Bits[chroma ? 1 : 0];
        var count = 0;
        if (isPresent)
        {
            var run = new Run(this, _highpass, _readers.Highpass!, chroma, 1);
            do
            {
                run.Next();
                block[scan.Use(run.Place)] = run.Level * (step << bits);
            }
            while (!run.IsLast);
            count = run.Count;
        }

        var plain = bits - _trimmedBits;
        if (plain <= 0 || _readers.Flexbits is not { } reader)
            return count;
        var plainStep = step << _trimmedBits;
        for (var i = 1; i < 16; i++)
        {
            ref var value = ref block[TransformOrder[i]];
            if (value > 0)
                value += plainStep * reader.Read(plain);
            else if (value < 0)
                value -= plainStep * reader.Read(plain);
            else
                value = plainStep * reader.ReadSigned(plain);
        }
        return count;
    }

    private static int[] InTransformOrder(int[] scan) => [.. scan.Select(i => TransformOrder[i])];

    // ── Runs and levels ─────────────────────────────────────────────────────

    private int ReadRun(JpegXrBitReader reader, int longest)
    {
        if (longest < 5)
        {
            var length = 1;
            while (length < longest && !reader.ReadFlag())
                length++;
            return length;
        }
        var symbol = _run.ReadUncounted(reader);
        if (longest >= 11)
            return symbol switch { 2 => 3 + reader.Read(1), 3 => 5 + reader.Read(1), 4 => 7 + reader.Read(3), _ => symbol + 1 };
        if (longest >= 7)
            return symbol switch { 2 => 3 + reader.Read(1), 3 => 5 + reader.Read(1), 4 => 7 + reader.Read(2), _ => symbol + 1 };
        return symbol == 4 ? 5 + reader.Read(1) : symbol + 1;
    }

    private static int ReadLevel(JpegXrBitReader reader, AdaptiveHuffman code)
    {
        switch (code.Read(reader))
        {
            case 0:
                return 2;
            case 1:
                return 3;
            case 2:
                return 4 + reader.Read(1);
            case 3:
                return 6 + reader.Read(2);
            case 4:
                return 10 + reader.Read(2);
            case 5:
                return 14 + reader.Read(2);
            default:
                var bits = reader.Read(4) + 4;
                if (bits == 19)
                    bits += reader.Read(2);
                if (bits == 22)
                    bits += reader.Read(3);
                return 2 + (1 << bits) + reader.Read(bits);
        }
    }

    /// <summary>The codes for runs and levels of one band.</summary>
    private sealed class BandCodes
    {
        /// <summary>For the first channel and the others: the first symbol, then two contexts for the rest.</summary>
        public AdaptiveHuffman[] Symbols { get; } = [new(12), new(6), new(6), new(12), new(6), new(6)];

        public AdaptiveHuffman[] Levels { get; } = [new(7), new(7)];

        public void Adapt()
        {
            foreach (var symbols in Symbols)
                symbols.Adapt();
            foreach (var levels in Levels)
                levels.Adapt();
        }
    }

    /// <summary>
    /// Walks the coefficients of a block that are not zero. Each symbol says whether this level is larger
    /// than one, and what follows it: nothing (0), zeros and then a level (2), or a level at once (1).
    /// </summary>
    private struct Run(JpegXrCoefficients owner, BandCodes codes, JpegXrBitReader reader, bool chroma, int start)
    {
        private readonly int _codes = chroma ? 3 : 0;
        private int _next = start;
        private int _follows = -1;
        private int _context;

        public int Place { get; private set; }
        public int Level { get; private set; }
        public int Count { get; private set; }
        public readonly bool IsLast => _follows == 0;

        public void Next()
        {
            bool isLarge;
            if (_follows < 0)
            {
                var symbol = codes.Symbols[_codes].Read(reader);
                isLarge = (symbol & 2) != 0;
                _follows = symbol >> 2;
                _context = symbol & 1 & _follows;
                ReadLevel(isLarge);
                Place = _next + ((symbol & 1) == 0 ? owner.ReadRun(reader, 15 - _next) : 0);
            }
            else
            {
                Place = _next + ((_follows & 1) == 0 ? owner.ReadRun(reader, 15 - _next) : 0);
                var symbol = ReadSymbol(Place + 1);
                isLarge = (symbol & 1) != 0;
                _follows = symbol >> 1;
                _context &= _follows;
                ReadLevel(isLarge);
            }
            if (Place > 15)
                throw new InvalidDataException("A block of the JPEG XR picture holds too many coefficients.");
            _next = Place + 1;
            Count++;
        }

        private readonly int ReadSymbol(int next)
        {
            if (next < 15)
                return codes.Symbols[_codes + _context + 1].Read(reader);
            if (next > 15)
                return reader.Read(1);
            if (!reader.ReadFlag())
                return 0;
            return reader.ReadFlag() ? 1 + 2 * reader.Read(1) : 2;
        }

        private void ReadLevel(bool isLarge)
        {
            var isNegative = reader.ReadFlag();
            var level = isLarge ? JpegXrCoefficients.ReadLevel(reader, codes.Levels[_context]) : 1;
            Level = isNegative ? -level : level;
        }
    }
}
