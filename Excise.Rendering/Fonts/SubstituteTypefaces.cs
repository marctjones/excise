using SkiaSharp;

namespace Excise.Rendering.Fonts;

/// <summary>
/// The face a font that embeds no usable program is drawn in: which one, by its
/// name and descriptor, from the system's fonts and the bundled ones.
/// </summary>
internal static class SubstituteTypefaces
{
    /// <summary>
    /// The substitute for <paramref name="baseFont"/>: the first of the steps below
    /// that applies. Their order is the rule.
    /// </summary>
    internal static SKTypeface GetTypeface(
        string baseFont,
        bool suppressSyntheticStyleForMissingType0 = false,
        IEnumerable<int>? requiredCodePoints = null,
        SubstituteFontTraits? traits = null)
    {
        // PDF subset fonts wear a 6-letter+'+' prefix (e.g. GFEDCB+MyriadPro-Semibold).
        // Strip it before matching — otherwise even "ZapfDingbats" subsets fall
        // through to Sans-Serif and the glyphs come out as missing-glyph boxes.
        var bareName = StripSubsetPrefix(baseFont);
        var style = traits is { } t ? StyleOf(t.Bold, t.Italic) // #2241: descriptor and name together
            : suppressSyntheticStyleForMissingType0 ? SKFontStyle.Normal
            : StyleNamedBy(bareName);
        var useBundled = !suppressSyntheticStyleForMissingType0;

        // 1. A standard font, or a family whose name starts like one.
        if (StandardFamilyNamedBy(bareName) is { } standard)
            return StandardFace(standard, style, requiredCodePoints, useBundled);

        // 2. A symbol font.
        if (Starts(bareName, "Symbol"))
            return SymbolFace(style, InstalledFace);
        if (IsDingbatFamilyName(bareName))
            return bareName.Contains("Dingbat") ? ZapfDingbatsFace(style) : DingbatFace(style);

        // 3. The family itself, when a text font names one that is installed.
        var textTraits = traits is { Symbolic: false } ? traits : null;
        if (textTraits != null && InstalledFamilyFace(bareName, style, requiredCodePoints) is { } installed)
            return installed;

        // 4. A condensed face for a condensed font.
        if (IsCondensedFontName(bareName) || textTraits is { Condensed: true })
            return CondensedFace(style);

        // 5. #2241: an unknown text family takes the standard face of its class
        // (ISO 32000-2 §9.8.2 FixedPitch and Serif flags), through the same
        // system-or-bundled choice as the standard fonts, so the substitute is
        // a Helvetica-, Times- or Courier-metric face on every OS. Each glyph
        // is then fitted to its /Widths entry (SubstituteGlyphScale).
        if (textTraits is { } text)
            return StandardFace(StandardFamilyOfClass(text), style, requiredCodePoints, useBundled);

        // 6. Whatever the system calls sans-serif.
        return GetTypefaceFromFamily("Sans-Serif", style);
    }

    private static SKFontStyle StyleOf(bool bold, bool italic)
        => bold && italic ? SKFontStyle.BoldItalic
            : bold ? SKFontStyle.Bold
            : italic ? SKFontStyle.Italic
            : SKFontStyle.Normal;

    private static SKFontStyle StyleNamedBy(string bareName)
    {
        var italic = bareName.Contains("Italic") || bareName.Contains("Oblique") || bareName.Contains("Ital");
        if (bareName.Contains("Bold") || bareName.Contains("Medi"))
            return StyleOf(bold: true, italic);
        // A semibold italic is drawn upright.
        return bareName.Contains("Semibold") ? SKFontStyle.Bold : StyleOf(bold: false, italic);
    }

    /// <summary>
    /// The standard family a base font name means. Allows both exact and prefix
    /// matches so family-named subsets route to the right system substitute.
    /// </summary>
    private static BundledStandardFonts.Family? StandardFamilyNamedBy(string bareName)
    {
        foreach (var (prefix, family) in StandardFamilyPrefixes)
        {
            if (Starts(bareName, prefix))
                return Starts(bareName, "LiberationSansNarrow") ? null : family;
        }

        return null;
    }

