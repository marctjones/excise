using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Fonts;

/// <summary>Reads what a font is, so the scrub knows which carriers it owns.</summary>
internal static class FontGlyphDescriptor
{
internal static FontGlyphInfo Describe(PdfDocument document, object key, PdfDictionary font)
{
    var name = font.ResolveName(document, "BaseFont") ?? "(unnamed)";
    var label = key is int n ? $"{name} ({n} 0 R)" : name;
    var info = new FontGlyphInfo { Key = key, Font = font, Label = label };
    info.ToUnicode = font.ResolveStream(document, "ToUnicode");
    var subtype = font.ResolveName(document, "Subtype");
    if (key is not int)
    {
        // A direct font is tracked by instance: a re-parse of its owner between
        // the two snapshots would read as "draws nothing now", and an edit to it
        // cannot be re-registered.
        // One with no program, map, widths or names of its own holds nothing to remove.
        if (subtype is not ("Type1" or "TrueType") || font.ContainsKey("ToUnicode") || font.ContainsKey("Widths")
            || font.ContainsKey("FontDescriptor")
            || font.ResolveDictionary(document, "Encoding") is not null)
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
