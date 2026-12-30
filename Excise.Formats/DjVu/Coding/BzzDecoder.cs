namespace Excise.Formats.DjVu.Coding;

/// <summary>BZZ (appendix 4 of the DjVu 3 reference): block sorting, a move-to-front list and the Z'-Coder.</summary>
internal static class BzzDecoder
{
    private const int LargestBlock = 4 * 1024 * 1024;

    // A decision for position 0 and one for position 1, with three contexts each; then one decision
    // per group of positions 2-3, 4-7, ... 128-255, each followed by the contexts of its offset.
    private const int FirstGroupContext = 6;
    private const int ContextCount = FirstGroupContext + 256;

    public static byte[] Decode(ReadOnlyMemory<byte> data)
    {
        var zp = new ZpDecoder(data);
        var contexts = new byte[ContextCount];
        var output = new MemoryStream();
        while (ReadNumber(zp, 24) is > 0 and var size)
        {
            if (size > LargestBlock || output.Length + size > DjVuLimits.UnpackedBytes)
                throw new DjVuFormatException("A compressed part of the DjVu file is too large.");
            DecodeBlock(zp, contexts, size, output);
        }
        return output.ToArray();
    }

    private static int ReadNumber(ZpDecoder zp, int bits)
    {
        var value = 0;
        for (var i = 0; i < bits; i++)
            value = (value << 1) | zp.DecodeEven();
        return value;
    }

    private static void DecodeBlock(ZpDecoder zp, byte[] contexts, int size, MemoryStream output)
    {
        var speed = zp.DecodeEven() == 0 ? 0 : 1 + zp.DecodeEven();
        var list = new MoveToFrontList(speed);
        var sorted = new byte[size];
        var marker = -1;
        var position = 3;
        for (var i = 0; i < size; i++)
        {
            position = ReadPosition(zp, contexts, Math.Min(position, 2));
            if (position < 256)
                sorted[i] = list.Take(position);
            else if (marker < 0)
                marker = i;
            else
                throw Damaged();
            if ((i & 0xFFF) == 0 && zp.RanOut)
                throw Damaged();
        }
        if (marker < 1)
            throw Damaged();
        Unsort(sorted, marker, output);
    }

    /// <summary>A position in the move-to-front list, or 256 for the end-of-block marker.</summary>
    private static int ReadPosition(ZpDecoder zp, byte[] contexts, int previous)
    {
        if (zp.Decode(ref contexts[previous]) != 0)
            return 0;
        if (zp.Decode(ref contexts[3 + previous]) != 0)
            return 1;
        var context = FirstGroupContext;
        for (var bits = 1; bits < 8; bits++)
        {
            if (zp.Decode(ref contexts[context++]) != 0)
            {
                var node = 1;
                for (var i = 0; i < bits; i++)
                    node = (node << 1) | zp.Decode(ref contexts[context + node - 1]);
                return node; // The leading 1 of the node number is the start of the group.
            }
            context += (1 << bits) - 1;
        }
        return 256;
    }

    /// <summary>Undoes the Burrows-Wheeler transform. The marker sorts before every byte.</summary>
    private static void Unsort(byte[] sorted, int marker, MemoryStream output)
    {
        var rank = new int[sorted.Length];
        var start = new int[256];
        for (var i = 0; i < sorted.Length; i++)
        {
            if (i != marker)
                rank[i] = start[sorted[i]]++;
        }
        var total = 1;
        for (var i = 0; i < 256; i++)
            (start[i], total) = (total, total + start[i]);

        var text = new byte[sorted.Length - 1];
        var at = 0;
        for (var i = text.Length - 1; i >= 0; i--)
        {
            if (at == marker)
                throw Damaged();
            var value = sorted[at];
            text[i] = value;
            at = start[value] + rank[at];
        }
        if (at != marker)
            throw Damaged();
        output.Write(text);
    }

    private static DjVuFormatException Damaged() => new("A compressed part of the DjVu file is damaged.");

    /// <summary>
    /// The list of byte values, most frequent first. Only the first four places keep a frequency,
    /// and <paramref name="speed"/> says how fast older occurrences stop counting (13.2.2.2).
    /// </summary>
    private sealed class MoveToFrontList(int speed)
    {
        private const int Tracked = 4;
        private const int Overflow = 0x10000000;

        private readonly byte[] _values = [.. Enumerable.Range(0, 256).Select(i => (byte)i)];
        private readonly int[] _frequencies = new int[Tracked];
        private int _weight = 4;

        public byte Take(int position)
        {
            var value = _values[position];
            _weight += _weight >> speed;
            if (_weight > Overflow)
            {
                _weight >>= 24;
                for (var i = 0; i < Tracked; i++)
                    _frequencies[i] >>= 24;
            }

            var frequency = _weight + (position < Tracked ? _frequencies[position] : 0);
            var target = position;
            if (target >= Tracked)
            {
                Array.Copy(_values, Tracked - 1, _values, Tracked, position - Tracked + 1);
                target = Tracked - 1;
            }
            for (; target > 0 && frequency >= _frequencies[target - 1]; target--)
            {
                _values[target] = _values[target - 1];
                _frequencies[target] = _frequencies[target - 1];
            }
            _values[target] = value;
            _frequencies[target] = frequency;
            return value;
        }
    }
}
