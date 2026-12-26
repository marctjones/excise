using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>What a Type 3 font is, and which of its carriers the scrub owns.</summary>
internal static class FontGlyphType3Descriptor
{
    internal static void Describe(PdfDocument document, PdfDictionary font, FontGlyphInfo info)
    {
        // The walker and renderer select a procedure by the code's /Encoding name.
        var names = SimpleFontEncoding.Build(document.Resolve, font);
        if (names == null || document.Resolve(font.GetOptional("CharProcs") ?? PdfNull.Instance) is not PdfDictionary procs)
        {
            info.Refusal = "its Type3 glyph procedures or encoding could not be read";
            return;
        }
        info.CharProcs = procs;
        info.ProcName = names.GlyphName;
    }
}
