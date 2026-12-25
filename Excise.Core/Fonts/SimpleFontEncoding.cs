using Excise.Core.Primitives;

namespace Excise.Core.Fonts;

/// <summary>
/// A simple font's effective encoding: character code to glyph name, ISO 32000-2
/// §9.6.5 and Annex D. The ONE place this is decided; text decoding, the
/// walker's widths and the renderer's glyph selection and widths all read it
/// (#2210, #2212, #2213, #2214, #2215).
///
/// <para><b>The rule.</b> A <c>/Differences</c> entry names the glyph for its
/// code. Every other code takes its name from the base encoding: the
/// <c>/BaseEncoding</c> of an encoding dictionary or an <c>/Encoding</c> name
/// (WinAnsi, MacRoman; StandardEncoding is accepted though Table 112 does not
/// list it), else the font's built-in encoding (Table 112):</para>
/// <list type="bullet">
/// <item>an embedded Type 1 (<c>/FontFile</c>) or Type1C (<c>/FontFile3</c>)
/// program: the program's own encoding (#2200);</item>
/// <item>a non-embedded Symbol or ZapfDingbats: Annex D.5 or D.6;</item>
/// <item>any other non-embedded Type 1: StandardEncoding, "the built-in
/// encoding defined in Type 1 Latin-text font programs" (Annex D). mutool,
/// Ghostscript and pdftotext agree, and ignore a symbolic flag on a Latin face.</item>
/// </list>
///
/// <para><b>Out of scope, on purpose.</b> A Type 0 font has no simple encoding
/// (<see cref="Build"/> returns null). An embedded TrueType or OpenType program
/// selects glyphs through its <c>cmap</c> (§9.6.5.4), so with no named base its
/// codes have no names here (<see cref="BaseKind.FontProgram"/>) and callers keep
/// their cmap routes. A non-embedded TrueType other than Symbol or ZapfDingbats
/// keeps WinAnsi when it names no base: the references disagree (mutool and
/// pdftotext read StandardEncoding, Ghostscript WinAnsi), and symbolic faces
/// such as Wingdings are drawn by byte. A Type 3 font has no built-in encoding.</para>
///
/// <para><b>No name is .notdef.</b> A code no table names (<see cref="GlyphName"/>
/// null) draws nothing and advances by the face's .notdef width (#2208).</para>
/// </summary>
internal sealed class SimpleFontEncoding
{
    /// <summary>Where the names of codes without a <c>/Differences</c> entry come from.</summary>
    public enum BaseKind
    {
        WinAnsi,
        MacRoman,
        Standard,
        Symbol,
        ZapfDingbats,

        /// <summary>The embedded program's own encoding (names may be absent: TrueType, unreadable program).</summary>
        FontProgram,

        /// <summary>No base at all: a Type 3 font with only <c>/Differences</c>.</summary>
        None,
    }

    private readonly string?[] _baseNames;
    private readonly string?[] _names;
    private readonly bool[] _isDifference;
    private readonly bool _isType3;

    private SimpleFontEncoding(BaseKind kind, string?[] baseNames, Dictionary<int, string>? differences, bool isType3)
    {
        _isType3 = isType3;
        Base = kind;
        _baseNames = baseNames;
        _names = (string?[])baseNames.Clone();
        _isDifference = new bool[256];
        if (differences != null)
        {
            foreach (var (code, name) in differences)
            {
                if (code is < 0 or > 255) continue;
                _names[code] = name;
                _isDifference[code] = true;
            }
        }
        HasDifferences = differences is { Count: > 0 };
    }

    /// <summary>The base the font's codes fall back to.</summary>
    public BaseKind Base { get; }

    /// <summary>True when the font's <c>/Encoding</c> dictionary has <c>/Differences</c> entries.</summary>
    public bool HasDifferences { get; }

    /// <summary>The effective name of every code, 0-255 (null: .notdef).</summary>
    public IReadOnlyList<string?> Names => _names;

    /// <summary>The glyph name of <paramref name="code"/>, or null when nothing names it (.notdef).</summary>
    public string? GlyphName(int code) => code is >= 0 and < 256 ? _names[code] : null;

    /// <summary>The base encoding's name for <paramref name="code"/>, ignoring <c>/Differences</c>.</summary>
    public string? BaseGlyphName(int code) => code is >= 0 and < 256 ? _baseNames[code] : null;

