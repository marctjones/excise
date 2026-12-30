using System.Buffers.Binary;

namespace Excise.Fonts;

/// <summary>
/// How far the outlines of a TrueType font reach above the baseline. Read from the points, not from the box a glyph
/// states: nothing in a reader depends on that box, so it can be wrong.
/// </summary>
internal sealed class TrueTypeGlyphHeight
{
    private const int MaxDepth = 8;

    private readonly byte[] _font;
    private readonly int _glyf, _glyfLength, _loca, _glyphs, _unitsPerEm;
    private readonly bool _longOffsets;

    private TrueTypeGlyphHeight(byte[] font, SfntTables.Table glyf, SfntTables.Table loca, SfntTables.Table head)
    {
        _font = font;
        (_glyf, _glyfLength, _loca) = (glyf.Offset, glyf.Length, loca.Offset);
        _unitsPerEm = U16(head.Offset + 18);
        _longOffsets = U16(head.Offset + 50) != 0;
        _glyphs = loca.Length / (_longOffsets ? 4 : 2) - 1;
    }

    /// <returns>Null when the font has no TrueType outlines or is damaged.</returns>
    public static TrueTypeGlyphHeight? Read(byte[] font)
    {
        if (!SfntTables.IsFont(font)) return null;
        var tables = SfntTables.Read(font);
        if (tables.IsDamaged || tables.Contains("gvar") || tables.Find("glyf") is not { } glyf
            || tables.Find("loca") is not { } loca || tables.Find("head") is not { Length: >= 54 } head)
            return null;
        var heights = new TrueTypeGlyphHeight(font, glyf, loca, head);
        return heights._unitsPerEm > 0 ? heights : null;
    }

    /// <summary>The highest point of a glyph, in ems above the baseline; 0 for one that draws nothing.</summary>
    /// <returns>Null when it can't be told.</returns>
    public double? Of(int glyph)
    {
        try
        {
            return Top(glyph, 0) is { } top ? Math.Max(0, top) / (double)_unitsPerEm : null;
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            return null;
        }
    }

    private int? Top(int glyph, int depth)
    {
        if (glyph < 0 || glyph >= _glyphs || depth > MaxDepth) return null;
        var (start, end) = (Offset(glyph), Offset(glyph + 1));
        if (start == end) return int.MinValue / 2;
        if (start > end || end > _glyfLength) return null;
        int at = checked(_glyf + (int)start), outlines = S16(at);
        return outlines < 0 ? TopOfParts(at + 10, depth) : TopOfPoints(at + 10, outlines);
    }

    private int? TopOfPoints(int at, int outlines)
    {
        const int xIsByte = 2, yIsByte = 4, repeats = 8, xSameOrPositive = 16, ySameOrPositive = 32;
        if (outlines == 0) return int.MinValue / 2;
        var points = U16(at + 2 * (outlines - 1)) + 1;
        at += 2 * outlines;
        at += 2 + U16(at);      // the instructions
        var flags = new byte[points];
        for (var i = 0; i < points;)
        {
            var flag = _font[at++];
            var times = (flag & repeats) != 0 ? 1 + _font[at++] : 1;
            while (times-- > 0 && i < points) flags[i++] = flag;
        }
        foreach (var flag in flags)
            at += (flag & xIsByte) != 0 ? 1 : (flag & xSameOrPositive) != 0 ? 0 : 2;
        int y = 0, top = int.MinValue / 2;
        foreach (var flag in flags)
        {
            if ((flag & yIsByte) != 0)
                y += (flag & ySameOrPositive) != 0 ? _font[at++] : -_font[at++];
            else if ((flag & ySameOrPositive) == 0)
            {
                y += S16(at);
                at += 2;
            }
            top = Math.Max(top, y);
        }
        return top;
    }

    private int? TopOfParts(int at, int depth)
    {
        const int argumentsAreWords = 1, argumentsAreDistances = 2, isTurnedOrScaled = 0x08 | 0x40 | 0x80, moreParts = 0x20;
        var top = int.MinValue / 2;
        while (true)
        {
            int flags = U16(at), glyph = U16(at + 2);
            if ((flags & argumentsAreDistances) == 0 || (flags & isTurnedOrScaled) != 0) return null;
            var words = (flags & argumentsAreWords) != 0;
            if (Top(glyph, depth + 1) is not { } part) return null;
            top = Math.Max(top, part + (words ? S16(at + 6) : (sbyte)_font[at + 5]));
            if ((flags & moreParts) == 0) return top;
            at += words ? 8 : 6;
        }
    }

    private uint Offset(int glyph) => _longOffsets
        ? BinaryPrimitives.ReadUInt32BigEndian(_font.AsSpan(_loca + 4 * glyph))
        : 2u * BinaryPrimitives.ReadUInt16BigEndian(_font.AsSpan(_loca + 2 * glyph));

    private int U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(_font.AsSpan(at));
    private int S16(int at) => BinaryPrimitives.ReadInt16BigEndian(_font.AsSpan(at));
}
