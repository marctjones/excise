using System.Linq;
using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>What a Type 1 or MMType1 font is, and which of its carriers the scrub owns.</summary>
internal static class FontGlyphType1Descriptor
{
    internal static void Describe(PdfDocument document, PdfDictionary font, FontGlyphInfo info, string subtype)
    {
        var descriptor = document.Resolve(font.GetOptional("FontDescriptor") ?? PdfNull.Instance) as PdfDictionary;
        if (descriptor == null) return;
        var fontFile = document.Resolve(descriptor.GetOptional("FontFile") ?? PdfNull.Instance) as PdfStream;
        if (fontFile == null && document.Resolve(descriptor.GetOptional("FontFile3") ?? PdfNull.Instance) is PdfStream fontFile3
            && fontFile3.GetNameOrNull("Subtype") == "Type1C")
        {
            fontFile = fontFile3;
            info.ProgramIsBareCff = true;
        }
        if (fontFile == null)
        {
            if (FontGlyphSupport.HasOtherProgram(document, descriptor))
                info.Refusal = $"its embedded {subtype} program is neither a /FontFile nor a /Type1C one";
            return;
        }
        if (subtype == "MMType1")
        {
            info.Refusal = "its embedded MMType1 program is not edited by the redaction";
            return;
        }
        info.Program = fontFile;
        info.Length1 = FontGlyphSupport.IntOf(document, fontFile, "Length1");
        info.Length2 = FontGlyphSupport.IntOf(document, fontFile, "Length2");
        if (!FontGlyphSupport.Decoded(fontFile, out var program))
        {
            info.Refusal = "its font program could not be decoded";
            return;
        }
        string? why = null;
        string?[]? builtIn;
        Type1GlyphEditor.Glyphs? glyphs;
        if (info.ProgramIsBareCff)
        {
            glyphs = CffGlyphEditor.ReadNamedGlyphs(program, out builtIn);
            if (glyphs == null) why = "its CFF program is not name-keyed or could not be read";
        }
        else
        {
            glyphs = Type1GlyphEditor.ReadGlyphs(program, info.Length1, info.Length2, out why);
            builtIn = Type1BuiltInEncoding.Parse(program);
        }
        var encoding = SimpleFontEncoding.Build(document.Resolve, font);
        if (glyphs == null || encoding == null)
        {
            info.Refusal = why ?? "its encoding could not be read";
            return;
        }
        info.Type1 = glyphs;
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < glyphs.Names.Count; i++) index.TryAdd(glyphs.Names[i], i);
        // A code's glyph is the one its effective encoding names; the
        // program's own encoding is the other reading a viewer may use.
        info.GidsOf = (code, _) =>
            new[] { encoding.GlyphName(code), code is >= 0 and < 256 ? builtIn?[code] : null }
                .Where(n => n != null && index.ContainsKey(n)).Select(n => index[n!]).Distinct().ToArray();
    }
}