    private static readonly (string Prefix, BundledStandardFonts.Family Family)[] StandardFamilyPrefixes =
    [
        ("Helvetica", BundledStandardFonts.Family.Helvetica),
        ("Arial", BundledStandardFonts.Family.Helvetica),
        ("NimbusSanL", BundledStandardFonts.Family.Helvetica),
        ("LiberationSans", BundledStandardFonts.Family.Helvetica),
        ("Times", BundledStandardFonts.Family.Times),
        ("NimbusRomNo9L", BundledStandardFonts.Family.Times),
        ("LiberationSerif", BundledStandardFonts.Family.Times),
        ("Bookman", BundledStandardFonts.Family.Times),
        ("Courier", BundledStandardFonts.Family.Courier),
        ("NimbusMonL", BundledStandardFonts.Family.Courier),
        ("LiberationMono", BundledStandardFonts.Family.Courier),
        ("CMTT", BundledStandardFonts.Family.Courier),
    ];

    private static BundledStandardFonts.Family StandardFamilyOfClass(SubstituteFontTraits traits)
        => traits.FixedPitch ? BundledStandardFonts.Family.Courier
            : traits.Serif ? BundledStandardFonts.Family.Times
            : BundledStandardFonts.Family.Helvetica;

    private static SKTypeface StandardFace(
        BundledStandardFonts.Family standard,
        SKFontStyle style,
        IEnumerable<int>? requiredCodePoints,
        bool useBundled)
    {
        var family = standard switch
        {
            BundledStandardFonts.Family.Times => "Times New Roman",
            BundledStandardFonts.Family.Courier => "Courier New",
            _ => "Helvetica",
        };
        var system = GetTypefaceFromFamily(family, style);
        system = PreferClassicFace(family, system, style, (name, st) =>
        {
            var face = GetTypefaceFromFamily(name, st);
            return (face, face.FamilyName);
        });
        return useBundled ? ChooseStandardFace(standard, system, style, requiredCodePoints) : system;
    }

    /// <summary>
    /// The system's Symbol, or a face with the Greek letters and the mathematical signs of one (#2829).
    /// With neither, the bundled face still draws the Greek letters, which are most of what Symbol is
    /// used for. <paramref name="lookup"/> is the font-manager query, injectable for tests.
    /// </summary>
    internal static SKTypeface SymbolFace(SKFontStyle style, Func<string, SKFontStyle, SKTypeface?> lookup)
    {
        foreach (var family in SymbolFamilies)
        {
            var face = lookup(family, style);
            // A system without the family may answer with a text face, or with none. Symbol itself is taken
            // as it is: its characters can sit in private use. Others must have the characters: "Standard
            // Symbols PS", which many Linux systems give for Symbol, can hold them in the places of Latin letters.
            if (face != null && (face.FamilyName == "Symbol" || HasGlyphCoverage(face, SymbolSample)))
                return face;
        }

        return BundledStandardFonts.Get(BundledStandardFonts.Family.Times, IsBold(style), IsItalic(style))
            ?? AnyFace(style);
    }

    private static readonly char[] SymbolSample = ['Α', 'π', '∑', '∈', '≤', '∀'];

    private static readonly string[] SymbolFamilies =
    [
        "Symbol",
        "Standard Symbols PS",
        "OpenSymbol",
        "DejaVu Sans",
        "FreeSerif",
        "STIX Two Math",
        "Cambria Math",
        "Noto Sans Math",
    ];

