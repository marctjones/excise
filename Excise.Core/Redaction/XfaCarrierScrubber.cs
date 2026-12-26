using Excise.Core.Document;
using Excise.Core.Xfa;

namespace Excise.Core.Redaction;

/// <summary>Term-scrubs XFA XML packets.</summary>
internal static class XfaCarrierScrubber
{
    /// <summary>
    /// XFA is XML, not a string-keyed dictionary, so it cannot go through
    /// <see cref="CarrierScrub.TryApply"/> per value. Strip rewrites the packet;
    /// ReportOnly only counts packets holding the term. (RemoveWhole is refused
    /// upstream.)
    /// </summary>
    internal static bool Scrub(PdfDocument document, CarrierScrub scrub)
    {
        if (scrub.Mode == CarrierScrubMode.ReportOnly)
        {
            if (XfaXmlCarrier.CountUnexaminedPackets(document, scrub.Terms, scrub.CaseSensitive, scrub.Separators) > 0)
                scrub.MarkTermFound();   // record the hit without touching the packet
            return false;
        }

        var result = XfaXmlCarrier.ScrubTerms(document, scrub.Terms, scrub.CaseSensitive, scrub.Separators);
        if (result.Changed || result.UnexaminedPacketCount > 0)
            scrub.MarkTermFound();
        return result.Changed;
    }
}
