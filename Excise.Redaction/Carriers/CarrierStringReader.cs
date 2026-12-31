using Excise.Content.Text.Search;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Carriers;

/// <summary>
/// Resolves a carrier string and drops rich text that restates a cut value.
/// </summary>
internal static class CarrierStringReader
{
    /// <summary>
    /// #2658: drop rich text (<c>/RV</c>, <c>/RC</c>) that holds the term, or that restates a plain value
    /// that did. The plain value is what most readers show, and cutting inside markup is not reliable.
    /// </summary>
    internal static bool DropRichText(PdfDocument document, PdfDictionary holder, string key, CarrierScrub scrub, bool plainCut)
    {
        if (holder.GetOptional(key) is not { } raw) return false;
        var text = MarkupText.StringOrStream(document, raw, out var unreadable);
        var hit = false;
        if (text != null)
            foreach (var reading in MarkupText.Readings(text)) hit |= scrub.Hits(reading);
        if ((hit || plainCut) && scrub.Mode != CarrierScrubMode.ReportOnly) return holder.Remove(key);
        if (unreadable) scrub.Unexamined = "rich text could not be decoded, so it was not examined and may still hold the term";
        return false;
    }

    /// <summary>
    /// Read a string value, RESOLVING an indirect reference first — the load-
    /// bearing difference from <see cref="PdfDictionary.GetDirectStringOrNull"/>, which
    /// returns null the moment the value is stored as <c>N 0 R</c> rather than a
    /// literal.
    ///
    /// <para>#1155: foss-primer stores every bookmark title as an indirect string
    /// object (<c>/Title 60 0 R</c> → <c>60 0 obj (Familiarize yourself…)</c>),
    /// and <see cref="ScrubOutlines"/> read those with <c>GetDirectStringOrNull</c>, got
    /// null, and walked past a real carrier while reporting the scrub complete.
    /// The <c>CanaryInjectionLeakTests</c> suite missed it because its fixture
    /// writes the title as a DIRECT literal (<c>/Title (canary)</c>). /Info values
    /// and annotation /Contents can be indirect for the same reason, so every
    /// string-valued carrier in this file must resolve before it reads.</para>
    /// </summary>
    internal static string? ResolveStringOrNull(PdfDocument document, PdfDictionary dict, string key) =>
        document.Resolve(dict.GetOptional(key) ?? PdfNull.Instance) is PdfString s ? s.Value : null;
}
