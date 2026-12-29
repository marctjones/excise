using Excise.Core.Document;

namespace Excise.Core.Redaction;

/// <summary>Term-scrubs strings in a content stream that no operator draws (#2256).</summary>
internal static class UnexecutedOperandTermScrubber
{
    /// <summary>
    /// #2256 — strings in a content stream that no operator draws: in no
    /// reader's text, but in the file's bytes.
    /// </summary>
    internal static bool ScrubUnexecutedOperands(PdfDocument document, CarrierScrub scrub)
    {
        var changed = Excise.Core.Redaction.UnexecutedOperandScrubber.ScrubTerm(
            document, value => scrub.TryApply(value, out var replacement) ? replacement : null, out var unreadable);
        if (unreadable > 0)
            scrub.Unexamined = $"{unreadable} content stream(s) could not be read, so the strings in them " +
                               "that no operator draws were not examined and may still hold the term";
        else if (CountStreamsStillHolding(document, scrub) is > 0 and var residual)
        {
            // #2257 backstop: the term is still in the bytes somewhere this
            // scrub does not reach. Never report that clean. ReportOnly keeps
            // it on purpose: there the row says it holds the term.
            if (scrub.Mode == CarrierScrubMode.ReportOnly) scrub.MarkTermFound();
            else scrub.Unexamined = $"{residual} content stream(s) still hold the term in their bytes, outside any " +
                               "text or value this redaction removes (a resource name, a marked-content tag, " +
                               "a malformed string or a number); a tool reading the file may find it";
        }
        return changed;
    }

    private static int CountStreamsStillHolding(PdfDocument document, CarrierScrub scrub) =>
        document.RedactionLedger.Kept != null
            ? UnexecutedOperandScrubber.CountStreamsHoldingOutsideDrawnText(document, scrub.Matches)
            : UnexecutedOperandScrubber.CountStreamsHolding(document, scrub.Matches);
}
