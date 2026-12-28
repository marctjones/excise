using Excise.Core.Document;
using Excise.Core.Primitives;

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
            => descriptor.GetOptional(key) is { } value ? document.Resolve(value) as PdfStream : null;

        if (File("FontFile") is { } type1)
            return Decode(type1, Format.Type1, descriptor);
        if (File("FontFile2") is { } trueType)
            return Decode(trueType, Format.Sfnt, descriptor);
        if (File("FontFile3") is { } openType)
            return Decode(
                openType,
                openType.GetNameOrNull("Subtype") is "Type1C" or "CIDFontType0C" ? Format.BareCff : Format.Sfnt,
                descriptor);
        return null;
    }

    private static EmbeddedFontProgram? Decode(PdfStream stream, Format format, PdfDictionary descriptor)
    {
        try
        {
            return stream.DecodedData is { Length: > 0 } bytes
                ? new EmbeddedFontProgram(format, bytes, descriptor)
                : null;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return null; // undecodable font file: the substitute font is used
        }
    }
}
