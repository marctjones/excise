// Translated from Microsoft's jxrlib and changed for Excise. See LICENSE-jxrlib.md.

namespace Excise.Formats.Pictures.JpegXr;

/// <summary>
/// One of the format's variable length codes. It has up to five code tables, and moves to a neighbouring
/// one when the symbols decoded so far would have been shorter there.
/// </summary>
internal sealed class AdaptiveHuffman
{
    private const int Threshold = 8;
    private const int Memory = 64;

    private static readonly Alphabet[] Alphabets = new Alphabet[13];

    private readonly Alphabet _alphabet;
    private int _table;
    private int _lower;
    private int _upper;

    static AdaptiveHuffman()
    {
        Alphabets[4] = new(["1 01 000 001"], [[0, 0, 0, 0]]);
        Alphabets[5] = new(["1 01 001 0000 0001", "1 000 001 010 011"], [[0, -1, 0, 1, 1]]);
        Alphabets[6] = new(
            [
                "1 00000 001 00001 01 0001",
                "01 0000 10 0001 11 001",
                "0000 0001 01 10 11 001",
                "00000 00001 01 1 0001 001",
            ],
            [[-1, 1, 1, 1, 0, 1], [-2, 0, 0, 2, 0, 0], [-1, -1, 0, 1, -2, 0]]);
        Alphabets[7] = new(["01 10 11 001 0001 00000 00001", "1 01 001 0001 00001 000000 000001"], [[1, 0, -1, -1, -1, -1, -1]]);
        Alphabets[8] = new(["10 001 00001 0001 11 010 00000 011"], [[0, 0, 0, 0, 0, 0, 0, 0]]);
        Alphabets[9] = new(
            [
                "010 00000 0010 00001 00010 1 011 00011 0011",
                "1 001 010 0001 000001 011 00001 0000000 0000001",
            ],
            [[2, 2, 1, 1, -1, -2, -2, -2, -3]]);
        Alphabets[12] = new(
            [
                "00001 000001 0000000 0000001 00100 010 00101 1 00110 0001 00111 011",
                "0010 00010 000000 000001 0011 010 00011 11 011 100 00001 101",
                "11 001 0000000 0000001 00001 010 0000010 011 100 101 0000011 0001",
                "001 11 0000000 00001 00010 010 0000001 011 00011 100 000001 101",
                "010 1 0000001 0001 0000010 011 00000000 0010 0000011 0011 00000001 00001",
            ],
            [
                [1, 1, 1, 1, 1, 0, 0, -1, 2, 1, 0, 0],
                [2, 2, -1, -1, -1, 0, -2, -1, 0, 0, -2, -1],
                [-1, 1, 0, 2, 0, 0, 0, 0, -2, 0, 1, 1],
                [0, 1, 0, 1, -2, 0, -1, -1, -2, -1, -2, -2],
            ]);
    }

    /// <param name="symbols">How many symbols the code has, which says which code it is.</param>
    public AdaptiveHuffman(int symbols)
    {
        _alphabet = Alphabets[symbols];
        _table = _alphabet.Deltas.Length > 1 ? 1 : 0;
    }

    /// <summary>Reads a symbol, and counts it towards the choice of the next table.</summary>
    public int Read(JpegXrBitReader reader)
    {
        var symbol = ReadUncounted(reader);
        var deltas = _alphabet.Deltas;
        if (deltas.Length == 1)
        {
            _lower += deltas[0][symbol];
            _upper = _lower;
        }
        else
        {
            _lower += deltas[Math.Max(_table - 1, 0)][symbol];
            _upper += deltas[Math.Min(_table, deltas.Length - 1)][symbol];
        }
        return symbol;
    }

    public int ReadUncounted(JpegXrBitReader reader)
    {
        var entry = _alphabet.Lookup[_table][reader.Peek(Alphabet.LongestCode)];
        reader.Skip(entry & 15);
        return entry >> 4;
    }

    /// <summary>Moves to another table if the counts call for it.</summary>
    public void Adapt()
    {
        if (_lower < -Threshold && _table > 0)
        {
            _table--;
            _lower = _upper = 0;
        }
        else if (_upper > Threshold && _table < _alphabet.Lookup.Length - 1)
        {
            _table++;
            _lower = _upper = 0;
        }
        _lower = Math.Clamp(_lower, -Memory, Memory);
        _upper = Math.Clamp(_upper, -Memory, Memory);
    }

    private sealed class Alphabet
    {
        public const int LongestCode = 8;

        /// <param name="codes">For each table, the code word of each symbol.</param>
        /// <param name="deltas">For each step between two tables, how many bits each symbol would save after it.</param>
        public Alphabet(string[] codes, int[][] deltas)
        {
            Deltas = deltas;
            Lookup = [.. codes.Select(BuildLookup)];
        }

        public int[][] Deltas { get; }

        /// <summary>For each table and the next eight bits, the symbol times 16 and the length of its code.</summary>
        public byte[][] Lookup { get; }

        private static byte[] BuildLookup(string codes)
        {
            var lookup = new byte[1 << LongestCode];
            var words = codes.Split(' ');
            for (var symbol = 0; symbol < words.Length; symbol++)
            {
                var free = LongestCode - words[symbol].Length;
                var first = System.Convert.ToInt32(words[symbol], 2) << free;
                lookup.AsSpan(first, 1 << free).Fill((byte)((symbol << 4) | words[symbol].Length));
            }
            return lookup;
        }
    }
}
