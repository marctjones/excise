using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Fonts;

/// <summary>What a TrueType font is, and which of its carriers the scrub owns.</summary>
internal static class FontGlyphTrueTypeDescriptor
{
    internal static void Describe(PdfDocument document, PdfDictionary font, FontGlyphInfo info)
    {
        var descriptor = font.ResolveDictionary(document, "FontDescriptor");
        if (descriptor == null) return;
        info.Program = descriptor.ResolveStream(document, "FontFile2");
        if (info.Program == null)
        {
            if (FontGlyphSupport.HasOtherProgram(document, descriptor)) info.Refusal = "its TrueType program is not a /FontFile2";
            return;
        }
        if (!FontGlyphSupport.Decoded(info.Program, out var program))
        {
            info.Refusal = "its font program could not be decoded";
            return;
        }
        var attribution = SimpleTrueTypeAttribution.Build(document, font, program, info.Unicode);
        if (attribution == null)
        {
            info.Refusal = "its font program's cmap could not be read";
            return;
        }
        info.GidsOf = (code, _) => attribution.GidsOf(code);
    }
}
