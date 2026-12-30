using System.Buffers.Binary;

namespace Excise.Core.Fonts;

/// <summary>
/// Writes a small TrueType program again with its glyphs in another order, without those nothing draws. Only for a
/// program whose glyphs are found by number or by the codes of a symbol font.
/// </summary>
internal static class SfntRenumberer
{
    /// <summary>
    /// What a PDF reader uses. The other tables speak of glyphs by their old numbers, and serve layout and bitmaps.
    /// </summary>
    private static readonly string[] Copied = ["OS/2", "cvt ", "fpgm", "gasp", "head", "name", "prep"];

    private static readonly string[] Needed = ["head", "hhea", "hmtx", "loca", "glyf"];

    private const int MaxCode = 255;

    /// <summary>How many glyph numbers the program has; null when it is not a whole TrueType program.</summary>
    public static int? GlyphCount(byte[] font)
    {
        var tables = SfntTables.Read(font);
        return SfntTables.IsTrueType(tables.Version) && !tables.IsDamaged && tables.Find("maxp") is { Length: >= 6 } maxp
            && Needed.All(tables.Contains) ? U16(font, maxp.Offset + 4) : null;
    }

    /// <summary>The glyph of each code; null when the character map is not one of a symbol font, or it is ambiguous.</summary>
    public static Dictionary<int, int>? SymbolCodes(byte[] font)
    {
        if (SfntTables.Read(font).Copy("cmap") is not { } cmap) return null;
        var codes = new Dictionary<int, int>();
        for (var i = 0; i < U16(cmap, 2); i++)
        {
            if ((U16(cmap, 4 + 8 * i), U16(cmap, 6 + 8 * i)) is not ((1, 0) or (3, 0))) return null;
            foreach (var (key, glyph) in TrueTypeFontFile.ReadCmapSubtable(cmap, (int)BinaryPrimitives.ReadUInt32BigEndian(cmap.AsSpan(8 + 8 * i))))
            {
                var code = key >> 8 == 0xF0 ? key & 0xFF : key;
                if (code > MaxCode || !codes.TryAdd(code, glyph) && codes[code] != glyph) return null;
            }
        }
        return codes;
    }

    /// <summary>A glyph's outline as it is stored, for putting glyphs in an order that does not depend on their numbers.</summary>
    public static byte[] Outline(byte[] font, int glyph)
    {
        var (start, length) = Place(font, SfntTables.Read(font), glyph);
        return font[start..(start + length)];
    }

    /// <summary>
    /// The program with the glyphs <paramref name="drawn"/> as numbers 1, 2 and so on. Glyphs that only these are put
    /// together from follow them.
    /// </summary>
    /// <param name="codes">For a symbol font: which place in <paramref name="drawn"/> each code draws.</param>
    public static byte[] Renumber(byte[] font, IReadOnlyList<int> drawn, IReadOnlyDictionary<int, int>? codes)
    {
        var tables = SfntTables.Read(font);
        List<int> order = [0, .. drawn];
        var numbers = order.Select((old, number) => (old, number)).ToDictionary(g => g.old, g => g.number);
        var glyf = new List<byte>();
        var loca = new List<int>();
        for (var i = 0; i < order.Count; i++)   // grows by the parts
        {
            loca.Add(glyf.Count);
            var (start, length) = Place(font, tables, order[i]);
            var outline = font[start..(start + length)];
            foreach (var (at, part) in TrueTypeGlyphData.PartPlaces(outline, 0, length))
            {
                if (!numbers.TryGetValue(part, out var number))
                {
                    numbers[part] = number = order.Count;
                    order.Add(part);
                }
                BinaryPrimitives.WriteUInt16BigEndian(outline.AsSpan(at), (ushort)number);
            }
            glyf.AddRange(outline);
            while (glyf.Count % 4 != 0) glyf.Add(0);
        }
        loca.Add(glyf.Count);

        var output = Copied.Where(tables.Contains).ToDictionary(tag => tag, tag => tables.Copy(tag) ?? [], StringComparer.Ordinal);
        output["glyf"] = [.. glyf];
        output["loca"] = new byte[4 * loca.Count];
        for (var i = 0; i < loca.Count; i++) BinaryPrimitives.WriteUInt32BigEndian(output["loca"].AsSpan(4 * i), (uint)loca[i]);
        WriteBounds(output["head"], output["glyf"], loca);
        BinaryPrimitives.WriteInt16BigEndian(output["head"].AsSpan(50), 1);   // long offsets
        output["maxp"] = WithCount(tables, "maxp", 4, order.Count);
        output["hhea"] = WithCount(tables, "hhea", 34, order.Count);
        output["hmtx"] = Metrics(tables, "hhea", "hmtx", order);
        if (tables.Contains("vhea") && tables.Contains("vmtx"))
        {
            output["vhea"] = WithCount(tables, "vhea", 34, order.Count);
            output["vmtx"] = Metrics(tables, "vhea", "vmtx", order);
        }
        if (tables.Find("post") is { Length: >= 32 } post)
        {
            output["post"] = tables.Bytes(post)[..32].ToArray();
            BinaryPrimitives.WriteUInt32BigEndian(output["post"], 0x00030000);   // no names
        }
        if (codes != null) output["cmap"] = SymbolMap(codes);
        return SfntWriter.Write(tables.Version, output);
    }

