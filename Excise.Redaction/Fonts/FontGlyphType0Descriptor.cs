using Excise.Core.Document;
using Excise.Fonts;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Fonts;

/// <summary>What a Type 0 font is, and which of its carriers the scrub owns.</summary>
internal static class FontGlyphType0Descriptor
{
/// <summary>
/// The renderer's <c>cidUseUnicodeCmap</c> condition for a CIDFontType2
/// whose /CIDToGIDMap is identity: /ToUnicode is the name /Identity-H or
/// /Identity-V and the /Encoding maps codes to CIDs as identity (#2261).
/// </summary>
internal static bool DrawsThroughUnicodeCmap(PdfDocument document, PdfDictionary font)
    => font.ResolveName(document, "ToUnicode") is "Identity-H" or "Identity-V"
       && Excise.Fonts.Type0EncodingCMap.Resolve(document.Resolve(font.GetOptional("Encoding") ?? PdfNull.Instance)).CMap == null;

    internal static void Describe(PdfDocument document, PdfDictionary font, FontGlyphInfo info)
    {
        info.IsCid = true;
        var descendants = font.ResolveArray(document, "DescendantFonts");
        var cidFont = descendants is { Count: > 0 } ? document.Resolve(descendants[0]) as PdfDictionary : null;
        if (cidFont == null) { info.Refusal = "its descendant CIDFont could not be read"; return; }
        info.CidFont = cidFont;
        var descriptor = cidFont.ResolveDictionary(document, "FontDescriptor");
        var cidSubtype = cidFont.ResolveName(document, "Subtype");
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
        if (cidFont.ResolveStream(document, "CIDToGIDMap") is { } mapStream)
        {
            info.CidToGidMap = mapStream;
            if (!CidToGidMapPolicy.TryReadApplicableStreamMap(cidFont, document.Resolve, out gidMap) || gidMap == null)
            {
                info.Refusal = "its /CIDToGIDMap stream could not be read";
                return;
            }
        }
        if (cidFont.ResolveName(document, "CIDToGIDMap") is { } map && map != "Identity")
        {
            info.Refusal = $"its /CIDToGIDMap is /{map}";
            return;
        }
        info.Program = descriptor.ResolveStream(document, "FontFile2");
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
        else if (info.Program != null && DrawsThroughUnicodeCmap(document, font))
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
            if (SfntTables.Read(program).Contains("cmap"))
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
        info.Program = descriptor.ResolveStream(document, "FontFile3");
        if (info.Program == null)
        {
            if (FontGlyphSupport.HasOtherProgram(document, descriptor)) info.Refusal = "its CIDFontType0 program is not a /FontFile3";
            return;
        }
        var programSubtype = info.Program.ResolveName(document, "Subtype");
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
