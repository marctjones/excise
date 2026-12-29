using System.Buffers.Binary;
using System.Text;
using Excise.Core.Fonts;
using Excise.Core.Text;

namespace Excise.Rendering.Fonts;

/// <summary>
/// Byte code → glyph id for an embedded TrueType program with no <c>cmap</c>
/// table (#2177). With no <c>cmap</c> the font backend maps no character to a
/// glyph, so every code draws <c>.notdef</c>. ISO 32000-2 §9.6.5.4 falls back to
/// the glyph names: the code's name under the font's encoding is looked up in
/// the program's <c>post</c> table, as mutool, Poppler, Ghostscript, PDFBox
/// and PDFium do (pdf.js TrueType_without_cmap.pdf).
///
/// Reads the program's tables itself rather than through
/// <see cref="TrueTypeFontFile"/>, which requires a <c>cmap</c> and is shared
/// with text extraction; what extraction reads is unchanged.
/// </summary>
internal static class CmaplessTrueTypeGlyphMap
{
    /// <summary>
    /// The 256-entry map, or null when the program has a <c>cmap</c>, is not
    /// a TrueType program, has no usable <c>post</c> names, or no code
    /// resolves. Codes whose name the program lacks map to 0.
    /// </summary>
    public static ushort[]? TryBuild(byte[] font, string?[] codeToGlyphName)
    {
        try
        {
            var tables = SfntTables.Read(font);
            if (tables.Find("cmap") is { IsCut: false } || !tables.Contains("glyf")) return null;
            if (tables.Find("maxp") is not { Length: >= 6 } maxp || tables.Find("post") is not { } post) return null;

            var numGlyphs = BinaryPrimitives.ReadUInt16BigEndian(tables.Bytes(maxp)[4..]);
            var nameToGid = ReadPostNames(font, post.Offset, post.Length, numGlyphs);
            if (nameToGid.Count == 0) return null;

            var map = new ushort[256];
            var mapped = 0;
            for (int code = 0; code < map.Length && code < codeToGlyphName.Length; code++)
            {
                var name = codeToGlyphName[code];
                if (name != null && nameToGid.TryGetValue(name, out var gid) && gid != 0)
                {
                    map[code] = gid;
                    mapped++;
                }
            }

            return mapped > 0 ? map : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException)
        {
            return null; // Untrusted input: a malformed table means no map.
        }
    }

    private static Dictionary<string, ushort> ReadPostNames(byte[] font, int offset, int length, int numGlyphs)
    {
        var names = new Dictionary<string, ushort>(StringComparer.Ordinal);
        if (length < 34) return names;

        void Add(string name, int gid)
        {
            if (gid <= ushort.MaxValue) names.TryAdd(name, (ushort)gid);
        }

        var version = BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(offset, 4));
        if (version == 0x00010000)
        {
            // 1.0: the 258 standard Macintosh names, in glyph order.
            for (int gid = 0; gid < numGlyphs && gid < 258; gid++)
                if (StandardMacGlyphOrder.TryGetName(gid, out var name)) Add(name, gid);
            return names;
        }

        if (version != 0x00020000) return names; // 2.5 and 3.0 carry no names

        var count = Math.Min((int)BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(offset + 32, 2)), numGlyphs);
        var p = offset + 34;
        var end = offset + length;
        if (p + count * 2 > end) return names;
        var indices = new int[count];
        for (int i = 0; i < count; i++, p += 2)
            indices[i] = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(p, 2));

        // Pascal strings for the indices from 258 up follow the index array.
        var custom = new List<string>();
        while (p < end)
        {
            int len = font[p++];
            if (p + len > end) break;
            custom.Add(Encoding.ASCII.GetString(font, p, len));
            p += len;
        }

        for (int gid = 0; gid < count; gid++)
        {
            var index = indices[gid];
            if (index < 258)
            {
                if (StandardMacGlyphOrder.TryGetName(index, out var name)) Add(name, gid);
            }
            else if (index - 258 < custom.Count)
            {
                Add(custom[index - 258], gid);
            }
        }

        return names;
    }
}
