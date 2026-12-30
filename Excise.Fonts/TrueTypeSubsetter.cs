using Excise.Objects;

namespace Excise.Fonts;

/// <summary>
/// Produces a subset of a TrueType-outline font that keeps only the glyph
/// outlines actually used, while preserving glyph ids ("retain-gid" subsetting).
/// Because GIDs are unchanged, the font still works with Identity-H encoding and
/// an Identity CIDToGIDMap — no cmap/encoding rewrite needed. The big <c>glyf</c>
/// table (usually the bulk of a font) shrinks to the used outlines; other tables
/// are copied verbatim.
///
/// <para>Composite glyphs pull in their component glyphs automatically.</para>
/// </summary>
internal static class TrueTypeSubsetter
{
    /// <summary>
    /// Return a new sfnt containing only <paramref name="usedGids"/> (plus glyph 0
    /// and any composite components). Falls back to the original bytes if the font
    /// has no <c>glyf</c>/<c>loca</c> (e.g. CFF) or anything looks off.
    /// </summary>
    /// <param name="keepCharacterMap">For a simple font, whose codes find their glyphs through the cmap.</param>
    public static byte[] Subset(byte[] data, IReadOnlySet<int> usedGids, bool keepCharacterMap = false)
    {
        try
        {
            return SubsetCore(data, usedGids, keepCharacterMap);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return data; // never break embedding because subsetting failed
        }
    }

    private static byte[] SubsetCore(byte[] data, IReadOnlySet<int> usedGids, bool keepCharacterMap)
    {
        var tables = SfntTables.Read(data);
        if (tables.IsDamaged || tables.Find("glyf") is not { } glyfTable || tables.Find("loca") is not { } loca ||
            tables.Find("head") is not { } head || tables.Find("maxp") is not { } maxp)
            return data;

        short indexToLocFormat = S16(data, head.Offset + 50);
        int numGlyphs = U16(data, maxp.Offset + 4);

        // Read the original loca table → glyph data offsets within glyf.
        int[] locaOffsets = new int[numGlyphs + 1];
        for (int i = 0; i <= numGlyphs; i++)
            locaOffsets[i] = indexToLocFormat == 0 ? U16(data, loca.Offset + i * 2) * 2
                                                   : (int)U32(data, loca.Offset + i * 4);

        int glyfBase = glyfTable.Offset;

        // Closure: include used gids + glyph 0 + every component of a composite.
        var keep = new HashSet<int> { 0 };
        var queue = new Queue<int>();
        foreach (var g in usedGids) if (g >= 0 && g < numGlyphs && keep.Add(g)) queue.Enqueue(g);
        if (keep.Add(0)) queue.Enqueue(0);
        while (queue.Count > 0)
        {
            int g = queue.Dequeue();
            int start = locaOffsets[g], end = locaOffsets[g + 1];
            if (end <= start) continue;                       // empty glyph
            foreach (int comp in TrueTypeGlyphData.Parts(data, glyfBase + start, end - start))
                if (comp >= 0 && comp < numGlyphs && keep.Add(comp)) queue.Enqueue(comp);
        }

        // Build the new glyf (kept outlines, 2-byte aligned) + long-format loca.
        using var glyf = new MemoryStream();
        var newLoca = new int[numGlyphs + 1];
        for (int g = 0; g < numGlyphs; g++)
        {
            newLoca[g] = (int)glyf.Length;
            if (keep.Contains(g))
            {
                int start = locaOffsets[g], end = locaOffsets[g + 1];
                int len = end - start;
                if (len > 0) glyf.Write(data, glyfBase + start, len);
                while (glyf.Length % 2 != 0) glyf.WriteByte(0);   // pad to even
            }
        }
        newLoca[numGlyphs] = (int)glyf.Length;
        byte[] newGlyf = glyf.ToArray();

        byte[] newLocaBytes = new byte[(numGlyphs + 1) * 4];     // long format
        for (int i = 0; i <= numGlyphs; i++) WriteU32(newLocaBytes, i * 4, (uint)newLoca[i]);

        // Assemble a fresh sfnt with only the tables a FontFile2 CID font needs.
        // cmap/GSUB/GPOS/GDEF/kern/name/post/OS2 are unnecessary under Identity-H
        // + Identity CIDToGIDMap (the PDF addresses glyphs by GID directly), so
        // dropping them shrinks the subset dramatically.
        var keepTables = new[] { "head", "hhea", "hmtx", "maxp", "cvt ", "fpgm", "prep", "glyf", "loca", "cmap" };
        var outTables = new Dictionary<string, byte[]>();
        foreach (var tag in keepTables)
        {
            if (tag is "glyf" or "loca") continue;            // substituted below
            if (tag == "cmap" && !keepCharacterMap) continue;
            if (tables.Find(tag) is not { } t) continue; // optional (cvt/fpgm/prep)
            outTables[tag] = tables.Bytes(t).ToArray();
        }
        outTables["glyf"] = newGlyf;
        outTables["loca"] = newLocaBytes;
        // head.indexToLocFormat = 1 (long). head is at outTables["head"], offset 50.
        WriteS16(outTables["head"], 50, 1);

        return SfntWriter.Write(SfntWriter.TrueType, outTables);
    }

    private static ushort U16(byte[] d, int o) => (ushort)((d[o] << 8) | d[o + 1]);
    private static short S16(byte[] d, int o) => (short)U16(d, o);
    private static uint U32(byte[] d, int o) => (uint)((d[o] << 24) | (d[o + 1] << 16) | (d[o + 2] << 8) | d[o + 3]);
    private static void WriteS16(byte[] d, int o, short v) { d[o] = (byte)(v >> 8); d[o + 1] = (byte)v; }
    private static void WriteU32(byte[] d, int o, uint v) { d[o] = (byte)(v >> 24); d[o + 1] = (byte)(v >> 16); d[o + 2] = (byte)(v >> 8); d[o + 3] = (byte)v; }
}
