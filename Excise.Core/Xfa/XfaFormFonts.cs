using System.Text;
using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Xfa;

/// <summary>
/// One font of the form's <c>/AcroForm /DR</c>: its advance widths and, when its program is embedded,
/// the characters that program can draw.
/// </summary>
internal sealed class XfaFormFont
{
    private readonly PdfDocument _document;
    private readonly PdfDictionary? _descriptor;
    private readonly double[] _widths;
    private bool[]? _drawable;

    internal XfaFormFont(PdfDocument document, PdfObject resource, string baseFont, PdfDictionary? descriptor, double[] widths)
    {
        _document = document;
        Resource = resource;
        BaseFont = baseFont;
        _descriptor = descriptor;
        _widths = widths;
    }

    /// <summary>What a page's <c>/Font</c> entry holds to draw with this font.</summary>
    public PdfObject Resource { get; }

    public string BaseFont { get; }

    /// <summary>The width of one WinAnsi <paramref name="code"/> in thousandths of an em.</summary>
    public double WidthOf(byte code) => _widths[code];

    /// <summary>
    /// The embedded program has a glyph for every character of <paramref name="text"/>. False when no
    /// program is embedded, or it cannot be read: the base-14 substitute then draws at these widths.
    /// </summary>
    public bool CanDraw(string text)
    {
        _drawable ??= DrawableCodes();
        foreach (var c in text)
        {
            if (!WinAnsiEncoding.TryMap(c, out var code) || !_drawable[code])
                return false;
        }
        return true;
    }

    /// <summary>The embedded TrueType or OpenType program's descent and line extent in ems; null without one.</summary>
    public (double Descent, double Extent)? VerticalMetrics => _verticalMetrics ??= ReadVerticalMetrics();

    private (double Descent, double Extent)? _verticalMetrics;