    private static (int Start, int Length) Place(byte[] font, SfntTables tables, int glyph)
    {
        var (loca, glyf) = (tables.Find("loca")!.Value, tables.Find("glyf")!.Value);
        var isLong = U16(font, tables.Find("head")!.Value.Offset + 50) == 1;
        var (from, to) = (At(glyph), At(glyph + 1));
        if (to < from || to > glyf.Length) throw new InvalidOperationException("a glyph lies outside the outlines");
        return (glyf.Offset + from, to - from);

        int At(int index) => isLong
            ? checked((int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(loca.Offset + 4 * index)))
            : 2 * U16(font, loca.Offset + 2 * index);
    }

    /// <summary>The box around all glyphs, which some programs take from the letters of the document.</summary>
    private static void WriteBounds(byte[] head, byte[] glyf, List<int> loca)
    {
        var boxes = loca.Where(at => at + 10 <= glyf.Length).Distinct()
            .Select(at => Enumerable.Range(1, 4).Select(i => BinaryPrimitives.ReadInt16BigEndian(glyf.AsSpan(at + 2 * i))).ToArray()).ToList();
        for (var i = 0; i < 4 && boxes.Count > 0; i++)
            BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(36 + 2 * i), i < 2 ? boxes.Min(b => b[i]) : boxes.Max(b => b[i]));
    }

    private static byte[] WithCount(SfntTables tables, string tag, int at, int count)
    {
        var table = tables.Copy(tag)!;
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(at), checked((ushort)count));
        return table;
    }

    private static byte[] Metrics(SfntTables tables, string header, string tag, List<int> order)
    {
        var old = tables.Copy(tag)!;
        var full = U16(tables.Copy(header)!, 34);   // the glyphs after these have only a bearing, and the last advance
        var output = new byte[4 * order.Count];
        for (var i = 0; i < order.Count; i++)
        {
            var glyph = order[i];
            old.AsSpan(4 * Math.Min(glyph, full - 1), 2).CopyTo(output.AsSpan(4 * i));
            var bearing = glyph < full ? 4 * glyph + 2 : 4 * full + 2 * (glyph - full);
            if (bearing + 2 <= old.Length) old.AsSpan(bearing, 2).CopyTo(output.AsSpan(4 * i + 2));
        }
        return output;
    }

    /// <summary>One table of 256 bytes for the codes, which every reader of symbol fonts looks at.</summary>
    private static byte[] SymbolMap(IReadOnlyDictionary<int, int> codes)
    {
        const int header = 12, length = 262;
        var map = new byte[header + length];
        BinaryPrimitives.WriteUInt16BigEndian(map.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(map.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32BigEndian(map.AsSpan(8), header);
        BinaryPrimitives.WriteUInt16BigEndian(map.AsSpan(header + 2), length);
        foreach (var (code, glyph) in codes) map[header + 6 + code] = checked((byte)glyph);
        return map;
    }

    private static int U16(byte[] data, int at) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
}
