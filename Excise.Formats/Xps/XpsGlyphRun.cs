using System.Xml.Linq;
using Excise.Core.Fonts;
using Excise.Formats.Shared;

namespace Excise.Formats.Xps;

/// <summary>One glyph of a run, with offsets and advance in em. The advance goes the way the run goes.</summary>
/// <param name="Text">The characters it stands for; null when it only belongs to the glyph before it.</param>
internal readonly record struct XpsGlyph(int Index, double Advance, double OffsetAlong, double OffsetUp, string? Text, bool StartsCluster, int ClusterLength);

/// <summary>Reads the UnicodeString and Indices of a Glyphs element: which glyphs, where, and for what text.</summary>
internal static class XpsGlyphRun
{
    /// <param name="defaultAdvance">A glyph's own advance in em, for those the markup gives none.</param>
    public static List<XpsGlyph> Read(XElement element, TrueTypeFontFile font, Func<int, double> defaultAdvance)
    {
        var text = (string?)element.Attribute("UnicodeString") ?? "";
        // A string that starts with a brace is written with {} before it.
        if (text.StartsWith("{}", StringComparison.Ordinal))
            text = text[2..];
        var indices = ((string?)element.Attribute("Indices") ?? "").Trim();
        // An empty entry stands for a glyph; an empty attribute for none.
        var entries = indices.Length == 0 ? [] : indices.Split(';');

        var glyphs = new List<XpsGlyph>();
        var (at, next) = (0, 0);
        while (next < entries.Length || at < text.Length)
        {
            var (codes, count) = (1, 1);
            var entry = next < entries.Length ? entries[next].Trim() : "";
            if (entry.StartsWith('('))
            {
                var close = entry.IndexOf(')');
                if (close < 0)
                    break;
                var cluster = entry[1..close].Split(':');
                codes = Count(cluster[0]);
                count = cluster.Length > 1 ? Count(cluster[1]) : 1;
                entry = entry[(close + 1)..];
            }
            else if (at + 1 < text.Length && char.IsSurrogatePair(text[at], text[at + 1]))
            {
                codes = 2;
            }

            // The last separator of a list has nothing after it.
            if (entry.Length == 0 && next == entries.Length - 1 && at >= text.Length)
                break;
            var from = Math.Min(at, text.Length);
            var clusterText = text.Substring(from, Math.Min(codes, text.Length - from));
            at = from + clusterText.Length;
            var texts = Share(clusterText, count);
            for (var i = 0; i < count && (i == 0 || next < entries.Length); i++)
            {
                if (i > 0)
                    entry = entries[next].Trim();
                next++;
                var fields = entry.Split(',');
                var index = ReadIndex(fields[0], font, clusterText);
                var advance = Hundredths(fields, 1) ?? defaultAdvance(index);
                var glyphText = clusterText.Length == 0 ? TextOf(font, index) : texts[i];
                glyphs.Add(new XpsGlyph(index, advance, Hundredths(fields, 2) ?? 0, Hundredths(fields, 3) ?? 0, glyphText, i == 0, count));
            }
        }
        return glyphs;
    }

    private static int Count(string text) =>
        int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, 1, 1000) : 1;

    private static int ReadIndex(string field, TrueTypeFontFile font, string text)
    {
        if (int.TryParse(field, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var index))
            return Math.Clamp(index, 0, 0xFFFF);
        if (text.Length == 0)
            return 0;
        var code = char.IsSurrogatePair(text, 0) ? char.ConvertToUtf32(text, 0) : text[0];
        var glyph = font.GidForCodepoint(code);
        // A symbol font numbers its characters from F000.
        return glyph == 0 && font.HasSymbolCmap && code <= 0xF0FF ? font.GidForSymbolByte(code & 0xFF) : glyph;
    }

    private static string? TextOf(TrueTypeFontFile font, int glyph) =>
        font.GlyphToCodepoint.TryGetValue(glyph, out var code) && code is > 0 and (< 0xD800 or > 0xDFFF) and <= 0x10FFFF
            ? char.ConvertFromUtf32(code)
            : null;

    private static double? Hundredths(string[] fields, int at) =>
        at < fields.Length && MarkupNumbers.Read(fields[at]) is { } value ? value / 100 : null;

    /// <summary>
    /// The text of a cluster over its glyphs, one character each and the rest on the last, so that the
    /// glyphs read in order give the text. Glyphs beyond the characters get none.
    /// </summary>
    private static string?[] Share(string text, int glyphs)
    {
        var shares = new string?[glyphs];
        var at = 0;
        for (var i = 0; i < glyphs && at < text.Length; i++)
        {
            var length = i == glyphs - 1 ? text.Length - at : at + 1 < text.Length && char.IsSurrogatePair(text[at], text[at + 1]) ? 2 : 1;
            shares[i] = text.Substring(at, length);
            at += length;
        }
        return shares;
    }
}
