using Excise.Core.Redaction;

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
        report.SkippedRedactionAreaCount > 0 ? "Some Areas Were Not Redacted"
        : !report.AttachmentsScrubbed && report.AttachmentResults.Any(file => !file.IsClean) ? "Check the Attachments"
        : "Success";

    public string FormatNewFile(string savedPath, RedactedCopySafetyReport report) =>
        Format(savedPath, report, "Redacted file saved to:",
            "The open document is not changed, and its marked areas are still pending.");

    /// <param name="sourcePath">The file the redactions were applied to. Null keeps the
    /// sentence callers relied on before #1989, which assumed a separate output.</param>
    public string Format(string savedPath, RedactedCopySafetyReport report, string? sourcePath = null) =>
        Format(savedPath, report, "Redacted PDF saved to:",
            // #1989: say what became of the original, from the paths, not by assumption.
            sourcePath is not null && Excise.App.ViewModels.EditingStateText.SamePath(savedPath, sourcePath)
                ? "The redacted copy replaced the original file. Document reloaded."
                : sourcePath is not null
                    ? $"Original file not changed, so it still contains everything: {sourcePath}. Document reloaded."
                    : "Original file preserved. Document reloaded.");

    private static string Format(string savedPath, RedactedCopySafetyReport report, string heading, string original)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(savedPath);
        ArgumentNullException.ThrowIfNull(report);

        var lines = new List<string>();
        if (report.SkippedRedactionAreaCount is > 0 and var skipped)
        {
            lines.Add(skipped == 1
                ? "1 marked area was not redacted. Its content is still in this file."
                : $"{skipped} marked areas were not redacted. Their content is still in this file.");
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
            "Verification report:",
            $"- Content removal: {FormatContentVerification(report)}",
            $"- Metadata scrub: {FormatMetadataScrub(report)}",
            $"- Embedded files: {FormatEmbeddedFiles(report)}",
            $"- Hidden text audit: {FormatHiddenTextAudit(report)}",
            $"- Raster redaction audit: {FormatRasterRedactionAudit(report)}",
        ]);

        // #1574: the XFA form is removed whole; say so, the form behaves
        // differently in Acrobat afterwards.
        foreach (var xfa in report.XfaRemovals ?? Array.Empty<string>())
            lines.Add($"- XFA form: {xfa}");

        // #1586: what the output profile removed WITHOUT a term match — every
        // script, a hidden layer, the thumbnails. The user did not ask for each
        // of these individually, so the report is the only place they learn it
        // happened; a silent removal reads as "the tool mangled my document".
        lines.Add($"- Output profile: {report.Profile}");
        foreach (var removal in report.Removals)
            lines.Add($"  - removed {removal}");

        lines.Add(string.Empty);
        lines.Add(report.ReviewedTerms.Count > 0
            ? "Apart from the searched text, removed text is not repeated in this report."
            : "Removed text is not repeated in this report.");

        if (report.Warnings.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add("Warnings:");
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
            lines.Add($"Removed {Matches(outcome.Removed)} of “{outcome.Term}”.");
            if (outcome.LeftPages.Count > 0)
                lines.Add($"- You left {Matches(outcome.LeftPages.Count)}, on {SearchedTermRedaction.Pages(outcome.LeftPages)}.");
            if (outcome.FailedPages.Count > 0)
                lines.Add($"- Could not remove {Matches(outcome.FailedPages.Count)}, on {SearchedTermRedaction.Pages(outcome.FailedPages)}.");
            if (outcome.LostPages.Count > 0)
                lines.Add($"- {Matches(outcome.LostPages.Count)} you left could not be kept, on {SearchedTermRedaction.Pages(outcome.LostPages)}.");
            var split = outcome.Report.HyphenatedCandidates.Select(c => (c.PageNumber, Text: c.ToString()))
                .Concat(outcome.Report.WordWrapCandidates.Select(c => (c.PageNumber, Text: c.ToString()))).Distinct();
            foreach (var (page, text) in split)
                lines.Add($"- Check page {page}: {text} may be the same text split across lines. It was not removed.");
            if (outcome.LeftPages.Count == 0 && outcome.FailedPages.Count == 0 && outcome.RestatedCount == 0
                && report.RemainingTermCount == 0)
                lines.Add($"- Excise no longer finds “{outcome.Term}” in the pages of this copy.");
        }

        if (report.ReviewedTerms.Count == 0) return;
        lines.AddRange(report.ReviewNotes);
        lines.Add(string.Empty);
    }

    private static string Matches(int count) => count == 1 ? "1 match" : $"{count} matches";

    private static string FormatContentVerification(RedactedCopySafetyReport report) =>
        report.ContentVerificationStatus switch
        {
            // #2569: the lines about each searched text say which and where.
            RedactedContentVerificationStatus.Verified when report.ReviewedTerms.Count > 0 =>
                report.ReviewedTerms.Any(t => t.LeftPages.Count > 0)
                    ? "verified; removed text no longer appears in extracted text, except the matches you left"
                    : "verified; removed text no longer appears in extracted text",
            RedactedContentVerificationStatus.Warning when report.ReviewedTerms.Count > 0 =>
                "needs manual review; see the searched text above and any warnings",
            RedactedContentVerificationStatus.Verified =>
                $"verified {report.CheckedTermCount} captured selection preview(s) no longer appear in extracted text",
            RedactedContentVerificationStatus.Warning =>
                $"{report.RemainingTermCount} captured selection preview(s) still appear in extracted text",
            _ when report.RequestedTermCount == 0 =>
                "not checked; no captured selection previews were available",
            _ =>
                "not checked; captured previews were too short for reliable matching"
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
            return "failed; see warnings";
        if (!report.MetadataScrubbed)
            return "not requested";

        var xmp = report switch
        {
            { PdfAIdentificationPreserved: true } =>
                "XMP metadata removed except the PDF/A identification (pdfaid), which is kept so " +
                "the file remains PDF/A",
            { HadXmpMetadata: true } => "XMP metadata removed",
            _ => "no XMP metadata found",
        };
        return $"{report.InfoFieldsScrubbed} Info field(s) removed; {xmp}";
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
            return "not fully verified; see warnings";
        }

        var files = report.AttachmentResults;
        if (!report.AttachmentsScrubbed)
        {
            if (files.Count == 0)
                return "kept (the document has none)";
            var notClean = files.Count(f => !f.IsClean);
            return $"{files.Count} kept" +
                   (notClean > 0 ? $", {notClean} NOT checked or not clean — see warnings" : "") +
                   ": " + string.Join("; ", files);
        }

        var stillThere = files.Count(f => !f.IsClean);
        return files.Count == 0
            ? "none found"
            : (stillThere > 0 ? $"{files.Count} found, {stillThere} NOT fully removed — see warnings: " : $"{files.Count} removed: ")
              + string.Join("; ", files.Select(f =>
                f.SizeBytes is { } size ? $"{f.Name} ({size:N0} bytes)" : f.Name));
    }

    private static string FormatHiddenTextAudit(RedactedCopySafetyReport report) =>
        report.HiddenTextAuditStatus switch
        {
            RedactedContentVerificationStatus.Verified => "no structurally hidden text found",
            RedactedContentVerificationStatus.Warning =>
                $"{report.HiddenTextFindingCount} finding(s) need manual review",
            _ => "not checked"
        };

    private static string FormatRasterRedactionAudit(RedactedCopySafetyReport report) =>
        report.RasterRedactionAuditStatus switch
        {
            RedactedContentVerificationStatus.Verified =>
                "no raster image content remains in redaction areas",
            RedactedContentVerificationStatus.Warning =>
                $"{report.RemainingRasterOverlapCount} raster image invocation(s) need manual review",
            _ => "not checked"
        };
}
