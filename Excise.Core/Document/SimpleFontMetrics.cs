using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// A simple (single-byte) font as the <c>/DR</c> declares it: its encoding
/// (Unicode → code) and its advance widths, read from the font dictionary
/// (<c>/Widths</c>), else the standard-14 metrics. Refuses what it cannot
/// encode or measure honestly.
/// </summary>
internal sealed class SimpleFontMetrics
{
    private readonly PdfDocument _document;
    private readonly string _baseFont;
    private readonly int _firstChar;
    private readonly PdfArray? _widths;
    private readonly double? _missingWidth;
    private readonly bool _winAnsi;
    private readonly bool _asciiOnlyStandard;
    private readonly HashSet<int> _differences;

    public double Ascent { get; }
    public double Descent { get; }

    private SimpleFontMetrics(PdfDocument document, string baseFont, int firstChar, PdfArray? widths,
        double? missingWidth, bool winAnsi, bool asciiOnlyStandard, HashSet<int> differences, double ascent, double descent)
    {
        _document = document;
        _baseFont = baseFont;
        _firstChar = firstChar;
        _widths = widths;
        _missingWidth = missingWidth;
        _winAnsi = winAnsi;
        _asciiOnlyStandard = asciiOnlyStandard;
        _differences = differences;
        Ascent = ascent;
        Descent = descent;
    }

    public static bool TryCreate(PdfDocument document, PdfObject fontObject, out SimpleFontMetrics metrics)
    {
        metrics = null!;
        if (document.Resolve(fontObject) is not PdfDictionary font) return false;
        var subtype = font.GetNameOrNull("Subtype");
        if (subtype is not ("Type1" or "TrueType" or "MMType1")) return false;

        var baseFont = font.GetNameOrNull("BaseFont") ?? string.Empty;
        var stripped = StripSubset(baseFont);
        if (stripped.StartsWith("Symbol", StringComparison.Ordinal) || stripped.StartsWith("ZapfDingbats", StringComparison.Ordinal))
            return false;

        var descriptor = font.ResolveDictionary(document, "FontDescriptor");
        var embedded = descriptor != null
            && (descriptor.ContainsKey("FontFile") || descriptor.ContainsKey("FontFile2") || descriptor.ContainsKey("FontFile3"));
        // A subset program may not hold the new value's glyphs.
        if (embedded && stripped.Length != baseFont.Length) return false;
        if (descriptor != null && descriptor.GetOptional("Flags") is { } flagsObj
            && document.Resolve(flagsObj).TryGetNumber(out var fontFlags) && ((int)fontFlags & 4) != 0)
            return false; // symbolic: the built-in encoding is not WinAnsi/Standard

        var winAnsi = false;
        var asciiOnly = false;
        var differences = new HashSet<int>();
        switch (document.Resolve(font.GetOptional("Encoding") ?? PdfNull.Instance))
        {
            case PdfName { Value: "WinAnsiEncoding" }:
                winAnsi = true;
                break;
            case PdfName { Value: "StandardEncoding" or "MacRomanEncoding" }:
            case PdfNull:
                asciiOnly = true;
                break;
            case PdfDictionary encoding:
                var baseEncoding = encoding.GetNameOrNull("BaseEncoding");
                if (baseEncoding == "WinAnsiEncoding") winAnsi = true;
                else if (baseEncoding is null or "StandardEncoding" or "MacRomanEncoding") asciiOnly = true;
                else return false;
                if (document.Resolve(encoding.GetOptional("Differences") ?? PdfNull.Instance) is PdfArray diffs)
                {
                    var code = -1;
                    foreach (var item in diffs)
                    {
                        var resolved = document.Resolve(item);
                        if (resolved.TryGetNumber(out var n)) code = (int)n;
                        else if (resolved is PdfName && code >= 0) differences.Add(code++);
                    }
                }
                break;
            default:
                return false;
        }

        var firstChar = font.GetOptional("FirstChar") is { } fc && document.Resolve(fc).TryGetNumber(out var fcv) ? (int)fcv : 0;
        var widths = document.Resolve(font.GetOptional("Widths") ?? PdfNull.Instance) as PdfArray;
        double? missing = descriptor?.GetOptional("MissingWidth") is { } mw && document.Resolve(mw).TryGetNumber(out var mwv) && mwv > 0
            ? mwv : null;

        double ascent = 0, descent = 0;
        if (descriptor != null)
        {
            if (descriptor.GetOptional("Ascent") is { } a && document.Resolve(a).TryGetNumber(out var av)) ascent = av;
            if (descriptor.GetOptional("Descent") is { } d && document.Resolve(d).TryGetNumber(out var dv)) descent = dv;
        }
        if (ascent <= 0) ascent = stripped.StartsWith("Courier", StringComparison.Ordinal) ? 629 : stripped.StartsWith("Times", StringComparison.Ordinal) ? 683 : 718;
        if (descent >= 0) descent = stripped.StartsWith("Courier", StringComparison.Ordinal) ? -157 : stripped.StartsWith("Times", StringComparison.Ordinal) ? -217 : -207;

        metrics = new SimpleFontMetrics(document, baseFont, firstChar, widths, missing, winAnsi, asciiOnly, differences, ascent, descent);
        return true;
    }

    /// <summary>Encode <paramref name="text"/>; false when any character has no code, or no known width, in this font.</summary>
    public bool TryEncode(string text, out byte[] codes)
    {
        codes = new byte[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '\r' or '\n') { codes[i] = (byte)c; continue; }
            byte code;
            if (_winAnsi)
            {
                if (!Fonts.WinAnsiEncoding.TryMap(c, out code)) return false;
            }
            else if (_asciiOnlyStandard)
            {
                // StandardEncoding differs from ASCII at 0x27 and 0x60, and every
                // base encoding differs above 0x7E.
                if (c < 0x20 || c > 0x7E || c == '\'' || c == '`') return false;
                code = (byte)c;
            }
            else
            {
                return false;
            }
            if (_differences.Contains(code)) return false;
            if (!TryWidth(code, out _)) return false;
            codes[i] = code;
        }
        return true;
    }

    public double Width(byte code) => TryWidth(code, out var w) ? w : 0;

    public double Width(IEnumerable<byte> codes)
    {
        double sum = 0;
        foreach (var c in codes) sum += Width(c);
        return sum;
    }

    private bool TryWidth(byte code, out double width)
    {
        width = 0;
        if (code is (byte)'\r' or (byte)'\n') return true;
        if (_widths != null)
        {
            var index = code - _firstChar;
            if (index >= 0 && index < _widths.Count && _document.Resolve(_widths[index]).TryGetNumber(out width))
                return true;
            if (_missingWidth is { } missing) { width = missing; return true; }
            return false;
        }

        // No /Widths: only a standard-14 font has metrics a viewer agrees on.
        return _winAnsi
            ? Fonts.StandardFontMetrics.TryGetWidthByGlyphName(_baseFont, Fonts.WinAnsiEncoding.Names[code], out width)
            : Fonts.StandardFontMetrics.TryGetWidth(_baseFont, code, out width);
    }

    private static string StripSubset(string baseFont)
        => baseFont.Length > 7 && baseFont[6] == '+' && baseFont[..6].All(char.IsAsciiLetterUpper)
            ? baseFont[7..]
            : baseFont;
}
