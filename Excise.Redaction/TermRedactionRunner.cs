using Excise.Attachments;
using Excise.Content.Text.Search;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Redaction.CopyCheck;

namespace Excise.Redaction;

/// <summary>
/// What to redact, from which file, into which file (#1501). The redaction
/// itself is described by one <see cref="RedactionOptions"/>: every front end
/// builds that object from its own inputs (CLI flags, GUI preferences), so the
/// runner never re-derives a carrier policy from a profile label.
/// </summary>
public sealed record TermRedactionRequest(
    string InputPath,
    string OutputPath,
    string Text,
    RedactionOptions Options)
{
    /// <summary>The source's user password, when it has one.</summary>
    public string? Password { get; init; }

    /// <summary>Write an unprotected copy of an encrypted source (#643).</summary>
    public bool AllowDecrypt { get; init; }
}

/// <summary>
/// Outcome of one <see cref="TermRedactionRunner.Execute"/>: the verified count,
/// every carrier note (survivors, wrapped candidates, NOT SCRUBBED carriers,
/// attachments, whole images, image text not checked) and the run's diagnostics.
/// </summary>
public sealed record TermRedactionResult(
    string InputPath,
    string OutputPath,
    string Text,
    int Count,
    IReadOnlyList<string> CarrierNotes,
    IReadOnlyList<string> Diagnostics,
    bool WholeWord = false,   // #1052 — the match rule is part of the result
    IReadOnlyList<AttachmentRedactionResult>? AttachmentResults = null,   // #1572
                                                                          // #1586 — what the profile removed WHOLE, and whether the output is still
                                                                          // accessible. A removal made without a term match is destruction the user
                                                                          // is entitled to know about.
    IReadOnlyList<RedactedFeatureRemoval>? ProfileRemovals = null,
    bool AccessibilityRemoved = false,
    // #1750: a hyphen- or line-wrapped occurrence excise located but could not
    // structurally remove — still fully readable in the output. Distinct from
    // "excise removed it and a re-read still finds it" (that goes through
    // CarrierNotes' WARNING line); this is "excise never even formed the match".
    bool HasUnremovedWrappedOccurrence = false,
    // The width policy that ran (Refs #1715): whether the removed text's width
    // is still measurable is part of the result, like the match rule.
    WidthPolicy? Width = null)
{
    /// <summary>
    /// True when the run kept the removed text's advance in the content stream
    /// (the keep-layout policies), so its width is still measurable from the file.
    /// </summary>
    public bool WidthMeasurable =>
        Width is WidthPolicy.CollapsePreserveLayout or WidthPolicy.OvershootPreserveLayout;

    /// <summary>Every attachment removed or kept (#1572); never null.</summary>
    public IReadOnlyList<AttachmentRedactionResult> Attachments =>
        AttachmentResults ?? Array.Empty<AttachmentRedactionResult>();

    /// <summary>What the output profile removed whole (#1586); never null.</summary>
    public IReadOnlyList<RedactedFeatureRemoval> Removals =>
        ProfileRemovals ?? Array.Empty<RedactedFeatureRemoval>();
}

/// <summary>
/// The one redact-a-file workflow (#1501): Core's term redaction, carrier
/// reporting, re-encryption and save. <c>excise redact</c>, automation batches and the
/// GUI scripting harness all call it, so what a scripted redaction reports is
/// exactly what the CLI reports.
/// </summary>
/// <remarks>
/// It throws on failure; each front end maps exceptions to its own surface.
/// </remarks>
public static class TermRedactionRunner
{
    public static TermRedactionResult Execute(
        TermRedactionRequest request,
        Action<int, int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.InputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.OutputPath);
        ArgumentException.ThrowIfNullOrEmpty(request.Text);
        ArgumentNullException.ThrowIfNull(request.Options);
        cancellationToken.ThrowIfCancellationRequested();

        var input = new FileInfo(request.InputPath);
        if (!input.Exists)
            throw new FileNotFoundException("The PDF input file does not exist.", input.FullName);

        var outputPath = Path.GetFullPath(request.OutputPath);
        var guardedProgress = CreateProgressCallback(progress, cancellationToken);

        using var document = PdfDocumentLifetime.OpenInputForOutput(
            input.FullName,
            outputPath,
            request.Password);

        var reEncryption = request.AllowDecrypt
            ? null
            : document.GetReEncryptionOptions(request.Password);
        var diagnostics = EncryptionNotes(request, document.IsEncrypted, reEncryption != null).ToList();

        cancellationToken.ThrowIfCancellationRequested();

        // Read before redaction: an image the redaction drops or edits still
        // held whatever it held.
        var mayHoldImageText = ImageTextCoverage.MayHoldImageText(document);

        // #1089/#1187: report verified removals and use the unified Core
        // redaction surface.
        var options = request.Options;
        var redaction = document.RedactText(request.Text, options, guardedProgress);
        // #2028 decision 17: the engine baked the AcroForm widgets excise generated for a dynamic XFA
        // form into their pages before it located anything (#2037); its report names the flatten.
        var generatedXfaFlattened = redaction.Carriers
            .FirstOrDefault(c => c.Carrier.StartsWith(Excise.Xfa.PdfXfaLayout.GeneratedFieldsFlattenedRow, StringComparison.Ordinal))
            ?.Carrier;

