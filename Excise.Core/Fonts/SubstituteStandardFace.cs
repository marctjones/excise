using Excise.Core.Primitives;

namespace Excise.Core.Fonts;

/// <summary>
/// The standard-14 face whose metrics price a non-embedded simple font that is
/// not one of the 14 and has no <c>/Widths</c> (Tahoma, Monaco, Georgia written
/// without a width table). ISO 32000-2 §9.8 lets a processor "select a similar
/// font" from the font's name and descriptor; this follows MuPDF, the reference
/// the redaction and extraction gates compare against, and every rule below was
/// checked against <c>mutool draw -F stext</c> and <c>pdftotext -bbox</c>:
///
/// <list type="bullet">
///   <item>No /FontDescriptor: Times-Roman, whatever the name says. MuPDF
///     (<c>pdf_load_builtin_font</c>) and Poppler (default flags Serif) agree;
///     pdf.js issue18099_reduced (Tahoma) and issue2391-2 (Monaco) are the
///     corpus cases.</item>
///   <item>With a descriptor: FixedPitch (bit 1) selects Courier, else Serif
///     (bit 2) Times, else Helvetica (<c>pdf_load_substitute_font</c>). Poppler
///     agrees.</item>
///   <item>With a descriptor, bold when the name says Bold or ForceBold (bit 19)
///     is set, and italic when the name says Italic or Oblique or the Italic flag
///     (bit 7) is set, as MuPDF reads them. /FontWeight and /StemV are not
///     consulted: neither reference widens a glyph for them.</item>
/// </list>
///
/// <para>Before this the walker priced every such glyph at a flat 600, which on
/// Times-like text is a quarter to a third too wide, so extraction, search and
/// redaction boxes drifted along the line away from the ink.</para>
/// </summary>
internal static class SubstituteStandardFace
{
    private const int FixedPitchFlag = 1 << 0;
    private const int SerifFlag = 1 << 1;
    private const int ItalicFlag = 1 << 6;
    private const int ForceBoldFlag = 1 << 18;

    /// <summary>
    /// The standard-14 /BaseFont name to price <paramref name="baseFont"/> by, given
    /// its resolved /FontDescriptor (null when the font has none).
    /// </summary>
    public static string For(string baseFont, PdfDictionary? descriptor, Func<PdfObject, PdfObject> resolve)
    {
        if (descriptor == null)
            return "Times-Roman";

        var name = baseFont.Length > 7 && baseFont[6] == '+' ? baseFont[7..] : baseFont;
        var flags = descriptor.GetOptional("Flags") is { } f && resolve(f).TryGetNumber(out var n) ? (int)n : 0;
        var fixedPitch = (flags & FixedPitchFlag) != 0;
        var serif = (flags & SerifFlag) != 0;
        var bold = name.Contains("Bold", StringComparison.Ordinal) || (flags & ForceBoldFlag) != 0;
        var italic = name.Contains("Italic", StringComparison.Ordinal) || name.Contains("Oblique", StringComparison.Ordinal)
                     || (flags & ItalicFlag) != 0;

        if (fixedPitch)
            return (bold, italic) switch
            {
                (true, true) => "Courier-BoldOblique",
                (true, false) => "Courier-Bold",
                (false, true) => "Courier-Oblique",
                _ => "Courier",
            };
        if (serif)
            return (bold, italic) switch
            {
                (true, true) => "Times-BoldItalic",
                (true, false) => "Times-Bold",
                (false, true) => "Times-Italic",
                _ => "Times-Roman",
            };
        return (bold, italic) switch
        {
            (true, true) => "Helvetica-BoldOblique",
            (true, false) => "Helvetica-Bold",
            (false, true) => "Helvetica-Oblique",
            _ => "Helvetica",
        };
    }
}
