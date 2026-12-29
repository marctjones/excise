using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Rendering.Fonts;

internal static class PdfFontResolver
{
    public static ResolvedPdfFont Resolve(string resourceName, PdfDictionary? fontDictionary, PdfDocument? document = null)
    {
        var subtype = fontDictionary?.ResolveName(document, "Subtype") ?? string.Empty;
        var baseFont = fontDictionary?.ResolveName(document, "BaseFont") ?? "Helvetica";
        var encodingDictionary = fontDictionary != null
            ? ResolveAs<PdfDictionary>(document, fontDictionary.GetOptional("Encoding"))
            : null;
        var isSimple = subtype is "Type1" or "MMType1" or "TrueType";
        var simpleEncoding = isSimple
            ? SimpleFontEncoding.Build(document != null ? document.Resolve : static o => o, fontDictionary)
            : null;
        var encodingName = fontDictionary?.ResolveName(document, "Encoding")
                           ?? encodingDictionary?.ResolveName(document, "BaseEncoding")
                           ?? simpleEncoding?.BaseEncodingName
                           ?? "WinAnsiEncoding";

        float[]? widths = null;
        var firstChar = 0;
        var missingWidth = 0f;
        PdfDictionary? descriptor = null;
        IReadOnlyDictionary<int, string>? toUnicodeMap = null;
        if (fontDictionary != null)
        {
            var widthsArray = ResolveAs<PdfArray>(document, fontDictionary.GetOptional("Widths"));
            if (widthsArray != null && widthsArray.Count > 0)
            {
                firstChar = fontDictionary.ResolveInt(document, "FirstChar", 0);
                widths = new float[widthsArray.Count];
                // As ContentStreamWalker.GetCharWidth, or ink leaves the place redaction puts it.
                var undefined = ResolveAs<PdfDictionary>(document, fontDictionary.GetOptional("FontDescriptor"))
                    ?.ResolveNumber(document, "MissingWidth", 0) ?? 0;
                for (var i = 0; i < widthsArray.Count; i++)
                    widths[i] = (float)widthsArray.NumberAt(i, document, undefined);
            }
            else if (isSimple && SimpleFontWidths.HasStandardMetrics(baseFont)
                     && !HasProgramAdvances(document, fontDictionary))
            {
                // A standard-14 face with no /Widths (ISO 32000-2 §9.6.2.2: the
                // reader supplies the AFM metrics). The table is the walker's own
                // rung (SimpleFontWidths), so the ink lands where selection and
                // redaction place each glyph, Tc and Tw included, whatever the
                // font type (§9.4.4; #2216: TrueType Arial was left out). Type 3
                // is excluded by isSimple: its widths are its CharProcs' d0/d1,
                // and /BaseFont defaults to "Helvetica" above. Fonts whose
                // embedded TrueType or CFF program gives advances are left to it,
                // as the walker prefers them too (#1102, #1148).
                var missing = ResolveAs<PdfDictionary>(document, fontDictionary.GetOptional("FontDescriptor"))
                    ?.ResolveNumber(document, "MissingWidth", 0) ?? 0;
                firstChar = 0;
                widths = new float[256];
                for (var code = 0; code < 256; code++)
                    widths[code] = (float)SimpleFontWidths.WithoutWidthsArray(baseFont, missing, simpleEncoding, code);
            }

            descriptor = ResolveAs<PdfDictionary>(document, fontDictionary.GetOptional("FontDescriptor"));
            if (descriptor != null)
                missingWidth = (float)descriptor.ResolveNumber(document, "MissingWidth", 0);

            toUnicodeMap = TryLoadToUnicodeMap(fontDictionary, document);
        }

        return new ResolvedPdfFont(
            resourceName,
            fontDictionary,
            subtype,
            baseFont,
            encodingName,
            encodingDictionary,
            toUnicodeMap,
            widths,
            firstChar,
            missingWidth,
            descriptor);
    }

    public static PdfDictionary? ResolveDescendantFont(ResolvedPdfFont font, PdfDocument document)
    {
        if (font.Dictionary == null)
            return null;

        var descendants = ResolveAs<PdfArray>(document, font.Dictionary.GetOptional("DescendantFonts"));
        return descendants is { Count: > 0 }
            ? ResolveAs<PdfDictionary>(document, descendants[0])
            : null;
    }

    public static PdfArray? ResolveArray(PdfDocument document, PdfDictionary dictionary, string key)
        => ResolveAs<PdfArray>(document, dictionary.GetOptional(key));

    public static PdfDictionary? ResolveDictionary(PdfDocument document, PdfDictionary dictionary, string key)
        => ResolveAs<PdfDictionary>(document, dictionary.GetOptional(key));

    private static T? ResolveAs<T>(PdfDocument? document, PdfObject? obj)
        where T : PdfObject
    {
        if (obj == null)
            return null;

        var resolved = document != null ? document.Resolve(obj) : obj;
        return resolved as T;
    }

    // The walker's /FontFile2 and /FontFile3 width rungs (#1102, #1148) come
    // before the standard-14 one; a font carrying either is priced by them.
    private static bool HasProgramAdvances(PdfDocument? document, PdfDictionary fontDictionary)
    {
        var descriptor = ResolveAs<PdfDictionary>(document, fontDictionary.GetOptional("FontDescriptor"));
        return descriptor != null
            && (descriptor.GetOptional("FontFile2") != null || descriptor.GetOptional("FontFile3") != null);
    }

    private static IReadOnlyDictionary<int, string>? TryLoadToUnicodeMap(
        PdfDictionary fontDictionary,
        PdfDocument? document)
    {
        var toUnicodeObj = fontDictionary.GetOptional("ToUnicode");
        if (toUnicodeObj == null)
            return null;

        try
        {
            return ResolveAs<PdfStream>(document, toUnicodeObj) is { } stream
                ? ToUnicodeCMapParser.Parse(stream.DecodedData)
                : null;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }
}
