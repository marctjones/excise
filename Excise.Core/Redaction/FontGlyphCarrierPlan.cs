using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// Every carrier edit a glyph scrub would make, computed before any is
/// committed. A refusal blocks every carrier its font owns, and so every
/// font sharing one. The scrub owns the order of the pass and the commit.
/// </summary>
internal sealed class FontGlyphCarrierPlan
{
    internal required List<FontGlyphInfo> Plans { get; init; }
    internal required Dictionary<object, FontGlyphInfo> Infos { get; init; }
    internal required Dictionary<FontGlyphInfo, string> Refused { get; init; }
    internal required Dictionary<PdfStream, byte[]> ProgramEdits { get; init; }
    internal required Dictionary<PdfStream, byte[]> ToUnicodeEdits { get; init; }
    internal required Dictionary<FontGlyphInfo, (PdfDictionary Owner, string Key, PdfArray Value)> WidthEdits { get; init; }
    internal required Dictionary<PdfStream, Type1GlyphEditor.Edit> Type1Edits { get; init; }
    internal required Dictionary<PdfStream, List<(PdfStream CidSet, byte[] Data)>> CidSetEdits { get; init; }
    internal required Dictionary<PdfStream, byte[]> CidToGidEdits { get; init; }
    internal required Dictionary<PdfDictionary, (HashSet<string> Names, FontGlyphType3Drawings.Cut Drawings)> CharProcEdits { get; init; }
    internal required Dictionary<PdfDictionary, PdfArray> DifferencesEdits { get; init; }

    internal static FontGlyphCarrierPlan? Compute(
        PdfDocument document, FontGlyphUsage before, FontGlyphUsage after, Dictionary<object, FontGlyphInfo> infos)
    {
        var plans = infos.Values.Where(i => i.RemovedCodes.Count > 0).ToList();
        if (plans.Count == 0) return null;

        // A font a field names but nothing draws could still share a carrier: never edit one.
        var fieldOnly = after.FieldText.Keys.Where(k => !infos.ContainsKey(k))
            .Select(k => (Key: k, Font: FontGlyphSupport.Current(document, k, before, after))).Where(x => x.Font != null)
            .Select(x => FontGlyphDescriptor.Describe(document, x.Key, x.Font!)).ToList();

        var refused = new Dictionary<FontGlyphInfo, string>();
        foreach (var plan in plans)
        {
            if (plan.Refusal != null) refused[plan] = plan.Refusal;
            else if (plan.Uncertain) refused[plan] = "a stream that may draw with it could not be read";
        }

        var programEdits = new Dictionary<PdfStream, byte[]>(ReferenceEqualityComparer.Instance);
        var toUnicodeEdits = new Dictionary<PdfStream, byte[]>(ReferenceEqualityComparer.Instance);
        var widthEdits = new Dictionary<FontGlyphInfo, (PdfDictionary Owner, string Key, PdfArray Value)>();
        var type1Edits = new Dictionary<PdfStream, Type1GlyphEditor.Edit>(ReferenceEqualityComparer.Instance);
        var cidSetEdits = new Dictionary<PdfStream, List<(PdfStream CidSet, byte[] Data)>>(ReferenceEqualityComparer.Instance);
        var cidToGidEdits = new Dictionary<PdfStream, byte[]>(ReferenceEqualityComparer.Instance);
        var charProcEdits = new Dictionary<PdfDictionary, (HashSet<string> Names, FontGlyphType3Drawings.Cut Drawings)>(ReferenceEqualityComparer.Instance);
        var differencesEdits = new Dictionary<PdfDictionary, PdfArray>(ReferenceEqualityComparer.Instance);

        FontGlyphProgramPlan.Plan(document, plans, infos, fieldOnly, refused, programEdits, type1Edits, cidSetEdits);
        FontGlyphToUnicodeEditor.Plan(plans, infos, fieldOnly, refused, toUnicodeEdits);
        FontGlyphMapPlan.Plan(document, plans, infos, fieldOnly, refused, cidToGidEdits, charProcEdits, widthEdits, differencesEdits);
        FontGlyphMapPlan.Spread(plans, refused);

        return new FontGlyphCarrierPlan
        {
            Plans = plans,
            Infos = infos,
            Refused = refused,
            ProgramEdits = programEdits,
            ToUnicodeEdits = toUnicodeEdits,
            WidthEdits = widthEdits,
            Type1Edits = type1Edits,
            CidSetEdits = cidSetEdits,
            CidToGidEdits = cidToGidEdits,
            CharProcEdits = charProcEdits,
            DifferencesEdits = differencesEdits,
        };
    }
}
