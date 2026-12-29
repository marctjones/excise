using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction.Recovery;

/// <summary>
/// The letter widths of one font, in thousandths of an em, for measuring words that are not on the page. From the font
/// in the file where there is one, else from the metrics of the standard 14.
/// </summary>
internal sealed class FontRuler
{
    /// <summary>Longest text that one glyph stands for: "ffi".</summary>
    private const int LongestLigature = 3;

    /// <summary>How far a width may be from a standard face's and still be the same: Arial and Helvetica differ by rounding.</summary>
    private const double SameWidth = 1.5;

    /// <summary>Letters and digits that must agree with a standard face before it stands in for missing ones.</summary>
    private const int EnoughToCompare = 8;

    private static readonly string[] StandardFaces =
        ["Helvetica", "Helvetica-Bold", "Times-Roman", "Times-Bold", "Times-Italic", "Times-BoldItalic", "Courier"];

    private readonly Dictionary<string, double> _widths;
    private readonly Dictionary<int, double> _byCode = [];
    private readonly Dictionary<(char, char), double> _kerns = [];
    private readonly string? _standardFace;
    private readonly bool _hasLigatures;

    private FontRuler(string baseFont, Dictionary<string, double> widths, string? standardFace, bool isStandard)
    {
        BaseFont = baseFont;
        _widths = widths;
        _standardFace = standardFace;
        StandInFace = isStandard ? null : standardFace;
        _hasLigatures = widths.Keys.Any(text => text.Length > 1);
    }

    public string BaseFont { get; }

    /// <summary>The standard face with the same widths, which supplies the letters that this font no longer has. Null for none.</summary>
    public string? StandInFace { get; }

    /// <summary>Whether the page's own text pulls some pairs of letters together or apart.</summary>
    public bool HasKerning => _kerns.Count > 0;

    /// <summary>A ruler for one of the standard 14, or for a name that is metrically one of them. Null for any other name.</summary>
    public static FontRuler? Standard(string baseFont) =>
        SimpleFontWidths.HasStandardMetrics(baseFont) ? new FontRuler(baseFont, [], baseFont, isStandard: true) : null;

    /// <summary>A ruler for a font of the page. <paramref name="letters"/> are the page's letters set in it.</summary>
    public static FontRuler? Of(PdfPage page, PdfDictionary font, IReadOnlyList<Letter> letters)
    {
        var baseFont = font.ResolveName(page.Document, "BaseFont") ?? "";
        var used = letters.Select(l => l.CharacterCode).ToHashSet();
        var widths = new Dictionary<string, double>(StringComparer.Ordinal);
        var byCode = new Dictionary<int, double>();
        // Two codes can stand for one letter. The one the page uses comes first.
        foreach (var (code, raw, width) in ContentStreamWalker.CodesOf(page, font).OrderBy(c => used.Contains(c.Code) ? 0 : 1))
        {
            byCode.TryAdd(code, width);
            var text = LatinLigatures.Fold(raw);
            if (text.Length <= LongestLigature) widths.TryAdd(text, width);
        }
        if (widths.Count == 0) return Standard(baseFont);

        var ruler = new FontRuler(baseFont, widths, FaceWithTheseWidths(widths), isStandard: false);
        foreach (var (code, width) in byCode) ruler._byCode[code] = width;
        ruler.ReadKerning(letters);
        return ruler;
    }

    /// <summary>The width of a letter that is on the page, without the spacing after it, or null.</summary>
    public double? WidthOf(Letter letter) => _byCode.TryGetValue(letter.CharacterCode, out var width) ? width : null;

    /// <summary>The width of one character, or null when neither the font nor its stand-in has it.</summary>
    public double? WidthOf(char c)
    {
        if (_widths.TryGetValue(c.ToString(), out var width)) return width;
        if (StandardWidth(_standardFace, c) is { } standard) return standard;
        // A word list writes the straight apostrophe and a contract the curly one, or the other way round.
        var other = c switch { '\'' => '\u2019', '\u2019' => '\'', '\u00A0' => ' ', _ => '\0' };
        if (other == '\0') return null;
        return _widths.TryGetValue(other.ToString(), out width) ? width : StandardWidth(_standardFace, other);
    }

    /// <summary>What a word measures in this font, apart from the spacing that its line adds.</summary>
    /// <param name="Units">Thousandths of an em, blanks left out.</param>
    /// <param name="Letters">Characters that letter spacing goes after, blanks left out.</param>
    /// <param name="Blanks">Blanks between words. The line says how wide they are.</param>
    /// <param name="Missing">The first letter the font has no width for, or null.</param>
    public readonly record struct Measured(double Units, int Letters, int Blanks, char? Missing);

