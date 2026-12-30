using Excise.Objects;

namespace Excise.Rendering.Fonts;

/// <summary>
/// Drops the hinting entries of a CFF program's Private DICT (#1937). They only guide
/// rasterizing at small sizes, but the macOS backend refuses the whole font when one is
/// malformed (pdf.js bug1308536 has reserved bytes among them), and the page is then drawn in
/// a substitute font. The entries that change glyphs or widths stay: Subrs, defaultWidthX and
/// nominalWidthX. The DICT keeps its place, so nothing else in the file moves.
///
/// For a program the backend has already refused; null when there is nothing to drop, the font
/// is CID-keyed (its Private DICTs are elsewhere), or the program cannot be read.
/// </summary>
internal static class CffPrivateDictRepair
{
    private const int Subrs = 19;
    private const int DefaultWidthX = 20;
    private const int NominalWidthX = 21;
    private const int Private = 18;

    public static byte[]? TryRepair(byte[] cff)
    {
        try
        {
            return Repair(cff);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }

    private static byte[]? Repair(byte[] cff)
    {
        // Header, Name INDEX, then the Top DICT INDEX, whose first entry is this font's.
        var (_, _, nameEnd) = FirstIndexEntry(cff, cff[2]);
        var (topStart, topEnd, _) = FirstIndexEntry(cff, nameEnd);
        if (Entries(cff, topStart, topEnd).LastOrDefault(e => e.Operator == Private) is not { Operands.Count: 2 } entry)
            return null;

        var sizeAt = entry.Operands[0];
        var size = Integer(cff, sizeAt.Start);
        var start = Integer(cff, entry.Operands[1].Start);
        if (size <= 0 || start <= 0 || start + size > cff.Length)
            return null;

        var kept = new List<byte>();
        foreach (var e in Entries(cff, start, start + size))
        {
            if (e.Operator is Subrs or DefaultWidthX or NominalWidthX && e.Operands.Count == 1)
            {
                kept.AddRange(cff.AsSpan(e.Operands[0].Start, e.Operands[0].Length));
                kept.Add((byte)e.Operator);
            }
        }

        if (kept.Count == size)
            return null;

        var repaired = (byte[])cff.Clone();
        kept.CopyTo(repaired, start);
        return WriteInteger(repaired.AsSpan(sizeAt.Start, sizeAt.Length), kept.Count) ? repaired : null;
    }

    private static (int Start, int End, int IndexEnd) FirstIndexEntry(byte[] cff, int at)
    {
        var count = (cff[at] << 8) | cff[at + 1];
        if (count == 0)
            return (at + 2, at + 2, at + 2);
        var offSize = cff[at + 2];
        var data = at + 3 + ((count + 1) * offSize) - 1; // offsets count from 1
        return (data + Offset(0), data + Offset(1), data + Offset(count));

        int Offset(int i)
        {
            var value = 0;
            for (var b = 0; b < offSize; b++)
                value = (value << 8) | cff[at + 3 + (i * offSize) + b];
            return value;
        }
    }

    private sealed record Entry(int Operator, List<(int Start, int Length)> Operands);

    /// <summary>A DICT's entries. A reserved byte voids the operands before it; two-byte operators are 1200 + the second.</summary>
    private static IEnumerable<Entry> Entries(byte[] cff, int at, int end)
    {
        var operands = new List<(int, int)>();
        while (at < end)
        {
            var b = cff[at];
            if (b <= 21)
            {
                var op = b == 12 && at + 1 < end ? 1200 + cff[at + 1] : b;
                yield return new Entry(op, operands);
                operands = new List<(int, int)>();
                at += b == 12 ? 2 : 1;
                continue;
            }

            var length = b switch
            {
                28 => 3,
                29 => 5,
                30 => RealLength(cff, at, end),
                >= 32 and <= 246 => 1,
                >= 247 and <= 254 => 2,
                _ => 0,
            };
            if (length == 0 || at + length > end)
                operands.Clear();
            else
                operands.Add((at, length));
            at += Math.Max(1, length);
        }
    }

    private static int RealLength(byte[] cff, int at, int end)
    {
        for (var i = at + 1; i < end; i++)
        {
            if ((cff[i] & 0x0F) == 0x0F || (cff[i] >> 4) == 0x0F)
                return i + 1 - at;
        }

        return 0;
    }

    private static int Integer(byte[] cff, int at) => cff[at] switch
    {
        28 => (short)((cff[at + 1] << 8) | cff[at + 2]),
        29 => (cff[at + 1] << 24) | (cff[at + 2] << 16) | (cff[at + 3] << 8) | cff[at + 4],
        >= 32 and <= 246 => cff[at] - 139,
        >= 247 and <= 250 => ((cff[at] - 247) * 256) + cff[at + 1] + 108,
        _ => -1,
    };

    /// <summary>Writes <paramref name="value"/> in as many bytes as the number it replaces; false when none fits.</summary>
    private static bool WriteInteger(Span<byte> at, int value)
    {
        switch (at.Length)
        {
            case 1 when value <= 107:
                at[0] = (byte)(value + 139);
                return true;
            case 2 when value is >= 108 and <= 1131:
                at[0] = (byte)(247 + ((value - 108) >> 8));
                at[1] = (byte)(value - 108);
                return true;
            case 3 when value <= short.MaxValue:
                at[0] = 28;
                at[1] = (byte)(value >> 8);
                at[2] = (byte)value;
                return true;
            case 5:
                at[0] = 29;
                at[1] = (byte)(value >> 24);
                at[2] = (byte)(value >> 16);
                at[3] = (byte)(value >> 8);
                at[4] = (byte)value;
                return true;
            default:
                return false;
        }
    }
}
