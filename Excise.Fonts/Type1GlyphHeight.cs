using System.Globalization;
using System.Text;

namespace Excise.Fonts;

/// <summary>How far the outlines of a Type 1 font reach above the baseline, as <see cref="CffGlyphHeight"/> tells it.</summary>
internal sealed class Type1GlyphHeight
{
    private readonly Type1Program _program;
    private readonly Dictionary<string, Type1Program.Glyph> _glyphs = new(StringComparer.Ordinal);

    private Type1GlyphHeight(Type1Program program)
    {
        _program = program;
        foreach (var glyph in program.Glyphs) _glyphs.TryAdd(glyph.Name, glyph);
    }

    /// <returns>Null when it can't be read or its units aren't thousandths of an em.</returns>
    public static Type1GlyphHeight? Read(byte[] font, int? length1, int? length2)
    {
        try
        {
            return HasUsualUnits(font) ? new Type1GlyphHeight(new Type1Program(font, length1, length2)) : null;
        }
        catch (Exception ex) when (ex is FontEditRefusedException || CffProgram.IsUnreadable(ex))
        {
            return null;
        }
    }

    /// <summary>The highest point of a glyph, in ems above the baseline; 0 for one that draws nothing.</summary>
    /// <returns>Null when it can't be told.</returns>
    public double? Of(string glyph)
    {
        if (Run(glyph) is not { Top: { } top } outline) return null;
        if (outline.Seac is var (letter, accent))
        {
            if (Part(letter) is not { Top: { } letterTop } || Part(accent) is not { Top: { } accentTop }) return null;
            top = Math.Max(top, Math.Max(letterTop, accentTop + outline.AccentRise));
        }
        return top / 1000.0;
    }

    private Type1CharString? Run(string glyph) =>
        _glyphs.TryGetValue(glyph, out var found) ? Type1CharString.Read(_program, _program.CharString(found)) : null;

    /// <summary>A part of an accented glyph, by its code. One that is put together itself is more than this follows.</summary>
    private Type1CharString? Part(int code) =>
        code is >= 0 and < 256 && StandardEncoding.Names[code] is { } name && Run(name) is { Seac: null } part ? part : null;

    private static bool HasUsualUnits(byte[] font)
    {
        var end = font.AsSpan().IndexOf("eexec"u8);
        var clear = Encoding.Latin1.GetString(font, 0, end < 0 ? font.Length : end);
        var at = clear.IndexOf("/FontMatrix", StringComparison.Ordinal);
        if (at < 0 || clear.IndexOf("/FontMatrix", at + 1, StringComparison.Ordinal) >= 0) return false;
        var numbers = clear[(at + "/FontMatrix".Length)..].TrimStart().TrimStart('[', '{')
            .Split([' ', '\t', '\r', '\n', ']', '}'], 7, StringSplitOptions.RemoveEmptyEntries).Take(6)
            .Select(n => double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : double.NaN);
        // The third number slants the glyphs, which doesn't raise them.
        return numbers.ToArray() is [var a, 0, _, var d, _, 0] && Math.Abs(a - 0.001) < 1e-6 && Math.Abs(d - 0.001) < 1e-6;
    }
}