    public Measured Measure(string text)
    {
        double units = 0;
        var letters = 0;
        var blanks = 0;
        for (var i = 0; i < text.Length;)
        {
            if (text[i] is ' ' or '\u00A0') { blanks++; i++; continue; }

            var taken = 1;
            double? width = null;
            if (_hasLigatures)
            {
                for (var length = Math.Min(LongestLigature, text.Length - i); length > 1 && width == null; length--)
                    if (_widths.TryGetValue(text.Substring(i, length), out var ligature)) (width, taken) = (ligature, length);
            }
            width ??= WidthOf(text[i]);
            if (width is not { } known) return new Measured(0, letters, blanks, text[i]);

            units += known;
            if (i > 0 && _kerns.TryGetValue((text[i - 1], text[i]), out var kern)) units += kern;
            letters++;
            i += taken;
        }
        return new Measured(units, letters, blanks, null);
    }

    /// <summary>
    /// The widths of the narrowest and widest printable characters, which bound how many fill a span, or null when the
    /// font has none.
    /// </summary>
    public (double Narrowest, double Widest)? Extremes()
    {
        double narrowest = double.MaxValue, widest = 0;
        for (var c = '!'; c <= '~'; c++)
        {
            if (WidthOf(c) is not { } width || width <= 0) continue;
            narrowest = Math.Min(narrowest, width);
            widest = Math.Max(widest, width);
        }
        return widest > 0 ? (narrowest, widest) : null;
    }

    private static double? StandardWidth(string? face, char c)
    {
        if (face == null) return null;
        if (c <= 255 && StandardFontMetrics.TryGetWidth(face, c, out var width)) return width;
        return WinAnsiEncoding.TryMap(c, out var code) && StandardFontMetrics.TryGetWidthByGlyphName(face, WinAnsiEncoding.Names[code], out width)
            ? width : null;
    }

    /// <summary>
    /// The standard face whose widths all of this font's letters and digits have, or null. Arial, Times New Roman and
    /// Courier New are made to have them, whatever the file calls the font.
    /// </summary>
    private static string? FaceWithTheseWidths(Dictionary<string, double> widths)
    {
        var known = widths.Where(w => w.Key.Length == 1 && char.IsAsciiLetterOrDigit(w.Key[0])).ToList();
        if (known.Count < EnoughToCompare) return null;
        return StandardFaces.FirstOrDefault(face => known.All(w =>
            StandardFontMetrics.TryGetWidth(face, w.Key[0], out var standard) && Math.Abs(standard - w.Value) <= SameWidth));
    }

    /// <summary>
    /// Learn from the page which pairs of letters stand closer or further apart than their widths say. A font's own
    /// table of them rarely gets into the file, but the text that is left shows what the program did.
    /// </summary>
    private void ReadKerning(IReadOnlyList<Letter> letters)
    {
        const double Largest = 200, Smallest = 3;
        var seen = new Dictionary<(char, char), List<double>>();
        for (var i = 0; i + 1 < letters.Count; i++)
        {
            Letter a = letters[i], b = letters[i + 1];
            if (a.Value.Length == 0 || b.Value.Length == 0 || a.BaselineAngle != 0 || Math.Abs(a.StartY - b.StartY) > 0.01) continue;
            if (char.IsWhiteSpace(a.Value[^1]) || char.IsWhiteSpace(b.Value[0]) || EmPt(a) is not { } em) continue;
            var shift = (b.StartX - a.StartX) * 1000 / em - a.DisplacementThousandths;
            if (Math.Abs(shift) > Largest) continue;
            var pair = (LatinLigatures.Fold(a.Value)[^1], LatinLigatures.Fold(b.Value)[0]);
            if (!seen.TryGetValue(pair, out var shifts)) seen[pair] = shifts = [];
            shifts.Add(shift);
        }
        foreach (var (pair, shifts) in seen)
        {
            shifts.Sort();
            var middle = shifts[shifts.Count / 2];
            if (Math.Abs(middle) >= Smallest) _kerns[pair] = middle;
        }
    }

    /// <summary>How many points an em of this letter's font takes along the line, horizontal scaling included, or null.</summary>
    public double? EmPt(Letter letter) =>
        WidthOf(letter) is { } width && width > 0 && letter.Width > 0 && !letter.IsVerticalWriting ? letter.Width * 1000 / width : null;
}
