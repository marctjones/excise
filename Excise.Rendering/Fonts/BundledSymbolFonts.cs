using Excise.Fonts;
using SkiaSharp;

namespace Excise.Rendering.Fonts;

/// <summary>
/// The standard PDF fonts Symbol and ZapfDingbats for a computer that has neither: Foxit's, from PDFium.
/// They have every character of the standard ones, at the same widths. Loaded once and never disposed, like
/// the faces of <see cref="BundledStandardFonts"/>.
/// </summary>
internal static class BundledSymbolFonts
{
    private static readonly Lazy<SKTypeface?> LoadedSymbol = new(() => Load("FoxitSymbol"));
    private static readonly Lazy<SKTypeface?> LoadedDingbats = new(() => Load("FoxitDingbats"));

    internal static SKTypeface? Symbol => Loaded(LoadedSymbol);

    internal static SKTypeface? Dingbats => Loaded(LoadedDingbats);

    private static SKTypeface? Loaded(Lazy<SKTypeface?> face)
    {
        // The lock first: a caller may hold it, and Load needs it too.
        lock (FontManagerLock.Instance)
            return face.Value;
    }

    private static SKTypeface? Load(string name)
    {
        using var stream = typeof(StandardFontFaces).Assembly.GetManifestResourceStream($"SymbolFonts/{name}.cff");
        if (stream == null)
            return null;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var program = buffer.ToArray();
        if (CffParser.Parse(program) is not { } cff)
            return null;

        // The program names its glyphs. Windows and macOS need a font file around it that maps characters.
        var wrapped = CffToOpenType.Wrap(program, cff.NumGlyphs, new CffToOpenType.PdfFontInfo
        {
            PsName = name,
            XMin = cff.XMin,
            YMin = cff.YMin,
            XMax = cff.XMax,
            YMax = cff.YMax,
            UnitsPerEm = (ushort)cff.UnitsPerEm,
            UnicodeToGlyph = CharactersOf(cff),
            GlyphWidths = cff.AdvanceWidths.Select((width, glyph) => (width, glyph)).ToDictionary(g => g.glyph, g => (ushort)g.width),
        });
        using var data = SKData.CreateCopy(wrapped);
        return SKTypeface.FromData(data);
    }

    private static Dictionary<char, int> CharactersOf(CffParser.CffFontInfo cff)
    {
        var glyphOf = new Dictionary<char, int>();
        foreach (var (name, glyph) in cff.GlyphNameToIndex)
        {
            if (ZapfDingbatsEncoding.TryGetChar(name, out var character))
                glyphOf[character] = glyph;
            else if (GlyphNames.ToUnicode(name) is [var only])
                glyphOf[only] = glyph;
        }

        // The names Omega, Delta and mu stand for the ohm, increment and micro signs; text can have the letters.
        foreach (var (sign, letter) in new[] { ('\u2126', '\u03A9'), ('\u2206', '\u0394'), ('\u00B5', '\u03BC') })
        {
            if (glyphOf.TryGetValue(sign, out var glyph))
                glyphOf.TryAdd(letter, glyph);
            else if (glyphOf.TryGetValue(letter, out glyph))
                glyphOf[sign] = glyph;
        }

        return glyphOf;
    }
}