    /// <summary>
    /// ZapfDingbats itself or URW's copy of it, else a symbol font that has its characters. Some have only
    /// the card suits and check marks (OpenSymbol), and drew the stars and quotation marks as empty boxes.
    /// </summary>
    private static SKTypeface ZapfDingbatsFace(SKFontStyle style)
    {
        foreach (var family in new[] { "Zapf Dingbats", "ZapfDingbats", UrwDingbats })
        {
            if (InstalledFace(family, style) is { } face
                && (HasGlyphCoverage(face, ZapfDingbatsSample) || HasDingbatsAtTheirCodes(face)))
                return face;
        }

        return GetTypefaceWithGlyphCoverage(style, ZapfDingbatsSample, SymbolFontFamilies);
    }

    private const string UrwDingbats = "D050000L";

    /// <summary>
    /// The OpenType file of URW's font gives its glyphs no characters. They sit at the codes of the
    /// ZapfDingbats encoding, in the places of Latin letters.
    /// </summary>
    internal static bool HasDingbatsAtTheirCodes(SKTypeface face)
        => face.FamilyName == UrwDingbats && !HasGlyphCoverage(face, ['✔']) && HasGlyphCoverage(face, ['4']);

    // Characters from every part of the ZapfDingbats encoding.
    private static readonly char[] ZapfDingbatsSample =
        ['✔', '✘', '♠', '♥', '♦', '♣', '✁', '✎', '★', '✩', '✳', '❄', '●', '■', '▲', '❜', '❞', '❤', '①', '❿', '➔', '➾'];

    /// <summary>For Wingdings, whose characters no other font has at the same codes.</summary>
    private static SKTypeface DingbatFace(SKFontStyle style)
        => GetTypefaceWithGlyphCoverage(
            style,
            ['✔', '✘', '♠', '♥', '♦', '♣'],
            ["Zapf Dingbats", "ZapfDingbats", .. SymbolFontFamilies]);

    private static readonly string[] SymbolFontFamilies =
    [
        "Apple Symbols",
        "Noto Sans Symbols2",
        "Noto Sans Symbols",
        "Segoe UI Symbol",
        "OpenSymbol",
        "Symbola",
        "DejaVu Sans",
    ];

    private static SKTypeface CondensedFace(SKFontStyle style)
        => GetTypefaceWithGlyphCoverage(
            style,
            ['A', 'a', 'e', 'i', 'n', 't'],
            "Avenir Next Condensed",
            "Arial Narrow",
            "Helvetica Condensed",
            "Helvetica Neue Condensed",
            "Liberation Sans Narrow",
            "Nimbus Sans Narrow",
            "Noto Sans Condensed",
            "DejaVu Sans Condensed",
            "Arial");

    /// <summary>
    /// #2191: a Latin standard font keeps the system face when the system has an
    /// accepted match for its family, and falls back to the bundled Liberation face
    /// when it does not, unless the font can reach a character the bundled face
    /// lacks (the system cascade may draw it). Not used for a missing Type0 font: it
    /// is not a standard font, and its text is often outside Latin.
    /// </summary>
    internal static SKTypeface ChooseStandardFace(
        BundledStandardFonts.Family family,
        SKTypeface system,
        SKFontStyle style,
        IEnumerable<int>? requiredCodePoints)
    {
        if (BundledStandardFonts.IsAcceptedSystemMatch(family, system.FamilyName))
            return system;

        var bundled = BundledStandardFonts.Get(family, IsBold(style), IsItalic(style));
        if (bundled == null
            || (requiredCodePoints != null && !BundledStandardFonts.Covers(bundled, requiredCodePoints)))
            return system;

        // The rejected system face is not disposed: SkiaSharp hands back the same
        // wrapper for a typeface the platform caches, which another font may be
        // drawing with.
        return bundled;
    }

