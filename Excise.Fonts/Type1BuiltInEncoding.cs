using System.Text;

namespace Excise.Core.Fonts;

/// <summary>
/// The encoding built into a Type 1 font program (<c>/FontFile</c>): the
/// <c>dup code /name put</c> entries of its cleartext <c>/Encoding</c> array.
/// ISO 32000-2 §9.6.5: with no <c>/Encoding</c> in the font dictionary, or a
/// <c>/Differences</c> dictionary without <c>/BaseEncoding</c>, an embedded
/// font's codes mean these glyphs. TeX's Computer Modern puts ff, fi, fl, ffi
/// and ffl at codes 11-15, which WinAnsi leaves undefined (#2200).
/// One parser for extraction and the renderer (#2180, #2200).
/// </summary>
internal static class Type1BuiltInEncoding
{
    /// <summary>
    /// Glyph names indexed by code: the program's encoding array, or
    /// StandardEncoding's names when the program says
    /// <c>/Encoding StandardEncoding def</c>. Null when it says neither.
    /// </summary>
    public static string?[]? Parse(byte[] program)
    {
        try
        {
            return ParseCore(program);
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static string?[]? ParseCore(byte[] program)
    {
        var eexec = IndexOfAscii(program, "eexec");
        var clearLength = eexec >= 0 ? eexec : program.Length;
        var clear = Encoding.Latin1.GetString(program, 0, clearLength);
        var names = new string?[256];
        var mapped = 0;
        var index = 0;
        while ((index = clear.IndexOf("dup", index, StringComparison.Ordinal)) >= 0)
        {
            var p = index + 3;
            Type1Text.SkipWhite(clear, ref p);
            if (!Type1Text.TryReadInt(clear, ref p, out var code) || code < 0 || code >= 256)
            {
                index += 3;
                continue;
            }

            Type1Text.SkipWhite(clear, ref p);
            if (p >= clear.Length || clear[p] != '/')
            {
                index += 3;
                continue;
            }

            p++;
            var start = p;
            while (p < clear.Length && Type1Text.IsNameCharacter(clear[p]))
                p++;
            if (p == start)
            {
                index += 3;
                continue;
            }

            var glyphName = clear[start..p];
            Type1Text.SkipWhite(clear, ref p);
            if (p + 3 <= clear.Length && clear.AsSpan(p, 3).SequenceEqual("put"))
            {
                names[code] = glyphName;
                mapped++;
            }

            index = p;
        }

        if (mapped > 0)
            return names;
        return System.Text.RegularExpressions.Regex.IsMatch(clear, @"/Encoding\s+StandardEncoding\s+def")
            ? StandardEncoding.Copy()
            : null;
    }

    private static int IndexOfAscii(byte[] data, string needle)
    {
        var bytes = Encoding.ASCII.GetBytes(needle);
        return data.AsSpan().IndexOf(bytes);
    }
}
