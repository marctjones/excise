using Excise.Core.Document;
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
            FontGlyphType0Descriptor.Describe(document, font, info);
            return info;
        case "TrueType":
            FontGlyphTrueTypeDescriptor.Describe(document, font, info);
            return info;
        case "Type1":
        case "MMType1":
            FontGlyphType1Descriptor.Describe(document, font, info, subtype);
            return info;
        case "Type3":
            FontGlyphType3Descriptor.Describe(document, font, info);
            return info;
        default:
            info.Refusal = $"its font type /{subtype} is not edited by the redaction";
            return info;
    }
}
}
