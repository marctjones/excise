using Excise.Redaction.CopyCheck;
using Excise.Redaction;

namespace Excise.App.Services;

/// <summary>
/// Formats shared redacted-copy evidence for the desktop success dialog. This
/// is presentation only; scrub and audit decisions remain in Excise.Core.
/// </summary>
internal sealed class RedactedCopyDialogFormatter
{
    /// <summary>The report for a new file another command redacted (#2561): the open document stays as it was.</summary>
    /// <summary>The window's title: never "Success" when a marked area was left as it was (#2661), or when a kept attachment may still hold the text (#2764).</summary>
    public static string Title(RedactedCopySafetyReport report) =>
        report.SkippedRedactionAreaCount > 0 ? Strings.SomeAreasWereNotRedacted
        : !report.AttachmentsScrubbed && report.AttachmentResults.Any(file => !file.IsClean) ? Strings.CheckTheAttachments
        : Strings.Success;

    public string FormatNewFile(string savedPath, RedactedCopySafetyReport report) =>
        Format(savedPath, report, Strings.RedactedFileSavedTo,
            Strings.TheOpenDocumentIsNotChanged);

    /// <param name="sourcePath">The file the redactions were applied to. Null keeps the
    /// sentence callers relied on before #1989, which assumed a separate output.</param>
    public string Format(string savedPath, RedactedCopySafetyReport report, string? sourcePath = null) =>
        Format(savedPath, report, Strings.RedactedPDFSavedTo,
            // #1989: say what became of the original, from the paths, not by assumption.
            sourcePath is not null && Excise.App.ViewModels.EditingStateText.SamePath(savedPath, sourcePath)
                ? Strings.TheRedactedCopyReplacedTheOriginal
                : sourcePath is not null
                    ? UiText.Format(Strings.OriginalFileNotChangedSoIt, sourcePath)
                    : Strings.OriginalFilePreservedDocumentReloaded);

    private static string Format(string savedPath, RedactedCopySafetyReport report, string heading, string original)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(savedPath);
        ArgumentNullException.ThrowIfNull(report);

        var lines = new List<string>();
        if (report.SkippedRedactionAreaCount is > 0 and var skipped)
        {
            lines.Add(skipped == 1
                ? Strings.N1MarkedAreaWasNotRedacted
                : UiText.Format(Strings.MarkedAreasWereNotRedactedTheir, skipped));
            lines.Add(string.Empty);
        }
        lines.AddRange(
        [
            heading,
            savedPath,
            string.Empty,
            original,
            string.Empty,
        ]);
        AddSearchedTerms(lines, report);
        lines.AddRange(
        [
            Strings.VerificationReport,
            UiText.Format(Strings.ContentRemoval, FormatContentVerification(report)),
            UiText.Format(Strings.MetadataScrub, FormatMetadataScrub(report)),
            UiText.Format(Strings.EmbeddedFiles, FormatEmbeddedFiles(report)),
            UiText.Format(Strings.HiddenTextAudit, FormatHiddenTextAudit(report)),
            UiText.Format(Strings.RasterRedactionAudit, FormatRasterRedactionAudit(report)),
        ]);

        // #1574: the XFA form is removed whole; say so, the form behaves
        // differently in Acrobat afterwards.
        foreach (var xfa in report.XfaRemovals ?? Array.Empty<string>())
            lines.Add(UiText.Format(Strings.XFAForm, xfa));

        // #1586: what the output profile removed WITHOUT a term match — every
        // script, a hidden layer, the thumbnails. The user did not ask for each
        // of these individually, so the report is the only place they learn it
        // happened; a silent removal reads as "the tool mangled my document".
        lines.Add(UiText.Format(Strings.OutputProfile2, report.Profile));
        foreach (var removal in report.Removals)
            lines.Add("  " + UiText.Format(Strings.Removed, removal));

        lines.Add(string.Empty);
        lines.Add(report.ReviewedTerms.Count > 0
            ? Strings.ApartFromTheSearchedTextRemoved
            : Strings.RemovedTextIsNotRepeatedIn);

        if (report.Warnings.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add(Strings.Warnings);
            // #2057: survivors and refusals first; the per-line width notes become one
            // summary line. The report itself still holds every one of them.
            lines.AddRange(RedactionNoteSummary.Condense(report.Warnings).Select(warning => $"- {warning}"));
        }

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// #2569: for each searched text, what went, what the user left and what did not go. It says what excise
    /// finds, never that the text is gone: excise cannot prove its own redaction.
    /// </summary>
    private static void AddSearchedTerms(List<string> lines, RedactedCopySafetyReport report)
    {
        foreach (var outcome in report.ReviewedTerms)
        {
            lines.Add(UiText.Format(Strings.RemovedOf, Matches(outcome.Removed), outcome.Term));
            if (outcome.LeftPages.Count > 0)
                lines.Add(UiText.Format(Strings.YouLeftOn, Matches(outcome.LeftPages.Count), SearchedTermRedaction.Pages(outcome.LeftPages)));
            if (outcome.FailedPages.Count > 0)
                lines.Add(UiText.Format(Strings.CouldNotRemoveOn, Matches(outcome.FailedPages.Count), SearchedTermRedaction.Pages(outcome.FailedPages)));
            if (outcome.LostPages.Count > 0)
                lines.Add(UiText.Format(Strings.YouLeftCouldNotBeKept, Matches(outcome.LostPages.Count), SearchedTermRedaction.Pages(outcome.LostPages)));
            var split = outcome.Report.HyphenatedCandidates.Select(c => (c.PageNumber, Text: c.ToString()))
                .Concat(outcome.Report.WordWrapCandidates.Select(c => (c.PageNumber, Text: c.ToString()))).Distinct();
            foreach (var (page, text) in split)
                lines.Add(UiText.Format(Strings.CheckPageMayBeTheSame, page, text));
            if (outcome.LeftPages.Count == 0 && outcome.FailedPages.Count == 0 && outcome.RestatedCount == 0
                && report.RemainingTermCount == 0)
                lines.Add(UiText.Format(Strings.ExciseNoLongerFindsInThe, outcome.Term));
        }

        if (report.ReviewedTerms.Count == 0) return;
        lines.AddRange(report.ReviewNotes);
        lines.Add(string.Empty);
    }

