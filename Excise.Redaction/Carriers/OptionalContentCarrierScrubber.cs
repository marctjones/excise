using Excise.Core.Document;
using Excise.HiddenContent;

namespace Excise.Redaction.Carriers;

/// <summary>Term-scrubs optional-content labels (#1862).</summary>
internal static class OptionalContentCarrierScrubber
{
    /// <summary>
    /// #1862 — every string in the optional-content tree is a label a viewer can
    /// show. RemoveWhole leaves an empty string: a layer's <c>/Name</c> is required
    /// (Table 96).
    /// </summary>
    internal static bool ScrubOptionalContent(PdfDocument document, CarrierScrub scrub)
    {
        var changed = false;
        foreach (var (_, text, write) in OptionalContentText.Strings(document))
        {
            if (!scrub.TryApply(text, out var scrubbed)) continue;
            write(scrubbed);
            changed = true;
        }
        return changed;
    }

}