    /// <summary>
    /// The characters a non-embedded simple font can produce: its encoding table
    /// (a /Differences dictionary, or the named base encoding) and its /ToUnicode
    /// values. Null when the font uses its built-in StandardEncoding, which the
    /// bundled faces cover (#2191).
    /// </summary>
    internal static IEnumerable<int>? CodePointsReachableBy(
        char[]? codeToUnicode,
        string? encodingName,
        IReadOnlyDictionary<int, string>? toUnicodeMap)
    {
        var table = codeToUnicode
            ?? (encodingName != null && encodingName != "StandardEncoding"
                ? FontEncodingMaps.BuildBaseEncodingTable(encodingName)
                : null);
        if (table == null && (toUnicodeMap == null || toUnicodeMap.Count == 0))
            return null;

        var codePoints = new HashSet<int>();
        if (table != null)
        {
            foreach (var c in table)
            {
                if (c != '\0')
                    codePoints.Add(c);
            }
        }

        if (toUnicodeMap != null)
        {
            foreach (var text in toUnicodeMap.Values)
            {
                foreach (var rune in text.EnumerateRunes())
                    codePoints.Add(rune.Value);
            }
        }

        return codePoints;
    }

    private static Dictionary<string, string>? _installedFamilies;

    /// <summary>
    /// #2522: builds the installed-family table on a background thread, so the
    /// first page that names a non-embedded font does not enumerate the system's
    /// fonts inside its render. The app calls this once at start-up; a render
    /// that needs the table before it is ready builds it, or waits for this one
    /// under the same lock, as it did before. Reads local font files only.
    /// </summary>
    internal static void WarmInstalledFontFamiliesInBackground()
        => ThreadPool.UnsafeQueueUserWorkItem(
            static _ =>
            {
                try
                {
                    lock (FontManagerLock.Instance)
                        LoadInstalledFamiliesLocked();
                }
                catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
                {
                    // The render builds the table itself on first use.
                }
            },
            state: null);

