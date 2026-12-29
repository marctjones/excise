using System.Buffers.Binary;
using Excise.Core.Fonts;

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
            var nameToGid = new Dictionary<string, ushort>(StringComparer.Ordinal);
            foreach (var (gid, name) in TrueTypeGlyphData.ReadNames(tables.Bytes(post), numGlyphs))
                nameToGid.TryAdd(name, (ushort)gid);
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
}
