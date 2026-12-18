using System.Buffers.Binary;

namespace Excise.Rendering.Fonts;

/// <summary>
/// Rewrites a TrueType program whose <c>loca</c> offsets are not in glyph
/// order, so the font backend can find every outline (#2179).
///
/// A <c>loca</c> entry gives where glyph <c>i</c> starts in <c>glyf</c>, and the
/// spec takes <c>loca[i+1]</c> as where it ends. Some producers write the glyph
/// data in another order (pdf.js issue11131: ArialUnicodeMS subset, 0x0d at
/// 8412 but 0x0e at 6946), so <c>loca[i+1] &lt; loca[i]</c> and the macOS
/// backend reads those glyphs as empty: the advances stay right and the
/// letters vanish. FreeType-based references and pdf.js take each glyph's end
/// as the next offset in sorted order instead. This does the same, then writes
/// <c>glyf</c> in glyph order with a long-format <c>loca</c>, which every
/// backend reads.
///
/// A <c>loca</c> that points past the end of <c>glyf</c> (pdf.js issue4398:
/// the last glyph ends 2 bytes beyond it) is rewritten the same way, with
/// FreeType's bounds: the last glyph is clamped to <c>glyf</c>, any other
/// glyph that crosses the end is empty (#2235). The macOS backend otherwise
/// rejects the glyph, and a composite built from it draws nothing.
///
/// Returns null, leaving the program byte-identical, for a well-formed
/// <c>loca</c>, a non-TrueType program or anything it cannot parse.
/// </summary>
internal static class TrueTypeLocaRepair
{
    public static byte[]? TryRepair(byte[] font)
    {
        try
        {
            return Repair(font);
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            // Untrusted input: a directory that lies about its tables leaves
            // the program as it was.
            return null;
        }
    }

    private static byte[]? Repair(byte[] font)
    {
        if (font.Length < 12) return null;
        var numTables = ReadU16(font, 4);
        if (numTables == 0 || 12 + numTables * 16 > font.Length) return null;

        var tables = new List<(uint Tag, int Offset, int Length)>(numTables);
        for (int i = 0; i < numTables; i++)
        {
            var rec = 12 + i * 16;
            var tag = BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(rec, 4));
            var offset = BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(rec + 8, 4));
            var length = BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(rec + 12, 4));
            if (offset > (uint)font.Length || length > (uint)font.Length - offset) return null;
            tables.Add((tag, (int)offset, (int)length));
        }

        int Find(string tag)
        {
            var t = BinaryPrimitives.ReadUInt32BigEndian(System.Text.Encoding.ASCII.GetBytes(tag));
            return tables.FindIndex(x => x.Tag == t);
        }

        int head = Find("head"), maxp = Find("maxp"), loca = Find("loca"), glyf = Find("glyf");
        if (head < 0 || maxp < 0 || loca < 0 || glyf < 0) return null;
        if (tables[head].Length < 54 || tables[maxp].Length < 6) return null;

        var numGlyphs = ReadU16(font, tables[maxp].Offset + 4);
        var longFormat = ReadU16(font, tables[head].Offset + 50) != 0;
        var entrySize = longFormat ? 4 : 2;
        var locaTable = tables[loca];
        var entries = Math.Min(numGlyphs + 1, locaTable.Length / entrySize);
        if (entries < 2) return null;

        var offsets = new long[entries];
        var monotonic = true;
        for (int i = 0; i < entries; i++)
        {
            var at = locaTable.Offset + i * entrySize;
            offsets[i] = longFormat
                ? BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at, 4))
                : ReadU16(font, at) * 2L;
            if (i > 0 && offsets[i] < offsets[i - 1]) monotonic = false;
        }

        var glyfTable = tables[glyf];
        var pastGlyf = offsets.Any(o => o > glyfTable.Length);
        if (monotonic && !pastGlyf) return null;

        // Each glyph ends at the next offset in (offset, index) order: equal
        // offsets leave the lower index empty, as a monotonic loca would.
        var order = Enumerable.Range(0, entries).OrderBy(i => offsets[i]).ThenBy(i => i).ToArray();
        var ends = new long[entries];
        for (int k = 0; k < order.Length; k++)
            ends[order[k]] = k + 1 < order.Length ? offsets[order[k + 1]] : glyfTable.Length;

        var glyphCount = entries - 1;
        using var newGlyf = new MemoryStream();
        var newLoca = new byte[(glyphCount + 1) * 4];
        for (int gid = 0; gid < glyphCount; gid++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(newLoca.AsSpan(gid * 4), (uint)newGlyf.Length);
            // A glyph that starts or ends past glyf is empty, except the last
            // glyph, whose end is clamped to glyf: FreeType's
            // tt_face_get_location, which the references draw with (#2235).
            var start = offsets[gid];
            var end = ends[gid] > glyfTable.Length && gid == glyphCount - 1
                ? glyfTable.Length
                : ends[gid];
            if (start > glyfTable.Length || end > glyfTable.Length) end = start;
            if (end > start)
            {
                newGlyf.Write(font, glyfTable.Offset + (int)start, (int)(end - start));
                while (newGlyf.Length % 4 != 0) newGlyf.WriteByte(0);
            }
        }
        BinaryPrimitives.WriteUInt32BigEndian(newLoca.AsSpan(glyphCount * 4), (uint)newGlyf.Length);

        var newHead = font.AsSpan(tables[head].Offset, tables[head].Length).ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(newHead.AsSpan(50), 1);   // indexToLocFormat: long
        BinaryPrimitives.WriteUInt32BigEndian(newHead.AsSpan(8), 0);    // checkSumAdjustment

        var data = new byte[tables.Count][];
        for (int i = 0; i < tables.Count; i++)
        {
            data[i] = i == glyf ? newGlyf.ToArray()
                : i == loca ? newLoca
                : i == head ? newHead
                : font.AsSpan(tables[i].Offset, tables[i].Length).ToArray();
        }

        return WriteSfnt(font, tables.Select(t => t.Tag).ToArray(), data);
    }

    private static byte[] WriteSfnt(byte[] original, uint[] tags, byte[][] data)
    {
        var headerLength = 12 + tags.Length * 16;
        var total = (long)headerLength;
        foreach (var d in data) total += (d.Length + 3) & ~3;

        var output = new byte[total];
        original.AsSpan(0, 12).CopyTo(output); // sfnt version and search fields
        var offset = headerLength;
        for (int i = 0; i < tags.Length; i++)
        {
            var rec = 12 + i * 16;
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(rec), tags[i]);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(rec + 4), Checksum(data[i]));
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(rec + 8), (uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(rec + 12), (uint)data[i].Length);
            data[i].CopyTo(output, offset);
            offset += (data[i].Length + 3) & ~3;
        }

        return output;
    }

    private static uint Checksum(byte[] table)
    {
        uint sum = 0;
        for (int i = 0; i < table.Length; i += 4)
        {
            uint word = 0;
            for (int b = 0; b < 4; b++)
                word = (word << 8) | (i + b < table.Length ? table[i + b] : 0u);
            sum = unchecked(sum + word);
        }
        return sum;
    }

    private static int ReadU16(byte[] data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset, 2));
}
