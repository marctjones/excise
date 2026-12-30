using Excise.Core.Document;
using Excise.Objects.Filters;
using Excise.Objects.Primitives;

namespace Excise.Rendering.Fonts;

/// <summary>The font file a PDF embeds for a font, decoded, and how it has to be loaded.</summary>
internal sealed record EmbeddedFontProgram(
    EmbeddedFontProgram.Format Kind,
    byte[] Bytes,
    PdfDictionary Descriptor)
{
    internal enum Format
    {
        /// <summary><c>/FontFile</c> (Type 1 PostScript): FreeType loads PFA/PFB directly.</summary>
        Type1,

        /// <summary>
        /// <c>/FontFile2</c> (TrueType), or <c>/FontFile3</c> that is already
        /// SFNT-wrapped (OpenType): Skia loads it directly.
        /// </summary>
        Sfnt,

        /// <summary>
        /// <c>/FontFile3</c> with raw Type1C/CIDFontType0C (more common in modern
        /// PDFs): wrapped in a minimal OpenType container first.
        /// </summary>
        BareCff,
    }

    /// <summary>
    /// The program of <paramref name="font"/>, or null when it embeds none or
    /// its stream cannot be decoded; the substitute font is used then.
    /// </summary>
    internal static EmbeddedFontProgram? Find(PdfDocument document, ResolvedPdfFont font)
    {
        // Handle both simple and Type0 (CID) fonts: Type0 carries the embedded
        // file inside its /DescendantFonts[0]/FontDescriptor, not on itself.
        var descriptor = font.FontDescriptor
            ?? (PdfFontResolver.ResolveDescendantFont(font, document) is { } cidFont
                ? PdfFontResolver.ResolveDictionary(document, cidFont, "FontDescriptor")
                : null);
        if (descriptor == null) return null;

        PdfStream? File(string key)
            => descriptor.ResolveStream(document, key);

        if (File("FontFile") is { } type1)
            return Decode(type1, Format.Type1, descriptor);
        if (File("FontFile2") is { } trueType)
            return Decode(trueType, Format.Sfnt, descriptor);
        if (File("FontFile3") is { } openType)
            return Decode(
                openType,
                openType.ResolveName(document, "Subtype") is "Type1C" or "CIDFontType0C" ? Format.BareCff : Format.Sfnt,
                descriptor);
        return null;
    }

    /// <summary>
    /// Damage inside compressed data moves everything behind it, so a TrueType font's tables are not where it
    /// says, and its letters come out empty. The substitute font is better then. Either sign alone, a wrong
    /// checksum or another length than /Length1, is also seen in fonts that are as they should be.
    /// </summary>
    private static bool IsShifted(PdfStream stream, byte[] bytes, Format format)
        => format == Format.Sfnt
           && stream.GetDirectInt("Length1", bytes.Length) != bytes.Length
           && stream.Filters is ["FlateDecode" or "Fl"]
           && FlateFilterDecoder.FailsItsChecksum(stream.EncodedData);

    private static EmbeddedFontProgram? Decode(PdfStream stream, Format format, PdfDictionary descriptor)
    {
        try
        {
            return stream.DecodedData is { Length: > 0 } bytes && !IsShifted(stream, bytes, format)
                ? new EmbeddedFontProgram(format, bytes, descriptor)
                : null;
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            return null; // undecodable font file: the substitute font is used
        }
    }
}
