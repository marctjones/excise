using System.Linq;
using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>Reads what a font is, so the scrub knows which carriers it owns.</summary>
internal static class FontGlyphDescriptor
{

/// <summary>
/// The renderer's <c>cidUseUnicodeCmap</c> condition for a CIDFontType2
/// whose /CIDToGIDMap is identity: /ToUnicode is the name /Identity-H or
/// /Identity-V and the /Encoding maps codes to CIDs as identity (#2261).
/// </summary>
internal static bool DrawsThroughUnicodeCmap(PdfDocument document, PdfDictionary font)
    => font.GetNameOrNull("ToUnicode") is "Identity-H" or "Identity-V"
       && Fonts.Type0EncodingCMap.Resolve(document.Resolve(font.GetOptional("Encoding") ?? PdfNull.Instance)).CMap == null;

/// <summary>Whether the sfnt table directory of <paramref name="data"/> lists <paramref name="tag"/>.</summary>
internal static bool HasSfntTable(byte[] data, string tag)
{
    if (data.Length < 12) return false;
    var count = (data[4] << 8) | data[5];
    for (var i = 0; i < count && 12 + 16 * i + 4 <= data.Length; i++)
        if (System.Text.Encoding.ASCII.GetString(data, 12 + 16 * i, 4) == tag) return true;
    return false;
}

internal static FontGlyphInfo Describe(PdfDocument document, object key, PdfDictionary font)
{
    var name = font.GetNameOrNull("BaseFont") ?? "(unnamed)";
    var label = key is int n ? $"{name} ({n} 0 R)" : name;
    var info = new FontGlyphInfo { Key = key, Font = font, Label = label };
    info.ToUnicode = document.Resolve(font.GetOptional("ToUnicode") ?? PdfNull.Instance) as PdfStream;
    var subtype = font.GetNameOrNull("Subtype");
    if (key is not int)
    {
        // A direct font is tracked by instance: a re-parse of its owner between
        // the two snapshots would read as "draws nothing now", and an edit to it
        // cannot be re-registered.
        // One with no program, map, widths or names of its own holds nothing to remove.
        if (subtype is not ("Type1" or "TrueType") || font.ContainsKey("ToUnicode") || font.ContainsKey("Widths")
            || font.ContainsKey("FontDescriptor")
            || document.Resolve(font.GetOptional("Encoding") ?? PdfNull.Instance) is PdfDictionary)
            info.Refusal = "it is a direct object inside a resource dictionary";
        return info;
    }

    switch (subtype)
    {
        case "Type0":
            {
                info.IsCid = true;
                var descendants = document.Resolve(font.GetOptional("DescendantFonts") ?? PdfNull.Instance) as PdfArray;
                var cidFont = descendants is { Count: > 0 } ? document.Resolve(descendants[0]) as PdfDictionary : null;
                if (cidFont == null) { info.Refusal = "its descendant CIDFont could not be read"; return info; }
                info.CidFont = cidFont;
                var descriptor = document.Resolve(cidFont.GetOptional("FontDescriptor") ?? PdfNull.Instance) as PdfDictionary;
                var cidSubtype = cidFont.GetNameOrNull("Subtype");
                if (descriptor == null) { info.Refusal = "it has no font descriptor"; return info; }
                if (cidSubtype == "CIDFontType2")
                {
                    ushort[]? gidMap = null;
                    if (document.Resolve(cidFont.GetOptional("CIDToGIDMap") ?? PdfNull.Instance) is PdfStream mapStream)
                    {
                        info.CidToGidMap = mapStream;
                        if (!CidToGidMapPolicy.TryReadApplicableStreamMap(cidFont, document.Resolve, out gidMap) || gidMap == null)
                        {
                            info.Refusal = "its /CIDToGIDMap stream could not be read";
                            return info;
                        }
                    }
                    if (cidFont.GetNameOrNull("CIDToGIDMap") is { } map && map != "Identity")
                    {
                        info.Refusal = $"its /CIDToGIDMap is /{map}";
                        return info;
                    }
                    info.Program = document.Resolve(descriptor.GetOptional("FontFile2") ?? PdfNull.Instance) as PdfStream;
                    if (info.Program == null && FontGlyphSupport.HasOtherProgram(document, descriptor))
                    {
                        info.Refusal = "its CIDFontType2 program is not a /FontFile2";
                        return info;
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
                            return info;
                        }

                        var unicodeCmap = (IReadOnlyDictionary<int, int>)new Dictionary<int, int>();
                        if (HasSfntTable(program, "cmap"))
                        {
                            TrueTypeFontFile parsed;
                            try
                            {
                                parsed = TrueTypeFontFile.Parse(program);
                            }
                            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
                            {
                                info.Refusal = "its TrueType program could not be read";
                                return info;
                            }
                            if (parsed.HasSymbolCmap)
                            {
                                info.Refusal = "its glyphs are chosen through a symbol cmap under /ToUnicode /Identity";
                                return info;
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
                else if (cidSubtype == "CIDFontType0")
                {
                    info.Program = document.Resolve(descriptor.GetOptional("FontFile3") ?? PdfNull.Instance) as PdfStream;
                    if (info.Program == null)
                    {
                        if (FontGlyphSupport.HasOtherProgram(document, descriptor)) info.Refusal = "its CIDFontType0 program is not a /FontFile3";
                        return info;
                    }
                    var programSubtype = info.Program.GetNameOrNull("Subtype");
                    if (programSubtype is not ("CIDFontType0C" or "OpenType"))
                    {
                        info.Refusal = $"its /FontFile3 is /{programSubtype}";
                        return info;
                    }
                    info.ProgramIsBareCff = programSubtype == "CIDFontType0C";
                    if (!FontGlyphSupport.Decoded(info.Program, out var data) || SfntGlyphEditor.CffOf(data) is not { } cff ||
                        CffGlyphEditor.CidToGid(cff) is not { } cidToGid)
                    {
                        info.Refusal = "its CFF program is not CID-keyed or could not be read";
                        return info;
                    }
                    info.GidsOf = (_, cid) => cidToGid.TryGetValue(cid, out var g) ? new[] { g } : Array.Empty<int>();
                }
                else
                {
                    info.Refusal = $"its descendant font is /{cidSubtype}";
                }
                return info;
            }
        case "TrueType":
            {
                var descriptor = document.Resolve(font.GetOptional("FontDescriptor") ?? PdfNull.Instance) as PdfDictionary;
                if (descriptor == null) return info;
                info.Program = document.Resolve(descriptor.GetOptional("FontFile2") ?? PdfNull.Instance) as PdfStream;
                if (info.Program == null)
                {
                    if (FontGlyphSupport.HasOtherProgram(document, descriptor)) info.Refusal = "its TrueType program is not a /FontFile2";
                    return info;
                }
                if (!FontGlyphSupport.Decoded(info.Program, out var program))
                {
                    info.Refusal = "its font program could not be decoded";
                    return info;
                }
                var attribution = SimpleTrueTypeAttribution.Build(document, font, program, info.Unicode);
                if (attribution == null)
                {
                    info.Refusal = "its font program's cmap could not be read";
                    return info;
                }
                info.GidsOf = (code, _) => attribution.GidsOf(code);
                return info;
            }
        case "Type1":
        case "MMType1":
            {
                var descriptor = document.Resolve(font.GetOptional("FontDescriptor") ?? PdfNull.Instance) as PdfDictionary;
                if (descriptor == null) return info;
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
                    return info;
                }
                if (subtype == "MMType1")
                {
                    info.Refusal = "its embedded MMType1 program is not edited by the redaction";
                    return info;
                }
                info.Program = fontFile;
                info.Length1 = FontGlyphSupport.IntOf(document, fontFile, "Length1");
                info.Length2 = FontGlyphSupport.IntOf(document, fontFile, "Length2");
                if (!FontGlyphSupport.Decoded(fontFile, out var program))
                {
                    info.Refusal = "its font program could not be decoded";
                    return info;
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
                    return info;
                }
                info.Type1 = glyphs;
                var index = new Dictionary<string, int>(StringComparer.Ordinal);
                for (var i = 0; i < glyphs.Names.Count; i++) index.TryAdd(glyphs.Names[i], i);
                // A code's glyph is the one its effective encoding names; the
                // program's own encoding is the other reading a viewer may use.
                info.GidsOf = (code, _) =>
                    new[] { encoding.GlyphName(code), code is >= 0 and < 256 ? builtIn?[code] : null }
                        .Where(n => n != null && index.ContainsKey(n)).Select(n => index[n!]).Distinct().ToArray();
                return info;
            }
        case "Type3":
            {
                // The walker and renderer select a procedure by the code's /Encoding name.
                var names = SimpleFontEncoding.Build(document.Resolve, font);
                if (names == null || document.Resolve(font.GetOptional("CharProcs") ?? PdfNull.Instance) is not PdfDictionary procs)
                {
                    info.Refusal = "its Type3 glyph procedures or encoding could not be read";
                    return info;
                }
                info.CharProcs = procs;
                info.ProcName = names.GlyphName;
                return info;
            }
        default:
            info.Refusal = $"its font type /{subtype} is not edited by the redaction";
            return info;
    }
}
}
