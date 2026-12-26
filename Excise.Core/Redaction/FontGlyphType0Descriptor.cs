using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>What a Type 0 font is, and which of its carriers the scrub owns.</summary>
internal static class FontGlyphType0Descriptor
{
    internal static void Describe(PdfDocument document, PdfDictionary font, FontGlyphInfo info)
    {
        info.IsCid = true;
        var descendants = document.Resolve(font.GetOptional("DescendantFonts") ?? PdfNull.Instance) as PdfArray;
        var cidFont = descendants is { Count: > 0 } ? document.Resolve(descendants[0]) as PdfDictionary : null;
        if (cidFont == null) { info.Refusal = "its descendant CIDFont could not be read"; return; }
        info.CidFont = cidFont;
        var descriptor = document.Resolve(cidFont.GetOptional("FontDescriptor") ?? PdfNull.Instance) as PdfDictionary;
        var cidSubtype = cidFont.GetNameOrNull("Subtype");
        if (descriptor == null) { info.Refusal = "it has no font descriptor"; return; }
        if (cidSubtype == "CIDFontType2")
            DescribeCidFontType2(document, font, cidFont, descriptor, info);
        else if (cidSubtype == "CIDFontType0")
            DescribeCidFontType0(document, descriptor, info);
        else
            info.Refusal = $"its descendant font is /{cidSubtype}";
    }

    private static void DescribeCidFontType2(
        PdfDocument document, PdfDictionary font, PdfDictionary cidFont, PdfDictionary descriptor, FontGlyphInfo info)
    {
        ushort[]? gidMap = null;
        if (document.Resolve(cidFont.GetOptional("CIDToGIDMap") ?? PdfNull.Instance) is PdfStream mapStream)
        {
            info.CidToGidMap = mapStream;
            if (!CidToGidMapPolicy.TryReadApplicableStreamMap(cidFont, document.Resolve, out gidMap) || gidMap == null)
            {
                info.Refusal = "its /CIDToGIDMap stream could not be read";
                return;
            }
        }
        if (cidFont.GetNameOrNull("CIDToGIDMap") is { } map && map != "Identity")
        {
            info.Refusal = $"its /CIDToGIDMap is /{map}";
            return;
        }
        info.Program = document.Resolve(descriptor.GetOptional("FontFile2") ?? PdfNull.Instance) as PdfStream;
        if (info.Program == null && FontGlyphSupport.HasOtherProgram(document, descriptor))
        {
            info.Refusal = "its CIDFontType2 program is not a /FontFile2";
            return;
        }
        if (gidMap != null)
        {
            // A CID past the end of the map draws its own glyph index, as the renderer has it (#515).
            info.GidsOf = (_, cid) => new[] { cid >= 0 && cid < gidMap.Length ? gidMap[cid] : cid };
        }
        else if (info.Program != null && FontGlyphDescriptor.DrawsThroughUnicodeCmap(document, font))
        {
            // #2261: with /ToUnicode /Identity-H|V and identity code→CID
            // and CID→GID, excise's renderer draws each CID through the
            // program's Unicode cmap (SkiaRenderer cidUseUnicodeCmap),
            // falling back to GID = CID, while the spec and other
            // viewers (mutool) draw GID = CID. A CID's glyphs are both.
            if (!FontGlyphSupport.Decoded(info.Program, out var program))
            {
                info.Refusal = "its TrueType program could not be read";
                return;
            }

            var unicodeCmap = (IReadOnlyDictionary<int, int>)new Dictionary<int, int>();
            if (FontGlyphDescriptor.HasSfntTable(program, "cmap"))
            {
                TrueTypeFontFile parsed;
                try
                {
                    parsed = TrueTypeFontFile.Parse(program);
                }
                catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
                {
                    info.Refusal = "its TrueType program could not be read";
                    return;
                }
                if (parsed.HasSymbolCmap)
                {
                    info.Refusal = "its glyphs are chosen through a symbol cmap under /ToUnicode /Identity";
                    return;
                }
                unicodeCmap = parsed.Cmap;
            }

            info.GidsOf = (_, cid) =>
                unicodeCmap.TryGetValue(cid, out var gid) && gid != 0 && gid != cid ? new[] { gid, cid } : new[] { cid };
        }
        else
        {
            info.GidsOf = (_, cid) => new[] { cid };
        }
    }

    private static void DescribeCidFontType0(PdfDocument document, PdfDictionary descriptor, FontGlyphInfo info)
    {
        info.Program = document.Resolve(descriptor.GetOptional("FontFile3") ?? PdfNull.Instance) as PdfStream;
        if (info.Program == null)
        {
            if (FontGlyphSupport.HasOtherProgram(document, descriptor)) info.Refusal = "its CIDFontType0 program is not a /FontFile3";
            return;
        }
        var programSubtype = info.Program.GetNameOrNull("Subtype");
        if (programSubtype is not ("CIDFontType0C" or "OpenType"))
        {
            info.Refusal = $"its /FontFile3 is /{programSubtype}";
            return;
        }
        info.ProgramIsBareCff = programSubtype == "CIDFontType0C";
        if (!FontGlyphSupport.Decoded(info.Program, out var data) || SfntGlyphEditor.CffOf(data) is not { } cff ||
            CffGlyphEditor.CidToGid(cff) is not { } cidToGid)
        {
            info.Refusal = "its CFF program is not CID-keyed or could not be read";
            return;
        }
        info.GidsOf = (_, cid) => cidToGid.TryGetValue(cid, out var g) ? new[] { g } : Array.Empty<int>();
    }
}
