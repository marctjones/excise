using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Core.Fonts;

/// <summary>
/// A CFF program taken apart for an edit: where each structure is, and the two ways to write it with a change.
/// <see cref="Replace"/> puts new INDEXes in the place of old ones and moves the offsets behind them;
/// <see cref="WriteOut"/> lays the whole program out again.
/// </summary>
internal sealed class CffProgram
{
    internal const int OpCharset = 15, OpEncoding = 16, OpCharStrings = 17, OpPrivate = 18, OpSubrs = 19;
    internal const int OpCharstringType = 1206, OpRos = 1230, OpFdArray = 1236, OpFdSelect = 1237;

    private int _topIndexStart;

    internal required byte[] Data { get; init; }
    internal required CffPositionedDict Top { get; init; }

    /// <summary>The FDArray of a CID-keyed program: each has a Private DICT of its own.</summary>
    internal required IReadOnlyList<CffPositionedDict> FontDicts { get; init; }

    internal required IReadOnlyList<(int Offset, int Length)> Strings { get; init; }
    internal required int StringIndexStart { get; init; }
    internal required IReadOnlyList<(int Offset, int Length)> GlobalSubrs { get; init; }
    internal required int GlobalSubrsStart { get; init; }
    internal required int GlobalSubrsEnd { get; init; }
    internal required IReadOnlyList<(int Offset, int Length)> CharStrings { get; init; }
    internal required int CharStringsStart { get; init; }
    internal required int CharStringsEnd { get; init; }

    /// <summary>The charset of a CID-keyed program; null for a name-keyed one.</summary>
    internal required int[]? GidToCid { get; init; }

    /// <summary>Null when it is not a CFF version 1 program with one font.</summary>
    /// <exception cref="Exception">One that <see cref="IsUnreadable"/> names: the program is damaged.</exception>
    internal static CffProgram? Read(byte[] data)
    {
        if (data.Length < 4 || data[0] != 1) return null;
        var names = ReadIndex(data, data[2], out var topIndexStart);
        var tops = ReadIndex(data, topIndexStart, out var stringStart);
        if (names.Count != 1 || tops.Count != 1) return null;
        var strings = ReadIndex(data, stringStart, out var globalStart);
        var globals = ReadIndex(data, globalStart, out var globalEnd);
        var top = new CffPositionedDict(data, tops[0].Offset, tops[0].Offset + tops[0].Length);
        if (top.First(OpCharStrings) is not { Value: var charStringsStart }) return null;
        var charStrings = ReadIndex(data, charStringsStart, out var charStringsEnd);
        var fontDicts = top.First(OpFdArray) is { } fdArray
            ? ReadIndex(data, fdArray.Value, out _).Select(f => new CffPositionedDict(data, f.Offset, f.Offset + f.Length)).ToList()
            : [];

        return new CffProgram
        {
            Data = data,
            Top = top,
            FontDicts = fontDicts,
            _topIndexStart = topIndexStart,
            Strings = strings,
            StringIndexStart = stringStart,
            GlobalSubrs = globals,
            GlobalSubrsStart = globalStart,
            GlobalSubrsEnd = globalEnd,
            CharStrings = charStrings,
            CharStringsStart = charStringsStart,
            CharStringsEnd = charStringsEnd,
            GidToCid = top.Has(OpRos) ? ReadCharset(data, top.First(OpCharset)?.Value ?? 0, charStrings.Count) : null,
        };
    }

    /// <summary>What reading a damaged program ends in.</summary>
    internal static bool IsUnreadable(Exception ex) =>
        ex is IndexOutOfRangeException or ArgumentException or InvalidOperationException;

    internal ReadOnlySpan<byte> CharString(int gid) => Data.AsSpan(CharStrings[gid].Offset, CharStrings[gid].Length);

    internal byte[] Bytes((int Offset, int Length) item) => Data.AsSpan(item.Offset, item.Length).ToArray();

    /// <summary>Whether the program has exactly these charstrings.</summary>
    internal bool HasCharStrings(IReadOnlyList<byte[]> expected)
    {
        if (CharStrings.Count != expected.Count) return false;
        for (var gid = 0; gid < expected.Count; gid++)
            if (!CharString(gid).SequenceEqual(expected[gid])) return false;
        return true;
    }

    /// <summary>Whether both programs have the same Private DICTs, in the Top DICT and in each font dictionary.</summary>
    internal bool HasPrivateDictsOf(CffProgram other) =>
        FontDicts.Count == other.FontDicts.Count
        && FontDicts.Prepend(Top).Zip(other.FontDicts.Prepend(other.Top)).All(pair =>
            PrivateBytes(pair.First).SequenceEqual(other.PrivateBytes(pair.Second)));

