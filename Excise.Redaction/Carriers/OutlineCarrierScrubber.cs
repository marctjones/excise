using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Carriers;

/// <summary>Walks outline items, including damaged /Prev-only items, and term-scrubs titles.</summary>
internal static class OutlineCarrierScrubber
{
    internal static bool ScrubOutlines(PdfDocument document, CarrierScrub scrub)
    {
        var changed = false;
        foreach (var item in PdfOutlineParser.AllItems(document))
        {
            if (!scrub.TryApply(CarrierStringReader.ResolveStringOrNull(document, item, "Title"), out var scrubbed)) continue;
            // An emptied bookmark keeps its destination but loses its label; removing the node
            // entirely would renumber the outline tree and orphan its children. RemoveWhole
            // arrives here with an empty replacement, so it lands on the same "[redacted]"
            // placeholder — the whole label is gone and no residue is left to infer the term from.
            item["Title"] = new PdfString(scrubbed.Length == 0 ? "[redacted]" : scrubbed);
            changed = true;
        }
        return changed;
    }
}
