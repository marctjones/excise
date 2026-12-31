using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Carriers;

/// <summary>Term-scrubs page-label prefixes (#1853).</summary>
internal static class PageLabelCarrierScrubber
{
    /// <summary>
    /// #1853 — a page-label prefix (§12.4.2 <c>/P</c>) is shown in a viewer's
    /// page-number box. It carries its own separator ("Appendix " + "1"), so the
    /// cut does not trim; a prefix left empty or blank is removed, and the page
    /// keeps its numbering style.
    /// </summary>
    internal static bool ScrubPageLabels(PdfDocument document, CarrierScrub scrub)
    {
        var changed = false;
        foreach (var (_, value) in PdfNumberTree.Enumerate(document, document.Catalog.GetOptional("PageLabels")))
        {
            if (document.Resolve(value) is not PdfDictionary label
                || !scrub.TryApply(CarrierStringReader.ResolveStringOrNull(document, label, "P"), out var scrubbed, trim: false))
                continue;
            if (string.IsNullOrWhiteSpace(scrubbed))
                label.Remove("P");
            else
                label["P"] = new PdfString(scrubbed);
            changed = true;
        }
        return changed;
    }
}
