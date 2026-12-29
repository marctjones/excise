using System.Buffers.Binary;
using Excise.Core.Fonts;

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
        var tables = SfntTables.Read(font);
        if (tables.IsDamaged) return null;
        if (tables.Find("head") is not { Length: >= 54 } head || tables.Find("maxp") is not { Length: >= 6 } maxp
            || tables.Find("loca") is not { } locaTable || tables.Find("glyf") is not { } glyfTable)
            return null;

        var numGlyphs = ReadU16(font, maxp.Offset + 4);
        var longFormat = ReadU16(font, head.Offset + 50) != 0;
        var entrySize = longFormat ? 4 : 2;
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

        var newHead = tables.Bytes(head).ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(newHead.AsSpan(50), 1);   // indexToLocFormat: long

        return SfntWriter.Rewrite(font, [.. tables.All.Select(t => KeyValuePair.Create(t.Tag, t.Tag switch
        {
            "glyf" => newGlyf.ToArray(),
            "loca" => newLoca,
            "head" => newHead,
            _ => tables.Bytes(t).ToArray(),
        }))]);
    }

    private static int ReadU16(byte[] data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset, 2));
}