    /// <summary>True when <c>/Differences</c> names <paramref name="code"/>.</summary>
    public bool IsDifference(int code) => code is >= 0 and < 256 && _isDifference[code];

    /// <summary>
    /// The base's name as the PDF spells it (<c>WinAnsiEncoding</c>, ...), for
    /// callers that still key tables by encoding name; null for a built-in
    /// program encoding or none.
    /// </summary>
    public string? BaseEncodingName => Base switch
    {
        BaseKind.WinAnsi => "WinAnsiEncoding",
        BaseKind.MacRoman => "MacRomanEncoding",
        BaseKind.Standard => "StandardEncoding",
        BaseKind.Symbol => "SymbolEncoding",
        BaseKind.ZapfDingbats => "ZapfDingbatsEncoding",
        _ => null,
    };

    /// <summary>
    /// The character a code means when no <c>/ToUnicode</c> says otherwise, from
    /// the same names: a <c>/Differences</c> name through the Adobe Glyph List
    /// (and Table D.6 in a ZapfDingbats font), a WinAnsi or MacRoman code
    /// through that table (so 0xA0 stays U+00A0, as extraction has always read
    /// it), any other base by its name. Null when the code names nothing or a
    /// name has no Unicode value: the caller decides what an unnamed code reads as.
    /// </summary>
    public string? Unicode(int code)
    {
        if (code is < 0 or > 255) return null;
        if (_isDifference[code])
            return NameToUnicode(_names[code]!);
        return BaseUnicode(code);
    }

    /// <summary>The character of <paramref name="code"/> under the base encoding alone.</summary>
    public string? BaseUnicode(int code)
    {
        if (code is < 0 or > 255) return null;
        switch (Base)
        {
            case BaseKind.WinAnsi:
                return _baseNames[code] == null ? null : WinAnsiEncoding.Decode(code).ToString();
            case BaseKind.MacRoman:
                // Table D.2 leaves fifteen high codes unassigned; they keep their
                // Mac OS Roman characters, as poppler reads them (#1831).
                return code is < 32 or 127 ? null : MacRomanEncoding.Decode(code).ToString();
            case BaseKind.ZapfDingbats:
                return ZapfDingbatsEncoding.Decode(code) is var c and not '\0' ? c.ToString() : null;
            default:
                return _baseNames[code] is { } name ? NameToUnicode(name) : null;
        }
    }

    /// <summary>A glyph name's character: Adobe Glyph List and its uniXXXX/uXXXX forms; Table D.6 names in ZapfDingbats.</summary>
    public string? NameToUnicode(string glyphName)
    {
        if (Base == BaseKind.ZapfDingbats && ZapfDingbatsEncoding.TryGetChar(glyphName, out var dingbat))
            return dingbat.ToString();
        // A Type 3 font names its own glyphs, and /a109 there is usually code 109, "m", not a dingbat.
        if (_isType3 && ZapfDingbatsEncoding.TryGetChar(glyphName, out _))
            return null;
        return GlyphNames.ToUnicode(glyphName);
    }

    /// <summary>
    /// The effective encoding of <paramref name="font"/>, or null for a font with
    /// no simple encoding (Type 0, or not a font dictionary).
    /// </summary>
    public static SimpleFontEncoding? Build(Func<PdfObject, PdfObject> resolve, PdfDictionary? font)
    {
        if (font == null) return null;
        var subtype = font.GetNameOrNull("Subtype");
        if (subtype is not ("Type1" or "MMType1" or "TrueType" or "Type3"))
            return null;

        var encoding = SafeResolve(resolve, font.GetOptional("Encoding"));
        string? baseName = encoding switch
        {
            PdfName n => n.Value,
            PdfDictionary d => d.GetNameOrNull("BaseEncoding"),
            _ => null,
        };
        var differences = encoding is PdfDictionary dict ? ParseDifferences(resolve, dict) : null;

        var (kind, names) = baseName switch
        {
            "WinAnsiEncoding" => (BaseKind.WinAnsi, Copy(WinAnsiEncoding.Names)),
            "MacRomanEncoding" => (BaseKind.MacRoman, Copy(MacRomanEncoding.Names)),
            "StandardEncoding" => (BaseKind.Standard, StandardEncoding.Copy()),
            _ => BuiltIn(resolve, font, subtype),
        };
        return new SimpleFontEncoding(kind, names, differences, subtype == "Type3");
    }