    private ReadOnlySpan<byte> PrivateBytes(CffPositionedDict dict) =>
        dict.Private is { } p ? Data.AsSpan(p.Offset.Value, p.Size.Value) : [];

    /// <summary>The font dictionary each glyph uses; all 0 without an FDArray.</summary>
    internal int[] FontDictOfGlyphs()
    {
        if (FontDicts.Count == 0) return new int[CharStrings.Count];
        if (Top.First(OpFdSelect) is not { } select)
            throw new FontEditRefusedException("its CID-keyed CFF program has no FDSelect");
        return ReadFdSelect(Data, select.Value, CharStrings.Count, out _);
    }

    /// <summary>The DICTs whose Private DICT holds local subroutines: the font dictionaries, or the Top DICT without any.</summary>
    internal IReadOnlyList<CffPositionedDict> SubroutineOwners => FontDicts.Count > 0 ? FontDicts : [Top];

    /// <summary>
    /// Where the local Subrs INDEX of a DICT's Private DICT is, from the start of the font; null without one.
    /// </summary>
    internal int? LocalSubrsStart(CffPositionedDict dict)
    {
        if (dict.Private is not { } p) return null;
        int offset = p.Offset.Value, size = p.Size.Value;
        if (offset < 0 || size < 0 || offset + size > Data.Length)
            throw new InvalidOperationException("Private DICT out of range");
        return new CffPositionedDict(Data, offset, offset + size).First(OpSubrs) is { } subrs ? offset + subrs.Value : null;
    }

    /// <summary>As <see cref="LocalSubrsStart"/>, but refused where the INDEX does not follow straight after the Private DICT.</summary>
    internal int? AdjacentLocalSubrsStart(CffPositionedDict dict)
    {
        if (LocalSubrsStart(dict) is not { } start) return null;
        if (dict.Private is { } p && start != p.Offset.Value + p.Size.Value)
            throw new FontEditRefusedException("its CFF local Subrs INDEX does not follow its Private DICT");
        return start;
    }

    // ---- writing -----------------------------------------------------------------

    /// <summary>
    /// The program with new bytes in the place of whole INDEXes, and every offset to something behind them moved.
    /// Only an offset stored in five bytes can take another value.
    /// </summary>
    /// <param name="what">What is replaced, for a refusal: "the CharStrings".</param>
    /// <param name="refuseInside">
    /// Refuse when an offset points inside a replaced INDEX, as only a damaged font's can. Otherwise it keeps its value.
    /// </param>
    internal byte[] Replace(IEnumerable<(int Start, int End, byte[] With)> replacements, string what, bool refuseInside)
    {
        var sorted = replacements.OrderBy(r => r.Start).ToList();
        var output = new List<byte>(Data.Length);
        var copied = 0;
        foreach (var (start, end, with) in sorted)
        {
            if (start < copied) throw new FontEditRefusedException("its CFF subroutine INDEXes overlap");
            output.AddRange(Data.AsSpan(copied, start - copied));
            output.AddRange(with);
            copied = end;
        }
        output.AddRange(Data.AsSpan(copied));
        var result = output.ToArray();

        int Moved(int position)
        {
            var by = 0;
            foreach (var (start, end, with) in sorted)
            {
                if (position >= end) by += with.Length - (end - start);
                else if (position > start)
                    return refuseInside ? throw new FontEditRefusedException($"a CFF offset pointed inside {what}") : position;
            }
            return position + by;
        }
        foreach (var offset in Offsets())
        {
            var value = Moved(offset.Value);
            if (value == offset.Value) continue;
            if (offset.Length != 5)
                throw new FontEditRefusedException($"a CFF offset after {what} would move but is not encoded in five bytes");
            CffPositionedDict.FiveByteInteger(value).CopyTo(result, Moved(offset.Position));
        }
        return result;
    }

    /// <summary>Whether every offset is stored in five bytes, so that it can take any other value.</summary>
    internal bool OffsetsCanMove => Offsets().All(offset => offset.Length == 5);

    /// <summary>Every operand that is an offset from the start of the font. The values 0 and 1 name predefined tables.</summary>
    private IEnumerable<CffPositionedDict.Operand> Offsets() =>
        new[] { OpCharset, OpEncoding, OpCharStrings, OpFdArray, OpFdSelect }.Select(Top.First)
            .Concat(FontDicts.Prepend(Top).Select(dict => dict.Private?.Offset))
            .OfType<CffPositionedDict.Operand>().Where(offset => offset.Value > 1);