    private (double Descent, double Extent)? ReadVerticalMetrics()
    {
        if (_metricsRead)
            return null;
        _metricsRead = true;
        try
        {
            if ((Program("FontFile2") ?? Program("FontFile3")) is not { } program || !IsSfnt(program))
                return null;
            var font = TrueTypeFontFile.Parse(program);
            double descent = -(double)font.Descent / font.UnitsPerEm, ascent = (double)font.Ascent / font.UnitsPerEm;
            return descent is >= 0 and <= 1 && ascent is > 0 and <= 3 ? (descent, Math.Max(1, ascent + descent)) : null;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }

    /// <summary>A bare CFF program states no line metrics; a TrueType or OpenType file does, in <c>hhea</c>.</summary>
    private static bool IsSfnt(byte[] program)
        => program.AsSpan().StartsWith("OTTO"u8) || program.AsSpan().StartsWith("true"u8) || program.AsSpan().StartsWith((ReadOnlySpan<byte>)[0, 1, 0, 0]);

    private bool _metricsRead;

    /// <summary>Every character WinAnsi has a code for, in order. Kept: each layout reads each font of the form (#2629).</summary>
    internal static readonly (char Character, byte Code)[] Encodable = EncodableCharacters().ToArray();

    private static IEnumerable<(char Character, byte Code)> EncodableCharacters()
    {
        for (int c = ' '; c <= 0xFFFF; c++)
        {
            if (WinAnsiEncoding.TryMap((char)c, out var code))
                yield return ((char)c, code);
        }
    }

    private bool[] DrawableCodes()
    {
        var drawable = new bool[256];
        try
        {
            Func<char, string?, bool>? hasGlyph = null;
            if (Program("FontFile2") is { } trueType)
            {
                var font = TrueTypeFontFile.Parse(trueType);
                hasGlyph = (c, _) => font.GidForCodepoint(c) != 0;
            }
            else if (Program("FontFile3") is { } program && SfntGlyphEditor.CffOf(program) is { } cff && CffParser.Parse(cff) is { IsCidKeyed: false } info)
            {
                hasGlyph = (_, name) => name != null && info.GlyphNameToIndex.TryGetValue(name, out var glyph) && glyph != 0;
            }
            if (hasGlyph == null)
                return drawable;

            var names = SimpleFontEncoding.Build(static o => o, PdfFont.Helvetica(1).CreateFontDictionary());
            foreach (var (c, code) in Encodable)
            {
                if (!drawable[code])
                    drawable[code] = hasGlyph(c, names?.GlyphName(code));
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            Array.Clear(drawable);
        }
        return drawable;
    }

    private byte[]? Program(string key)
        => _document.Resolve(_descriptor?.GetOptional(key) ?? PdfNull.Instance) is PdfStream stream
            && stream.GetNameOrNull("Subtype") is null or "Type1C" or "OpenType"
            ? stream.DecodedData
            : null;
}

/// <summary>
/// The fonts a form carries in <c>/AcroForm /DR</c>, looked up by XFA typeface, weight and posture
/// (#2626). Designer writes one for each face the form uses, with its widths and often its program, so
/// lines wrap where the form's author saw them wrap.
/// </summary>
internal sealed class XfaFormFonts
{
    /// <summary>What a PostScript name adds to its family ("TimesNewRomanPSMT").</summary>
    private static readonly string[] PostScriptSuffixes = { "PSMT", "MT", "PS" };

    private readonly Dictionary<(string Family, bool Bold, bool Italic), XfaFormFont> _fonts = new();

    public static XfaFormFonts Read(PdfDocument document)
    {
        var fonts = new XfaFormFonts();
        if (Dictionary(document, document.Catalog, "AcroForm") is not { } form
            || Dictionary(document, form, "DR") is not { } resources
            || Dictionary(document, resources, "Font") is not { } entries)
        {
            return fonts;
        }

        foreach (var (_, resource) in entries)
        {
            if (document.Resolve(resource) is PdfDictionary font)
                fonts.Add(document, resource, font);
        }
        return fonts;
    }

    /// <summary>The form's font for a typeface, or null when it carries none.</summary>
    public XfaFormFont? Find(string typeface, bool bold, bool italic)
    {
        if (_fonts.Count == 0)
            return null;
        var (family, namedItalic) = Family(typeface);
        italic |= namedItalic;
        if (_fonts.TryGetValue((family, bold, italic), out var font))
            return font;
        // A family named for its weight ("Myriad Pro Black") is asked for at normal weight.
        return !bold && (family.Contains("bold", StringComparison.Ordinal) || family.Contains("black", StringComparison.Ordinal)
                || family.Contains("heavy", StringComparison.Ordinal))
            ? _fonts.GetValueOrDefault((family, true, italic))
            : null;
    }

    private void Add(PdfDocument document, PdfObject resource, PdfDictionary font)
    {
        if (font.GetNameOrNull("BaseFont") is not { } baseFont
            || font.GetNameOrNull("Subtype") is not ("TrueType" or "Type1")
            || (document.Resolve(font.GetOptional("Encoding") ?? PdfNull.Instance) as PdfName)?.Value != "WinAnsiEncoding"
            || document.Resolve(font.GetOptional("Widths") ?? PdfNull.Instance) is not PdfArray widths)
        {
            return;
        }

        var name = baseFont.Length > 7 && baseFont[6] == '+' ? baseFont[7..] : baseFont;
        var descriptor = Dictionary(document, font, "FontDescriptor");
        int split = name.AsSpan().IndexOfAny('-', ',');
        var style = split < 0 ? string.Empty : name[(split + 1)..];
        bool bold = descriptor != null && descriptor.ContainsKey("FontWeight")
            ? descriptor.GetNumber("FontWeight", 400) >= 600
            : style.Contains("Bold", StringComparison.OrdinalIgnoreCase);
        bool italic = style.Contains("It", StringComparison.Ordinal) || style.Contains("Oblique", StringComparison.OrdinalIgnoreCase)
            || (descriptor?.GetNumber("ItalicAngle", 0) ?? 0) != 0;

        var family = (document.Resolve(descriptor?.GetOptional("FontFamily") ?? PdfNull.Instance) as PdfString)?.Value;
        if (string.IsNullOrWhiteSpace(family))
        {
            family = split < 0 ? name : name[..split];
            foreach (var suffix in PostScriptSuffixes)
            {
                if (family.EndsWith(suffix, StringComparison.Ordinal))
                {
                    family = family[..^suffix.Length];
                    break;
                }
            }
        }
        var (key, namedItalic) = Family(family);

        // A code the font gives no width keeps the substitute's.
        var substitute = new PdfFont("F1", XfaFontSpec.BaseFontName(family, bold, italic), 1000);
        var table = new double[256];
        int first = font.GetInt("FirstChar", 0);
        foreach (var (c, code) in XfaFormFont.Encodable)
        {
            if (table[code] > 0)
                continue;
            int index = code - first;
            double width = index >= 0 && index < widths.Count && document.Resolve(widths[index]).TryGetNumber(out var w) ? w : 0;
            // Without widths for plain text the array says nothing about how the form was set.
            if (width <= 0 && c < 127)
                return;
            table[code] = width > 0 ? width : substitute.MeasureWidth(c.ToString());
        }
        _fonts.TryAdd((key, bold, italic || namedItalic), new XfaFormFont(document, resource, baseFont, descriptor, table));
    }

    /// <summary>A family name as a lookup key: letters and digits, without a trailing "italic".</summary>
    private static (string Key, bool Italic) Family(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            if (char.IsLetterOrDigit(c))
                sb.Append(char.ToLowerInvariant(c));
        }
        var key = sb.ToString();
        return key.EndsWith("italic", StringComparison.Ordinal) ? (key[..^6], true) : (key, false);
    }

    private static PdfDictionary? Dictionary(PdfDocument document, PdfDictionary owner, string key)
        => document.Resolve(owner.GetOptional(key) ?? PdfNull.Instance) as PdfDictionary;
}
