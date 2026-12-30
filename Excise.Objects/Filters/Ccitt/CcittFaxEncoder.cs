using System.Numerics;
using Tables = Excise.Objects.Filters.Ccitt.CcittFaxFilterDecoder.CcittTables;

namespace Excise.Objects.Filters.Ccitt;

/// <summary>Writes Group 4 fax data (ITU-T T.6), PDF's CCITTFaxDecode with a K of -1 (#2766).</summary>
internal static class CcittFaxEncoder
{
    private const int PassCode = 0b0001, PassBits = 4, HorizontalCode = 0b001, HorizontalBits = 3;
    private const int EndOfLineCode = 1, EndOfLineBits = 12;
    private const int LongestRun = 2560;

    /// <param name="bits">The picture: one bit per pixel, rows from the top, first pixel in the high bit, 1 is black.</param>
    /// <param name="width">Pixels across.</param>
    /// <param name="height">Pixels down.</param>
    public static byte[] EncodeGroup4(ReadOnlySpan<byte> bits, int width, int height)
    {
        var stride = (width + 7) / 8;
        var writer = new BitWriter();
        // Where the color changes along a row, from white at its start. Past the last change comes the width.
        var above = new int[width + 4];
        var row = new int[width + 4];
        Array.Fill(above, width);
        for (var y = 0; y < height; y++)
        {
            FindChanges(bits.Slice(y * stride, stride), width, row);
            EncodeRow(writer, row, above, width);
            (above, row) = (row, above);
        }
        writer.Write(EndOfLineCode, EndOfLineBits);
        writer.Write(EndOfLineCode, EndOfLineBits);
        return writer.Finish();
    }

    private static void FindChanges(ReadOnlySpan<byte> row, int width, int[] changes)
    {
        var count = 0;
        var before = 0; // the pixel to the left of this byte
        for (var i = 0; i < row.Length; i++)
        {
            var value = row[i];
            var changed = (byte)(value ^ ((value >> 1) | (before << 7)));
            while (changed != 0)
            {
                var bit = BitOperations.LeadingZeroCount((uint)changed) - 24;
                changed &= (byte)(0x7F >> bit);
                if ((i * 8) + bit < width)
                    changes[count++] = (i * 8) + bit;
            }
            before = value & 1;
        }
        changes.AsSpan(count, Math.Min(4, changes.Length - count)).Fill(width);
    }

    /// <summary>T.6, 2.2: a0, a1, a2, b1 and b2 are the names of the standard.</summary>
    private static void EncodeRow(BitWriter writer, int[] row, int[] above, int width)
    {
        var a0 = -1;
        var next = 0; // of a1 in row; even when a0 is white
        var over = 0; // of b1 in above
        while (a0 < width)
        {
            var white = (next & 1) == 0;
            // b1 changes to the color that a0 does not have, as a1 does.
            while (over > 0 && above[over - 1] > a0)
                over--;
            while (above[over] < width && (above[over] <= a0 || (over & 1) != (next & 1)))
                over++;
            var (a1, b1) = (row[next], above[over]);
            var b2 = b1 < width ? above[over + 1] : width;

            if (b2 < a1)
            {
                writer.Write(PassCode, PassBits);
                a0 = b2;
            }
            else if (Math.Abs(a1 - b1) <= 3)
            {
                var (code, length) = Tables.Group4Vertical[a1 > b1 ? (2 * (a1 - b1)) - 1 : 2 * (b1 - a1)];
                writer.Write(code, length);
                a0 = a1;
                next++;
            }
            else
            {
                var a2 = a1 < width ? row[next + 1] : width;
                writer.Write(HorizontalCode, HorizontalBits);
                WriteRun(writer, a1 - Math.Max(a0, 0), white);
                WriteRun(writer, a2 - a1, !white);
                a0 = a2;
                next += 2;
            }
        }
    }

    private static void WriteRun(BitWriter writer, int length, bool white)
    {
        var makeup = white ? Tables.WhiteMakeup : Tables.BlackMakeup;
        while (length >= 64)
        {
            var part = Math.Min(length - (length % 64), LongestRun);
            var (code, bits) = makeup[part];
            writer.Write(code, bits);
            length -= part;
        }
        var last = (white ? Tables.WhiteTerminating : Tables.BlackTerminating)[length];
        writer.Write(last.code, last.bits);
    }

    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = [];
        private uint _pending;
        private int _count;

        public void Write(int code, int bits)
        {
            _pending = (_pending << bits) | (uint)code;
            for (_count += bits; _count >= 8; _count -= 8)
                _bytes.Add((byte)(_pending >> (_count - 8)));
        }

        public byte[] Finish()
        {
            if (_count > 0)
                _bytes.Add((byte)(_pending << (8 - _count)));
            return [.. _bytes];
        }
    }
}
