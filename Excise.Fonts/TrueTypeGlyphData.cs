using System.Buffers.Binary;
using System.Text;

namespace Excise.Core.Fonts;

/// <summary>What the tables of a TrueType font say about single glyphs.</summary>
internal static class TrueTypeGlyphData
{
    private const int StandardNames = 258, PostHeaderLength = 32;

    /// <summary>The glyphs a combined glyph is put together from. None for any other glyph.</summary>
    public static IEnumerable<int> Parts(byte[] font, int offset, int length) =>
        PartPlaces(font, offset, length).Select(part => part.Glyph);

    /// <summary>As <see cref="Parts"/>, with where each number stands.</summary>
    public static IEnumerable<(int At, int Glyph)> PartPlaces(byte[] font, int offset, int length)
    {
        const int argumentsAreWords = 0x0001, hasScale = 0x0008, moreParts = 0x0020, hasTwoScales = 0x0040, hasMatrix = 0x0080;
        // The number of outlines, negative for a combined glyph, and the glyph's box.
        if (length < 10 || BinaryPrimitives.ReadInt16BigEndian(font.AsSpan(offset)) >= 0) yield break;
        var p = offset + 10;
        while (p + 4 <= offset + length)
        {
            int flags = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(p));
            yield return (p + 2, BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(p + 2)));
            p += 4;
            p += (flags & argumentsAreWords) != 0 ? 4 : 2;
            if ((flags & hasScale) != 0) p += 2;
            else if ((flags & hasTwoScales) != 0) p += 4;
            else if ((flags & hasMatrix) != 0) p += 8;
            if ((flags & moreParts) == 0) yield break;
        }
    }

    /// <summary>
    /// Glyph to name, from the <c>post</c> table. Versions 1.0 and 2.0 have names; of a cut-off table, those that are
    /// still there count.
    /// </summary>
    public static Dictionary<int, string> ReadNames(ReadOnlySpan<byte> post, int glyphs)
    {
        var names = new Dictionary<int, string>();
        if (post.Length < 4) return names;
        var version = BinaryPrimitives.ReadUInt32BigEndian(post);
        if (version == 0x00010000)
        {
            for (var glyph = 0; glyph < glyphs && glyph < StandardNames; glyph++)
                if (StandardMacGlyphOrder.TryGetName(glyph, out var name)) names[glyph] = name;
            return names;
        }
        if (version != 0x00020000 || post.Length < PostHeaderLength + 2) return names;

        var count = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(post[PostHeaderLength..]), glyphs);
        var indices = post[(PostHeaderLength + 2)..];
        // The font's own names follow the indices, each after its length.
        var own = new List<string>();
        for (var p = 2 * count; p < indices.Length;)
        {
            int length = indices[p++];
            if (p + length > indices.Length) break;
            own.Add(Encoding.ASCII.GetString(indices.Slice(p, length)));
            p += length;
        }
        for (var glyph = 0; glyph < count && 2 * glyph + 2 <= indices.Length; glyph++)
        {
            int index = BinaryPrimitives.ReadUInt16BigEndian(indices[(2 * glyph)..]);
            if (index < StandardNames)
            {
                if (StandardMacGlyphOrder.TryGetName(index, out var name)) names[glyph] = name;
            }
            else if (index - StandardNames < own.Count)
            {
                names[glyph] = own[index - StandardNames];
            }
        }
        return names;
    }
}
