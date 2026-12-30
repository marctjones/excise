using System.Buffers.Binary;
using Excise.Fonts;

namespace Excise.Rendering.Fonts;

/// <summary>
/// Clears the marks that say a glyph's contours overlap. Skia merges the contours of a marked glyph before it draws
/// it, and where two edges nearly touch it can fill the glyph's opening too. Without the mark it fills the contours
/// as they are, which gives the same shape. Fonts cut from variable fonts carry the mark on every glyph.
/// </summary>
internal static class TrueTypeOverlapFlags
{
    /// <summary>OVERLAP_SIMPLE, in the flags of a glyph's first point.</summary>
    private const byte Simple = 0x40;

    /// <summary>OVERLAP_COMPOUND, in the flags of a composite glyph's first component.</summary>
    private const byte CompoundHigh = 0x04;

    /// <summary>The font without the marks; the same array when it has none or can't be read.</summary>
    public static byte[] Clear(byte[] font)
    {
        try
        {
            return ClearIn(font);
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            // A font that lies about its tables stays as it was.
            return font;
        }
    }

    private static byte[] ClearIn(byte[] font)
    {
        if (!SfntTables.IsFont(font))
            return font;
        var tables = SfntTables.Read(font);
        if (tables.Find("head") is not { Length: >= 52 } head || tables.Find("loca") is not { } loca || tables.Find("glyf") is not { } glyf)
            return font;

        var isLong = U16(font, head.Offset + 50) != 0;
        var size = isLong ? 4 : 2;
        var result = font;
        for (var at = loca.Offset; at + 2 * size <= loca.Offset + loca.Length; at += size)
        {
            long start = Offset(at), end = Math.Min(Offset(at + size), glyf.Length);
            if (end - start < 12)
                continue;
            var glyph = glyf.Offset + (int)start;
            var contours = BinaryPrimitives.ReadInt16BigEndian(font.AsSpan(glyph));
            var flags = glyph + 10;
            var mark = CompoundHigh;
            if (contours >= 0)
            {
                // The ends of the contours and the instructions stand before the points.
                flags += 2 * contours;
                if (flags + 2 > glyf.Offset + end)
                    continue;
                flags += 2 + U16(font, flags);
                mark = Simple;
            }
            if (flags >= glyf.Offset + end || (font[flags] & mark) == 0)
                continue;
            if (ReferenceEquals(result, font))
                result = [.. font];
            result[flags] &= (byte)~mark;
        }
        return result;

        long Offset(int at) => isLong ? BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at)) : U16(font, at) * 2L;
    }

    private static int U16(byte[] data, int at) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
}
