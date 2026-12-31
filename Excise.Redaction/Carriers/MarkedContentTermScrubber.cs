using Excise.Core.Document;

namespace Excise.Redaction.Carriers;

/// <summary>Term-scrubs marked-content property lists (#1854).</summary>
internal static class MarkedContentTermScrubber
{
    /// <summary>
    /// #1854 — marked-content <c>/ActualText</c>, <c>/Alt</c> and <c>/E</c>: the
    /// page's text to every extractor, whatever glyphs the span paints.
    /// </summary>
    internal static bool ScrubMarkedContent(PdfDocument document, CarrierScrub scrub)
    {
        var changed = Excise.Redaction.Carriers.MarkedContentCarrierScrubber.ScrubTerm(
            document, value => scrub.TryApply(value, out var replacement) ? replacement : null, out var unreadable);
        // #2607: page text reads /ActualText, and a named property list is not in the content
        // stream, so no rewrite of the stream would drop the text already extracted.
        if (changed)
            for (var page = 1; page <= document.PageCount; page++)
                document.GetPage(page).InvalidateTextExtractionCache();
        if (unreadable > 0)
            scrub.Unexamined = $"{unreadable} content stream(s) could not be read, so their marked-content " +
                               "property lists were not examined and may still hold the term";
        return changed;
    }
}
