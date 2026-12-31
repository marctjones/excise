using Excise.Core.Document;
using Excise.Fonts;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Fonts;

/// <summary>
/// Some programs put every plain letter into a font whether the text uses it or not, and beside them only the special
/// letters that it does use. A removed plain letter is one of many that nothing draws and may stay. A removed special
/// letter, of a Polish, Russian or Hebrew name, would be the only one of its kind that nothing draws.
/// </summary>
internal static class FontStandingLetters
{
    /// <summary>
    /// The entries of a font, or of a list in it, that say nothing about the text: none when the others follow what the
    /// document draws, and null when no kind of entry does, so that the whole list is left as it is.
    /// </summary>
    /// <param name="entries">All entries.</param>
    /// <param name="drawn">Those the document drew before the redaction.</param>
    /// <param name="standing">The entries of plain letters; with <c>true</c>, all of the Windows Latin set.</param>
    internal static HashSet<int>? In(IEnumerable<int> entries, IReadOnlySet<int> drawn, Func<bool, IEnumerable<int>> standing)
    {
        var all = entries.ToHashSet();
        if (SfntGlyphEditor.TracksUsage(all, drawn)) return [];
        foreach (var wide in new[] { false, true })
        {
            var plain = standing(wide).ToHashSet();
            if (plain.Count > 0 && SfntGlyphEditor.TracksUsage(all.Where(e => !plain.Contains(e)), drawn)) return plain;
        }
        return null;
    }

    /// <summary>Whether a text is only plain letters. The characters before the space are among them: such fonts fill codes with them.</summary>
    internal static bool IsPlain(string text, bool wide) =>
        text.All(c => c <= 0x7F || (wide && WinAnsiEncoding.TryMap(c, out _)));

    /// <summary>The codes of a simple font, or the CIDs of a CID font, that stand for plain letters.</summary>
    internal static HashSet<int> CodesOf(PdfDocument document, FontGlyphInfo font, bool wide)
    {
        var encoding = document.Resolve(font.Font.GetOptional("Encoding") ?? PdfNull.Instance);
        // The map goes by code. Only where the CID is the code does it say what a CID stands for.
        if (font.IsCid && Type0EncodingCMap.Resolve(encoding).CMap != null) return [];
        if (font.ToUnicode is { } stream)
        {
            if (!FontGlyphSupport.Decoded(stream, out var data)) return [];
            var map = ToUnicodeCMapParser.ParseDetailed(data);
            return map.IsTooLarge ? [] : map.Mapping.Where(entry => IsPlain(entry.Value, wide)).Select(entry => entry.Key).ToHashSet();
        }
        return !font.IsCid && encoding is PdfName { Value: "WinAnsiEncoding" or "MacRomanEncoding" } name
            ? Enumerable.Range(32, wide && name.Value == "WinAnsiEncoding" ? 224 : 95).ToHashSet() : [];
    }
}