        // #916/#905: collect carriers the surgical term policy could not
        // examine before saving, while the document still reflects the output.
        // RedactText already scrubbed, verified and handled attachments.
        var safetyRequest = RedactedCopySafetyRequest.ForTerms(new[] { request.Text }, options, new RedactedCopySafetyOptions
        {
            ScrubMetadata = false,
            ScrubRequestedTerms = false,
            VerifyRequestedTerms = false,
            RunHiddenTextAudit = false,
            RunRasterRedactionAudit = false,
            InspectKeptAttachments = false,
        }) with
        { SavedFileIsChecked = true };
        var carrierNotes = RedactedCopySafetyPolicy.Evaluate(document, safetyRequest).Warnings.ToList();
        if (generatedXfaFlattened != null)
            carrierNotes.Add($"XFA: {generatedXfaFlattened}.");
        // #2413: excise has no OCR, so a term painted into an image (a scan, a
        // screenshot) has no text carrier and was never searched. Say so
        // whenever the file holds an image, instead of letting the count read
        // as covering the pixels.
        if (mayHoldImageText)
            carrierNotes.Add(ImageTextCoverage.RedactionNote);

        cancellationToken.ThrowIfCancellationRequested();
        document.Save(outputPath, reEncryption);
        var savedFileNotes = RedactedCopyWholeFileCheck.OfSavedFile(outputPath, reEncryption?.UserPassword, safetyRequest);
        carrierNotes.AddRange(savedFileNotes);
        carrierNotes.AddRange(OutcomeNotes(request.Text, redaction, savedFileNotes));

        return new TermRedactionResult(
            input.FullName,
            outputPath,
            request.Text,
            redaction.VerifiedRemovals,
            carrierNotes,
            diagnostics,
            redaction.WholeWord,
            redaction.Attachments,
            redaction.Removals,
            redaction.AccessibilityAndInteractivityRemoved,
            // #1750: a term excise located and structurally could not remove —
            // still fully readable in the output — must not be indistinguishable
            // from a clean run at the exit-code level, or a script sees success.
            HasUnremovedWrappedOccurrence:
                redaction.HyphenatedCandidates.Count > 0 || redaction.WordWrapCandidates.Count > 0,
            Width: options.Width);
    }

    private static IEnumerable<string> EncryptionNotes(TermRedactionRequest request, bool isEncrypted, bool isReEncrypted)
    {
        if (isEncrypted && request.AllowDecrypt)
        {
            yield return
                "Warning: --allow-decrypt was passed — output will NOT be encrypted, even though " +
                "the source was. Anyone with the file can read it without a password.";
        }
        else if (isReEncrypted)
        {
            yield return
                "Note: source is encrypted; output is re-encrypted with the same permissions and " +
                "the same password (#643). Pass --allow-decrypt to write an unprotected copy instead.";
        }
    }

    /// <summary>What the redaction left behind, removed besides the term, or could not do, in the order it is reported.</summary>
    private static IEnumerable<string> OutcomeNotes(
        string text, RedactionReport redaction, IReadOnlyList<string> savedFileNotes)
    {
        if (redaction.Survived > 0)
        {
            yield return $"WARNING: {redaction.Survived} occurrence(s) of '{text}' are STILL PRESENT " +
                "after redaction. excise located them and the removal did not land. " +
                "Do not treat this file as redacted.";
        }

        // #1372: a word that a hyphen splits is only joined with the next line of
        // its block. One that goes on elsewhere is STILL PRESENT in the output.
        // Saying so is the point — the reason this leak class went unnoticed is
        // that excise reported plain success over it.
        foreach (var candidate in redaction.HyphenatedCandidates)
        {
            yield return $"NOT REMOVED (hyphen-wrapped): page {candidate.PageNumber} reads {candidate} — " +
                $"'{text}' is split across a line break, so excise could not match it. " +
                "It is still readable in the output by tools that rejoin hyphenated words.";
        }

        // #1750/#1791: a multi-word term continued somewhere other than the
        // next line of its block (another column) is not joined, so this also
        // does not print a bare "0 occurrence(s)" success.
        foreach (var candidate in redaction.WordWrapCandidates)
        {
            yield return $"NOT REMOVED (line-wrapped): page {candidate.PageNumber} reads {candidate} — " +
                $"'{text}' continues across a line break that is not the next line of " +
                "its block, or is drawn in parts, so excise did not match it. It is still fully readable in the output.";
        }

        foreach (var carrier in redaction.Carriers)
        {
            // The note about the saved file already names these places, unless that check failed.
            if (carrier.RefusedReason == Messages.WholeFilePlaceUnread && !savedFileNotes.Contains(Messages.WholeFileCheckFailed)) continue;
            if (!carrier.Scrubbed)
            {
                yield return $"NOT SCRUBBED: {carrier.Carrier} -- {carrier.RefusedReason ?? "no reason recorded"}";
            }
        }

        // #1572: every attachment is named — removed ones so the user knows
        // what the output no longer carries, kept ones with what was checked.
        foreach (var attachment in redaction.Attachments)
        {
            yield return attachment.Disposition == AttachmentDisposition.Removed
                ? $"ATTACHMENT REMOVED: {attachment}"
                : $"ATTACHMENT KEPT: {attachment}";
        }

        // #1187/#1195: fail-closed whole-image removal is secure but destructive
        // collateral and therefore must be explicit in the typed outcome.
        if (redaction.ImagesDroppedWhole > 0)
        {
            yield return $"WHOLE IMAGE REMOVED: {redaction.ImagesDroppedWhole} image(s) were deleted " +
                "entirely because region-level redaction is not available for their encoding " +
                "(e.g. JBIG2). The term is gone, but so is the surrounding image content.";
        }

        if (!redaction.IsCleanSuccess)
        {
            yield return $"{RedactionNoteSummary.NotCleanClosingPrefix} -- see the notes above. Review the output " +
                "before treating the term as removed.";
        }
    }

    private static Action<int, int>? CreateProgressCallback(
        Action<int, int>? progress,
        CancellationToken cancellationToken)
    {
        if (progress == null && !cancellationToken.CanBeCanceled)
            return null;

        return (completed, total) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Invoke(completed, total);
        };
    }
}