    /// <summary>
    /// The program written again in one fixed order: header, Name INDEX, Top DICT, String and Global Subr INDEXes,
    /// <paramref name="tables"/>, FDArray, Private DICTs with their local subroutines. What a table replaces is left
    /// out; everything else is copied.
    /// </summary>
    /// <param name="stringIndex">The String INDEX.</param>
    /// <param name="tables">Each with the Top DICT operator that gives its offset.</param>
    internal byte[] WriteOut(byte[] stringIndex, IReadOnlyList<(int Operator, byte[] Bytes)> tables)
    {
        var topPrivate = PrivateBlock(Top);
        var fontPrivates = FontDicts.Select(PrivateBlock).ToList();
        byte[] TopIndex(Dictionary<int, int> offsets, int privateOffset) =>
            BuildIndex([Top.Encode(offsets, topPrivate is { } p ? (p.Size, privateOffset) : null)]);
        byte[] FdArray(IReadOnlyList<int> privateOffsets) => FontDicts.Count == 0 ? [] : BuildIndex(FontDicts.Select((dict, i) =>
            dict.Encode(null, fontPrivates[i] is { } p ? (p.Size, privateOffsets[i]) : null)).ToList());

        // Offsets are five bytes wide, so the DICTs have their final size before the values are known.
        var offsets = tables.ToDictionary(table => table.Operator, _ => 0);
        if (FontDicts.Count > 0) offsets[OpFdArray] = 0;
        var fontPrivateOffsets = new int[FontDicts.Count];

        var before = Data[.._topIndexStart];
        var globalSubrs = Data[GlobalSubrsStart..GlobalSubrsEnd];
        var at = before.Length + TopIndex(offsets, 0).Length + stringIndex.Length + globalSubrs.Length;
        foreach (var (op, bytes) in tables)
        {
            offsets[op] = at;
            at += bytes.Length;
        }
        if (FontDicts.Count > 0)
        {
            offsets[OpFdArray] = at;
            at += FdArray(fontPrivateOffsets).Length;
        }
        var topPrivateOffset = at;
        at += topPrivate?.Block.Length ?? 0;
        for (var i = 0; i < fontPrivates.Count; i++)
        {
            fontPrivateOffsets[i] = at;
            at += fontPrivates[i]?.Block.Length ?? 0;
        }

        byte[][] parts =
        [
            before, TopIndex(offsets, topPrivateOffset), stringIndex, globalSubrs, .. tables.Select(table => table.Bytes),
            FdArray(fontPrivateOffsets), topPrivate?.Block ?? [], .. fontPrivates.Select(p => p?.Block ?? []),
        ];
        var result = parts.SelectMany(part => part).ToArray();
        return result.Length == at ? result : throw new FontEditRefusedException("its CFF program was laid out inconsistently");
    }

    /// <summary>
    /// A DICT's Private DICT bytes and the local Subrs INDEX straight after them, copied as one block so the Subrs
    /// offset (relative to the Private DICT) stays right. Null when the DICT has no Private; a Subrs INDEX
    /// anywhere else is refused rather than copied with what lies between.
    /// </summary>
    private (int Size, byte[] Block)? PrivateBlock(CffPositionedDict dict)
    {
        if (dict.Private is not { } p) return null;
        int offset = p.Offset.Value, end = offset + p.Size.Value;
        if (AdjacentLocalSubrsStart(dict) is { } subrs)
            ReadIndex(Data, subrs, out end);
        return (p.Size.Value, Data[offset..end]);
    }

    // ---- the tables --------------------------------------------------------------

    internal static int[] ReadCharset(byte[] d, int offset, int glyphs)
    {
        var map = new int[glyphs];
        if (offset <= 2)
        {
            // Predefined charsets are for name-keyed fonts; a CID font needs its own.
            throw new InvalidOperationException("CID-keyed CFF without a charset");
        }
        var format = d[offset];
        var p = offset + 1;
        var gid = 1;
        switch (format)
        {
            case 0:
                for (; gid < glyphs; gid++, p += 2) map[gid] = (d[p] << 8) | d[p + 1];
                break;
            case 1:
            case 2:
                while (gid < glyphs)
                {
                    var first = (d[p] << 8) | d[p + 1];
                    var left = format == 1 ? d[p + 2] : (d[p + 2] << 8) | d[p + 3];
                    p += format == 1 ? 3 : 4;
                    for (var k = 0; k <= left && gid < glyphs; k++) map[gid++] = first + k;
                }
                break;
            default:
                throw new InvalidOperationException($"CFF charset format {format}");
        }
        return map;
    }