    /// <summary>The installed-family table; the caller holds <c>FontManagerLock.Instance</c>.</summary>
    private static Dictionary<string, string> LoadInstalledFamiliesLocked()
    {
        if (_installedFamilies != null)
            return _installedFamilies;

        var families = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var family in SKFontManager.Default.GetFontFamilies())
            families.TryAdd(NormalizeFamilyName(family), family);
        _installedFamilies = families;
        return families;
    }

    /// <summary>
    /// #2241: the installed face of the family a non-embedded font names
    /// (<c>Verdana,Bold</c> → Verdana Bold), matched on the family part of the
    /// base name with spaces and case ignored, in the requested weight and slant.
    /// Null when no installed family has that name or it lacks the style, and the
    /// caller synthesises a substitute from the descriptor. Layout does not depend
    /// on it: glyphs are placed at the PDF's /Widths whichever face draws them.
    /// </summary>
    private static SKTypeface? InstalledFamilyFace(string bareName, SKFontStyle style, IEnumerable<int>? requiredCodePoints)
    {
        var cut = bareName.IndexOfAny([',', '-']);
        var wanted = NormalizeFamilyName(cut > 0 ? bareName[..cut] : bareName);
        if (wanted.Length == 0)
            return null;

        SKTypeface? typeface;
        lock (FontManagerLock.Instance)
        {
            if (!LoadInstalledFamiliesLocked().TryGetValue(wanted, out var installedName))
                return null;

            // A rejected face is not disposed: SkiaSharp may hand back a cached wrapper.
            typeface = SKTypeface.FromFamilyName(installedName, style);
            if (typeface == null
                || NormalizeFamilyName(typeface.FamilyName) != wanted
                || (style.Weight >= (int)SKFontStyleWeight.SemiBold) != (typeface.FontWeight >= (int)SKFontStyleWeight.SemiBold)
                || (style.Slant != SKFontStyleSlant.Upright) != (typeface.FontSlant != SKFontStyleSlant.Upright))
                return null;
        }

        // Covers takes the same lock itself.
        return requiredCodePoints == null || BundledStandardFonts.Covers(typeface, requiredCodePoints) ? typeface : null;
    }

    private static string NormalizeFamilyName(string name)
        => name.Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();

    private static bool IsCondensedFontName(string fontName)
        => fontName.Contains("Condensed", StringComparison.OrdinalIgnoreCase)
           || fontName.Contains("Compressed", StringComparison.OrdinalIgnoreCase)
           || fontName.Contains("Narrow", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Poppler on macOS draws Apple's classic "Times"/"Courier" for the standard fonts,
    /// so ask for those before "Times New Roman"/"Courier New". Skia silently substitutes
    /// when a family is absent, so only a face whose reported family name really is the classic
    /// family counts; otherwise <paramref name="system"/> (the "... New" face) stays.
    /// <paramref name="lookup"/> is the font-manager query, injectable for tests.
    /// </summary>
    internal static SKTypeface PreferClassicFace(
        string family,
        SKTypeface system,
        SKFontStyle style,
        Func<string, SKFontStyle, (SKTypeface Face, string? FamilyName)> lookup)
    {
        var classic = family switch
        {
            "Times New Roman" => "Times",
            "Courier New" => "Courier",
            _ => null,
        };
        if (classic == null)
            return system;

        var (face, familyName) = lookup(classic, style);
        return string.Equals(familyName, classic, StringComparison.OrdinalIgnoreCase) ? face : system;
    }

    private static bool IsBold(SKFontStyle style) => style.Weight >= (int)SKFontStyleWeight.Bold;

    private static bool IsItalic(SKFontStyle style) => style.Slant != SKFontStyleSlant.Upright;

    private static SKTypeface? InstalledFace(string family, SKFontStyle style)
    {
        lock (FontManagerLock.Instance)
            return SKTypeface.FromFamilyName(family, style);
    }

    private static SKTypeface GetTypefaceFromFamily(string family, SKFontStyle style)
        => InstalledFace(family, style) ?? AnyFace(style);

    /// <summary>
    /// For a system that has no face for a name, nor for sans-serif. Its default is then a face without
    /// a single glyph, which drew the text as nothing at all (#2829).
    /// </summary>
    internal static SKTypeface AnyFace(SKFontStyle style)
    {
        lock (FontManagerLock.Instance)
        {
            if (SKTypeface.Default is { GlyphCount: > 0 } system)
                return system;
        }

        return BundledStandardFonts.Get(BundledStandardFonts.Family.Helvetica, IsBold(style), IsItalic(style))
            ?? SKTypeface.Default;
    }

    /// <summary>
    /// The first of the families that has every wanted character, or the one with the most of them.
    /// </summary>
    private static SKTypeface GetTypefaceWithGlyphCoverage(
        SKFontStyle style,
        char[] wantedGlyphs,
        params string[] familyNames)
    {
        lock (FontManagerLock.Instance)
        {
            SKTypeface? best = null;
            var most = 0;
            foreach (var familyName in familyNames)
            {
                var typeface = SKTypeface.FromFamilyName(familyName, style);
                if (typeface == null)
                    continue;

                var covered = CoveredCount(typeface, wantedGlyphs);
                if (covered == wantedGlyphs.Length)
                    return typeface;
                if (covered > most)
                    (best, most) = (typeface, covered);
            }

            return best ?? SKTypeface.FromFamilyName("Sans-Serif", style) ?? AnyFace(style);
        }
    }

    private static bool HasGlyphCoverage(SKTypeface typeface, IReadOnlyList<char> chars)
        => CoveredCount(typeface, chars) == chars.Count;

    private static int CoveredCount(SKTypeface typeface, IReadOnlyList<char> chars)
    {
        using var font = new SKFont(typeface, 12f);
        return chars.Count(c => font.GetGlyph(c) != 0);
    }

    internal static string StripSubsetPrefix(string baseFont)
        => baseFont.Length >= 8 && baseFont[6] == '+' ? baseFont[7..] : baseFont;

    internal static bool IsSymbolFamilyName(string bareName)
        => Starts(bareName, "Symbol") || IsDingbatFamilyName(bareName);

    private static bool IsDingbatFamilyName(string bareName)
        => bareName.Contains("Dingbat") || bareName.Contains("Wingding");

    private static bool Starts(string s, string prefix) =>
        s.StartsWith(prefix, StringComparison.Ordinal);
}