    /// <summary>Table 112: the base encoding when the font dictionary names none.</summary>
    private static (BaseKind, string?[]) BuiltIn(Func<PdfObject, PdfObject> resolve, PdfDictionary font, string subtype)
    {
        if (subtype == "Type3")
            return (BaseKind.None, new string?[256]);

        var descriptor = SafeResolve(resolve, font.GetOptional("FontDescriptor")) as PdfDictionary;
        var program = ProgramOf(resolve, descriptor);
        if (program != null)
        {
            if (subtype != "TrueType" && ReadProgramEncoding(program.Value) is { } programNames)
                return (BaseKind.FontProgram, programNames);
            // A Type 1 program whose encoding cannot be read is still a Type 1
            // program: StandardEncoding is the encoding a Latin-text program
            // built in (Annex D). TrueType and OpenType select through cmap.
            return program.Value.Kind == ProgramKind.Type1Like
                ? (BaseKind.Standard, StandardEncoding.Copy())
                : (BaseKind.FontProgram, new string?[256]);
        }

        switch (StandardFontFaces.SymbolicFace(font.GetNameOrNull("BaseFont")))
        {
            case StandardFontFaces.Symbolic.Symbol:
                return (BaseKind.Symbol, Copy(SymbolEncoding.Names));
            case StandardFontFaces.Symbolic.ZapfDingbats:
                return (BaseKind.ZapfDingbats, Copy(ZapfDingbatsEncoding.Names));
        }

        return subtype == "TrueType"
            ? (BaseKind.WinAnsi, Copy(WinAnsiEncoding.Names))
            : (BaseKind.Standard, StandardEncoding.Copy());
    }

    private enum ProgramKind { Type1Like, Other }

    private readonly record struct EmbeddedProgram(ProgramKind Kind, PdfStream Stream, bool IsCff);

    private static EmbeddedProgram? ProgramOf(Func<PdfObject, PdfObject> resolve, PdfDictionary? descriptor)
    {
        if (descriptor == null) return null;
        if (SafeResolve(resolve, descriptor.GetOptional("FontFile")) is PdfStream type1)
            return new EmbeddedProgram(ProgramKind.Type1Like, type1, IsCff: false);
        if (SafeResolve(resolve, descriptor.GetOptional("FontFile3")) is PdfStream ff3)
            return ff3.GetNameOrNull("Subtype") == "Type1C"
                ? new EmbeddedProgram(ProgramKind.Type1Like, ff3, IsCff: true)
                : new EmbeddedProgram(ProgramKind.Other, ff3, IsCff: false);
        if (SafeResolve(resolve, descriptor.GetOptional("FontFile2")) is PdfStream ff2)
            return new EmbeddedProgram(ProgramKind.Other, ff2, IsCff: false);
        return null;
    }

    private static string?[]? ReadProgramEncoding(EmbeddedProgram program)
    {
        if (program.Kind != ProgramKind.Type1Like) return null;
        try
        {
            return program.IsCff
                ? CffParser.Parse(program.Stream.DecodedData)?.BuiltInEncodingNames
                : Type1BuiltInEncoding.Parse(program.Stream.DecodedData);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }

    private static Dictionary<int, string>? ParseDifferences(Func<PdfObject, PdfObject> resolve, PdfDictionary encoding)
    {
        if (SafeResolve(resolve, encoding.GetOptional("Differences")) is not PdfArray diffs || diffs.Count == 0)
            return null;

        var map = new Dictionary<int, string>();
        var code = 0;
        foreach (var item in diffs)
        {
            switch (SafeResolve(resolve, item))
            {
                case PdfInteger i:
                    code = (int)i.Value;
                    break;
                case PdfReal r:
                    code = (int)r.Value;
                    break;
                case PdfName name:
                    map[code] = name.Value;
                    code++;
                    break;
            }
        }
        return map;
    }

    private static PdfObject? SafeResolve(Func<PdfObject, PdfObject> resolve, PdfObject? obj)
        => obj == null ? null : resolve(obj);

    private static string?[] Copy(IReadOnlyList<string?> names) => [.. names];
}
