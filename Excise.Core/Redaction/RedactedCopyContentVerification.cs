using System.Linq;
using Excise.Core.Document;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>
/// Re-reads a redacted copy for unread damaged text, requested terms, and
/// reviewed terms (#2572–#2575, #2567).
/// </summary>
internal static class RedactedCopyContentVerification
{
    private const int MinimumTermLength = 3;

    internal static void Run(RedactedCopySafetyWork work)
    {
        // #2572-#2575: what a damaged file kept from the redaction. RedactText reports the
        // same rows itself, and its callers switch this verification off.
        // A hand-drawn mark over a reviewed word captured that word; the reviewed check covers it.
        var termsToVerify = work.Terms.Except(work.ReviewedTerms, StringComparer.OrdinalIgnoreCase).ToArray();
        // #2670: both checks read every page, and a page's letters are not kept for the second.
        if (work.Options.VerifyRequestedTerms && (work.Terms.Length > 0 || work.Request.RedactionAreas.Count > 0))
            AddUnreadText(work, new UnreadTextAudit.Search(
                work.Terms, CaseSensitive: false, work.Redaction.WholeWord, work.Redaction.Separators),
                termsToVerify.Any(IsLongEnoughToVerify) ? work.PageTexts : null);

        VerifyRequestedTerms(work, termsToVerify);
        CheckReviewedTerms(work);
        foreach (var left in work.Document.RedactionLedger.MarkedLettersLeft)
        {
            work.Warnings.Add($"Marked text was not fully removed: {left}. Do not share this copy.");
            work.ContentStatus = RedactedContentVerificationStatus.Warning;
        }
    }

    /// <param name="pageTexts">Filled with <see cref="PageTexts"/> of each page read, when given.</param>
    private static void AddUnreadText(
        RedactedCopySafetyWork work,
        UnreadTextAudit.Search search,
        Dictionary<int, string[]>? pageTexts)
    {
        var document = work.Document;
        try
        {
            var rows = UnreadTextAudit.Inspect(document, search);
            for (var number = 1; number <= document.PageCount && search.Terms.Count > 0; number++)
            {
                var page = document.GetPage(number);
                if (UnreadTextAudit.SplitTerm(page.Letters, number, search) is { } split)
                    rows.Add(split);
                if (pageTexts == null) continue;
                try { pageTexts[number] = PageTexts(page); }
                // The verification reads this page itself, and reports what it cannot read.
                catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { }
            }
            foreach (var row in rows)
                work.Warnings.Add($"Carrier {row.Carrier}: {row.RefusedReason}");
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            work.AddFailure(
                RedactedCopySafetyFailureStage.ContentVerification,
                "Damaged parts of the document could not be checked for the redacted text.");
        }
    }

    private static void VerifyRequestedTerms(RedactedCopySafetyWork work, IReadOnlyList<string> terms)
    {
        work.CheckedTermCount = 0;
        work.RemainingTermCount = 0;
        work.SkippedShortTermCount = 0;

        if (!work.Options.VerifyRequestedTerms || terms.Count == 0)
        {
            work.ContentStatus = RedactedContentVerificationStatus.NotChecked;
            return;
        }

        var checkedTerms = terms
            .Where(IsLongEnoughToVerify)
            .ToArray();
        work.SkippedShortTermCount = terms.Count - checkedTerms.Length;

        if (checkedTerms.Length == 0)
        {
            work.ContentStatus = RedactedContentVerificationStatus.NotChecked;
            return;
        }

        try
        {
            // #1880: matched as the page matcher matches, so a typographic
            // spelling it would have removed does not verify clean; under the
            // redaction's own separator and accent rule, so a spelling it
            // should have removed ('café' for 'cafe') does not either. #2246:
            // with separators left out, so a survivor the page text reads as
            // spaced letters ('S E C R E T') does not verify clean.
            var documentText = ExtractDocumentText(work.Document, work.PageTexts);
            work.CheckedTermCount = checkedTerms.Length;
            var separators = work.Redaction.Separators;
            work.RemainingTermCount = checkedTerms.Count(term =>
                TermMatch.Holds(documentText, [term], caseSensitive: false, wholeWord: false, separators.IgnoringSeparators));

            if (work.RemainingTermCount > 0)
            {
                work.Warnings.Add(
                    $"{work.RemainingTermCount} requested redaction term(s) still appear in extracted page text.");
                work.ContentStatus = RedactedContentVerificationStatus.Warning;
                return;
            }

            work.ContentStatus = RedactedContentVerificationStatus.Verified;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            work.AddFailure(
                RedactedCopySafetyFailureStage.ContentVerification,
                "Removed-text verification could not be completed.");
            work.ContentStatus = RedactedContentVerificationStatus.Warning;
        }
    }

    /// <summary>
    /// #2567: read the copy again for each reviewed term. A match left on purpose is no warning; one that was
    /// to go and is still there is, and so is one that was to stay and is gone.
    /// </summary>
    private static void CheckReviewedTerms(RedactedCopySafetyWork work)
    {
        var reviewed = work.Request.Reviewed;
        if (reviewed == null)
        {
            work.Reviewed = [];
            return;
        }
        try
        {
            var outcomes = reviewed.Verify();
            foreach (var outcome in outcomes)
            {
                foreach (var row in outcome.Report.Carriers.Where(c => c.RefusedReason != null))
                    work.Warnings.Add($"Carrier {row.Carrier}: {row.RefusedReason}");
                if (outcome.RestatedCount > 0)
                    work.Warnings.Add($"{outcome.RestatedCount} marked-content value(s) still read '{outcome.Term}' to other programs.");
            }

            var unclean = outcomes.Count(o => o.FailedPages.Count > 0 || o.LostPages.Count > 0 || o.RestatedCount > 0
                || o.Report.HyphenatedCandidates.Count > 0 || o.Report.WordWrapCandidates.Count > 0);
            work.CheckedTermCount += outcomes.Count;
            work.RemainingTermCount += outcomes.Count(o => o.FailedPages.Count > 0);
            if (unclean > 0) work.ContentStatus = RedactedContentVerificationStatus.Warning;
            else if (work.ContentStatus == RedactedContentVerificationStatus.NotChecked && outcomes.Count > 0)
                work.ContentStatus = RedactedContentVerificationStatus.Verified;
            work.Reviewed = outcomes;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            work.AddFailure(
                RedactedCopySafetyFailureStage.ContentVerification,
                "Removed-text verification could not be completed.");
            work.ContentStatus = RedactedContentVerificationStatus.Warning;
            work.Reviewed = [];
        }
    }

    private static bool IsLongEnoughToVerify(string term) => term.Length >= MinimumTermLength;

    /// <summary>#2607: the page as <c>/ActualText</c> reads it and, where that differs, as its glyphs do.</summary>
    private static string[] PageTexts(PdfPage page)
    {
        var text = page.Text;
        var painted = page.PaintedText;
        return painted == text ? [text] : [text, painted];
    }

    private static string ExtractDocumentText(PdfDocument document, IReadOnlyDictionary<int, string[]> pageTexts)
    {
        var parts = new List<string>();
        for (var number = 1; number <= document.PageCount; number++)
            parts.AddRange(pageTexts.TryGetValue(number, out var read) ? read : PageTexts(document.GetPage(number)));
        // #1854: a span's /ActualText is page text to every other extractor,
        // also where it encloses no glyphs, so no page text above holds it.
        parts.AddRange(Excise.Core.Redaction.Recovery.MarkedContentTextRecovery.Scan(document).Select(hit => hit.Text));
        return string.Join(" ", parts);
    }
}