    /// <summary>The charset for glyphs 1.. in format 0 (one CID each) or 1 (ranges of up to 256).</summary>
    internal static byte[] WriteCharset(int[] cids, int format)
    {
        var output = new List<byte> { (byte)format };
        if (format == 0)
        {
            for (var g = 1; g < cids.Length; g++) { output.Add((byte)(cids[g] >> 8)); output.Add((byte)cids[g]); }
            return output.ToArray();
        }
        for (var g = 1; g < cids.Length;)
        {
            var first = cids[g];
            var left = 0;
            while (g + left + 1 < cids.Length && cids[g + left + 1] == first + left + 1 && left < 0xFF) left++;
            output.Add((byte)(first >> 8));
            output.Add((byte)first);
            output.Add((byte)left);
            g += left + 1;
        }
        return output.ToArray();
    }

    /// <summary>The FD index of each glyph from an FDSelect in format 0 or 3.</summary>
    internal static int[] ReadFdSelect(byte[] d, int offset, int glyphs, out int format)
    {
        format = d[offset];
        var fds = new int[glyphs];
        if (format == 0)
        {
            for (var g = 0; g < glyphs; g++) fds[g] = d[offset + 1 + g];
            return fds;
        }
        if (format != 3) throw new InvalidOperationException($"CFF FDSelect format {format}");
        var ranges = (d[offset + 1] << 8) | d[offset + 2];
        var p = offset + 3;
        for (var r = 0; r < ranges; r++, p += 3)
        {
            var first = (d[p] << 8) | d[p + 1];
            var next = (d[p + 3] << 8) | d[p + 4]; // the next range's first, or the sentinel
            if (first > next || next > glyphs) throw new InvalidOperationException("CFF FDSelect ranges");
            for (var g = first; g < next; g++) fds[g] = d[p + 2];
        }
        if (((d[p] << 8) | d[p + 1]) != glyphs) throw new InvalidOperationException("CFF FDSelect sentinel");
        return fds;
    }

    /// <summary>An FDSelect in format 0 (one FD per glyph) or 3 (a range per run of glyphs with the same FD, then the sentinel).</summary>
    internal static byte[] WriteFdSelect(int[] fds, int format)
    {
        if (format == 0) return new[] { (byte)0 }.Concat(fds.Select(f => (byte)f)).ToArray();
        var ranges = new List<(int First, int Fd)>();
        for (var g = 0; g < fds.Length; g++)
            if (g == 0 || fds[g] != fds[g - 1]) ranges.Add((g, fds[g]));
        var output = new List<byte> { 3, (byte)(ranges.Count >> 8), (byte)ranges.Count };
        foreach (var (first, fd) in ranges) { output.Add((byte)(first >> 8)); output.Add((byte)first); output.Add((byte)fd); }
        output.Add((byte)(fds.Length >> 8));
        output.Add((byte)fds.Length);
        return output.ToArray();
    }

    internal static List<(int Offset, int Length)> ReadIndex(byte[] d, int pos, out int end)
    {
        var count = (d[pos] << 8) | d[pos + 1];
        var items = new List<(int, int)>(count);
        if (count == 0) { end = pos + 2; return items; }
        int offSize = d[pos + 2];
        if (offSize is < 1 or > 4) throw new InvalidOperationException("CFF INDEX offSize");
        int Off(int i)
        {
            var v = 0;
            for (var k = 0; k < offSize; k++) v = (v << 8) | d[pos + 3 + i * offSize + k];
            return v;
        }
        var dataStart = pos + 3 + (count + 1) * offSize - 1;
        for (var i = 0; i < count; i++)
        {
            int a = Off(i), b = Off(i + 1);
            if (b < a || dataStart + b > d.Length) throw new InvalidOperationException("CFF INDEX offsets");
            items.Add((dataStart + a, b - a));
        }
        end = dataStart + Off(count);
        return items;
    }

    internal static byte[] BuildIndex(IReadOnlyList<byte[]> items, int minOffSize = 1)
    {
        if (items.Count == 0) return [0, 0];   // only its count (§5)
        long total = 1;
        foreach (var item in items) total += item.Length;
        var offSize = Math.Max(minOffSize, total <= 0xFF ? 1 : total <= 0xFFFF ? 2 : total <= 0xFFFFFF ? 3 : 4);
        var output = new byte[3 + (items.Count + 1) * offSize + (total - 1)];
        output[0] = (byte)(items.Count >> 8);
        output[1] = (byte)items.Count;
        output[2] = (byte)offSize;
        var off = 1;
        var dataPos = 3 + (items.Count + 1) * offSize;
        for (var i = 0; i <= items.Count; i++)
        {
            for (var k = 0; k < offSize; k++)
                output[3 + i * offSize + k] = (byte)(off >> (8 * (offSize - 1 - k)));
            if (i == items.Count) break;
            Array.Copy(items[i], 0, output, dataPos, items[i].Length);
            dataPos += items[i].Length;
            off += items[i].Length;
        }
        return output;
    }
}