    private static string Matches(int count) => UiText.Plural(nameof(Strings.Matches2_Other), count);

    private static string FormatContentVerification(RedactedCopySafetyReport report) =>
        report.ContentVerificationStatus switch
        {
            // #2569: the lines about each searched text say which and where.
            RedactedContentVerificationStatus.Verified when report.ReviewedTerms.Count > 0 =>
                report.ReviewedTerms.Any(t => t.LeftPages.Count > 0)
                    ? Strings.VerifiedRemovedTextNoLongerAppears
                    : Strings.VerifiedRemovedTextNoLongerAppearsInExtracted,
            RedactedContentVerificationStatus.Warning when report.ReviewedTerms.Count > 0 =>
                Strings.NeedsManualReviewSeeTheSearched,
            RedactedContentVerificationStatus.Verified =>
                UiText.Format(Strings.VerifiedCapturedSelectionPreviewSNo, report.CheckedTermCount),
            RedactedContentVerificationStatus.Warning =>
                UiText.Format(Strings.CapturedSelectionPreviewSStillAppear, report.RemainingTermCount),
            _ when report.RequestedTermCount == 0 =>
                Strings.NotCheckedNoCapturedSelectionPreviews,
            _ =>
                Strings.NotCheckedCapturedPreviewsWereToo
        };

    /// <summary>
    /// ⚠️ #1507 — say what actually happened. On a PDF/A document the scrub
    /// removes every property in the XMP packet EXCEPT the <c>pdfaid</c>
    /// identification, which PDF/A conformance requires the file to keep. A flat
    /// "XMP metadata removed" would then be a claim excise no longer meets, and
    /// a redaction dialog is the last place to be loosely worded. The report
    /// carries the fact (<c>PdfAIdentificationPreserved</c>) precisely so this
    /// line can be accurate rather than reassuring.
    /// </summary>
    private static string FormatMetadataScrub(RedactedCopySafetyReport report)
    {
        if (report.FailedStages.Contains(RedactedCopySafetyFailureStage.MetadataScrub))
            return Strings.FailedSeeWarnings;
        if (!report.MetadataScrubbed)
            return Strings.NotRequested;

        var xmp = report switch
        {
            { PdfAIdentificationPreserved: true } =>
                Strings.XMPMetadataRemovedExceptThePDF,
            { HadXmpMetadata: true } => Strings.XMPMetadataRemoved,
            _ => Strings.NoXMPMetadataFound,
        };
        return UiText.Format(Strings.InfoFieldSRemoved, report.InfoFieldsScrubbed, xmp);
    }

    /// <summary>
    /// #1572: name every file. The count alone used to read "none found" for
    /// attachments the area pass had already removed, and "1 removed" for a
    /// document whose page annotation still carried a second one.
    /// </summary>
    private static string FormatEmbeddedFiles(RedactedCopySafetyReport report)
    {
        if (report.FailedStages.Contains(RedactedCopySafetyFailureStage.AttachmentInspection) ||
            report.FailedStages.Contains(RedactedCopySafetyFailureStage.AttachmentScrub))
        {
            return Strings.NotFullyVerifiedSeeWarnings;
        }

        var files = report.AttachmentResults;
        if (!report.AttachmentsScrubbed)
        {
            if (files.Count == 0)
                return Strings.KeptTheDocumentHasNone;
            var notClean = files.Count(f => !f.IsClean);
            return notClean > 0
                ? UiText.Format(Strings.KeptNOTCheckedOrNotClean, files.Count, notClean, string.Join("; ", files))
                : UiText.Format(Strings.Kept, files.Count, string.Join("; ", files));
        }

        var stillThere = files.Count(f => !f.IsClean);
        return files.Count == 0
            ? Strings.NoneFound
            : stillThere > 0 ? UiText.Format(Strings.FoundNOTFullyRemovedSeeWarnings, files.Count, stillThere, Names())
            : UiText.Format(Strings.Removed2, files.Count, Names());

        string Names() => string.Join("; ", files.Select(f => f.SizeBytes is { } size ? UiText.Format(Strings.Bytes, f.Name, size) : f.Name));
    }

    private static string FormatHiddenTextAudit(RedactedCopySafetyReport report) =>
        report.HiddenTextAuditStatus switch
        {
            RedactedContentVerificationStatus.Verified => Strings.NoStructurallyHiddenTextFound,
            RedactedContentVerificationStatus.Warning =>
                UiText.Format(Strings.FindingSNeedManualReview, report.HiddenTextFindingCount),
            _ => Strings.NotChecked
        };

    private static string FormatRasterRedactionAudit(RedactedCopySafetyReport report) =>
        report.RasterRedactionAuditStatus switch
        {
            RedactedContentVerificationStatus.Verified =>
                Strings.NoRasterImageContentRemainsIn,
            RedactedContentVerificationStatus.Warning =>
                UiText.Format(Strings.RasterImageInvocationSNeedManual, report.RemainingRasterOverlapCount),
            _ => Strings.NotChecked
        };
}
