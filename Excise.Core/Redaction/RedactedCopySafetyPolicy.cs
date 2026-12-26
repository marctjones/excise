using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Excise.Core.Document;
using Excise.Core.Operations;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>
/// Applies delivery-neutral scrub and audit policy to an already-redacted
/// document. The caller still owns saving, encryption, presentation, and exit
/// behavior.
/// </summary>
public static class RedactedCopySafetyPolicy
{
    private static readonly string[] InfoKeysToScrub =
    [
        "Title",
        "Author",
        "Subject",
        "Keywords",
        "Creator",
        "Producer",
        "CreationDate",
        "ModDate",
        "Trapped"
    ];

    private const int MinimumTermLength = 3;

    /// <summary>Prefix of the note a redaction of a file repaired on open carries (#2276).</summary>
    public const string SourceRepairedNotePrefix = "SOURCE REPAIRED ON OPEN: ";
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    /// <summary>Evaluate and, where requested, scrub an in-memory document.</summary>
    public static RedactedCopySafetyReport Evaluate(
        PdfDocument document,
        RedactedCopySafetyRequest request)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.RedactionAreas);
        ArgumentNullException.ThrowIfNull(request.RequestedTerms);
        ArgumentNullException.ThrowIfNull(request.Redaction);
        ArgumentNullException.ThrowIfNull(request.Options);

        var warnings = new List<string>();
        var failedStages = new List<RedactedCopySafetyFailureStage>();
        var options = request.Options;
        var redaction = request.Redaction;

        // #1430 — FIRST, before anything below mutates the document.
        //
        // Ordering is the whole point, not a style choice: Evaluate scrubs
        // metadata and embedded files in place. A refusal raised after that
        // would have already destroyed the /Info dictionary and the
        // attachments of a document we are declining to process — "refused"
        // and "modified anyway" at the same time. The product policy
        // (redactionReviewDrafts.safeRedactedCopy) says refuse RATHER THAN
        // silently applying or deleting the marks, so nothing may have
        // happened to the document when we do.
        var unresolvedRedactMarks =
            CountUnresolvedRedactAnnotations(document, warnings, failedStages);
        if (options.RefuseOnUnresolvedRedactAnnotations && unresolvedRedactMarks > 0)
            throw new UnresolvedRedactAnnotationsException(unresolvedRedactMarks);

        var capturedTerms = CleanTerms(request.RedactionAreas.Select(area => area.CapturedText));
        var requestedTerms = CleanTerms(request.RequestedTerms);
        var terms = capturedTerms.Concat(requestedTerms).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // #2567: these were redacted, and are verified, one by one under their own options.
        var reviewedTerms = CleanTerms(request.Reviewed?.Terms.Select(t => t.Term) ?? []);
        var allTerms = terms.Concat(reviewedTerms).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // #2246: an area mark's captured text has the spaces of the selection's
        // word breaks, so a tracked word reads 'K E S T R E L' while the carriers
        // spell it 'KESTREL'. Carriers are scrubbed for it with separators left
        // out; a term the user typed keeps the user's separator rule.
        var termGroups = new[]
        {
            (Terms: capturedTerms, Separators: redaction.Separators.IgnoringSeparators),
            (Terms: requestedTerms, Separators: redaction.Separators),
        }.Where(group => group.Terms.Length > 0).ToArray();

        if (request.SkippedRedactionAreaCount > 0)
        {
            warnings.Add(
                $"{request.SkippedRedactionAreaCount} redaction area(s) were skipped because their page no longer exists.");
        }

        // #2276: a file repaired on open is redacted as the parser reconstructed it.
        // What the damage cut off or overwrote was never read, so it was never
        // checked; say so rather than let the copy pass as a plain success.
        foreach (var loadWarning in request.SourceLoadWarnings ?? document.LoadWarnings)
            warnings.Add(SourceRepairedNotePrefix + loadWarning +
                " The redaction covers only what the repair recovered.");

        // #1572: the attachment decisions that can REFUSE run before anything
        // below mutates the document, for the same reason as #1430 above.
        // Removal refuses a portfolio; keeping redacts each kept file with
        // the captured/requested terms, and refuses a nested PDF it cannot
        // redact.
        List<(Excise.Core.Document.PdfAttachmentGraph.Found File, AttachmentRedactionResult Result)>? keptAttachments = null;
        if (!redaction.KeepAttachments)
        {
            Excise.Core.Document.PdfAttachmentGraph.ThrowIfPortfolio(document);
        }
        else if (options.InspectKeptAttachments && document.RedactionLedger.KeptAttachments == null)
        {
            // One pass: it reports every kept file, checked or not. With captured
            // text in the request its names are read with separators left out
            // (#2246); no caller sends captured text and typed terms together.
            keptAttachments = AttachmentCarrierScrubber.RedactKept(
                document, allTerms, caseSensitive: false, redaction.WholeWord,
                capturedTerms.Length > 0 ? redaction.Separators.IgnoringSeparators : redaction.Separators, depth: 0,
                (nested, term) => nested.RedactText(term, redaction));
        }

        // #1586: the profile's non-metadata removals. The engine pass already
        // did this, so every call here is a no-op on a document that went
        // through it — which is the point: the rows let the safety report say
        // what a redacted copy no longer contains, and the area path had no
        // other way to say it.
        var profileRefusals = new List<CarrierResult>();
        var profileRemovals = RedactionFeatureStripper.Apply(document, redaction, profileRefusals).ToList();
        if (RedactionFeatureStripper.RemoveVoidedSignatures(document, redaction, profileRefusals) is { } signatures)
            profileRemovals.Add(signatures);
        foreach (var row in profileRefusals)
            warnings.Add($"Carrier {row.Carrier}: {row.RefusedReason}");

        var infoFieldsBefore = options.ScrubMetadata
            ? CountScrubbableInfoFields(document)
            : 0;
        var hadXmpMetadata = options.ScrubMetadata &&
            HasXmpMetadata(document, warnings, failedStages);
        var metadataScrubbed = false;
        var attachmentsScrubbed = false;
        var pdfAIdentificationPreserved = false;
        var removedAttachments = new List<AttachmentRedactionResult>();

        if (options.ScrubMetadata)
        {
            try
            {
                // #1507: the same wholesale strip, except that a document which
                // arrived identifying itself as PDF/A keeps that identification.
                // Without this the GUI's redacted-copy flow undid the fix at the
                // engine level — RedactArea preserves the identification and
                // this pass, which runs after it and is on by default, deleted
                // the packet again. Every text carrier still goes; what survives
                // is at most pdfaid part/conformance/rev — and the report says
                // so, because "XMP metadata removed" would then overstate what
                // this pass did.
                pdfAIdentificationPreserved =
                    document.ScrubMetadataPreservingPdfAIdentity(scrubAttachments: false);
                metadataScrubbed = true;
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                AddFailure(
                    RedactedCopySafetyFailureStage.MetadataScrub,
                    "Metadata scrub could not be completed.",
                    warnings,
                    failedStages);
            }
        }

        // #1572: whatever an earlier area pass removed is on the ledger, and is
        // reported whatever this copy's own attachment choice is — a removal
        // the caller did not expect must still be named.
        removedAttachments.AddRange(document.RedactionLedger.RemovedAttachments);
        if (!redaction.KeepAttachments)
        {
            // Every attachment, by every route, each one named.
            try
            {
                removedAttachments.AddRange(Excise.Core.Document.PdfAttachmentGraph.RemoveAll(document));
                attachmentsScrubbed = true;
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                AddFailure(
                    RedactedCopySafetyFailureStage.AttachmentScrub,
                    "Embedded-file scrub could not be completed.",
                    warnings,
                    failedStages);
            }
        }

        // Area redaction itself only has geometry, but interactive workflows
        // can capture the selected text before deleting it. Use only those
        // explicit terms for surgical positionless-carrier cleanup (#916/#943).
        if (options.ScrubRequestedTerms && terms.Length > 0)
        {
            document.RedactionLedger.Kept = request.Reviewed?.AllKept();
            try
            {
                foreach (var group in termGroups)
                {
                    var outcome = PdfDocumentSanitizer.ScrubTerms(
                        document, group.Terms, caseSensitive: false, redaction.Carriers, redaction.CarrierPolicy,
                        redaction.WholeWord, group.Separators);

                    // #1169: a carrier the user set to ReportOnly still holds the
                    // term, and a refused mode did nothing at all. Both are the
                    // user's decision to make and neither may pass silently — the
                    // whole point of the option is that the human is told.
                    foreach (var row in outcome.NeedingAttention)
                    {
                        warnings.Add(row.RefusedReason != null
                            ? $"Carrier {row.Carrier}: {row.RefusedReason} — the redacted text was NOT removed from it."
                            : $"Carrier {row.Carrier}: set to {row.Mode} and it CONTAINS the redacted text — " +
                              "left unchanged on purpose; review it before sharing this copy.");
                    }
                }
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                AddFailure(
                    RedactedCopySafetyFailureStage.RequestedTermScrub,
                    "Requested text could not be scrubbed from every document carrier.",
                    warnings,
                    failedStages);
            }
            finally
            {
                document.RedactionLedger.Kept = null;
            }
        }

        // #2655: one the removal could not take out of the file.
        foreach (var file in removedAttachments.Where(f => !f.IsClean).Distinct())
            warnings.Add($"Attachment {file}.");

        // #1572: kept attachments — reconciled after the term scrub, which
        // drops a file whose name or description holds a term. A kept file
        // that is still there and unchecked or unclean must not pass silently.
        IReadOnlyList<AttachmentRedactionResult> attachmentResults = removedAttachments;
        if (document.RedactionLedger.KeptAttachments is { } already)
        {
            attachmentResults = removedAttachments.Concat(already).ToList();
            foreach (var file in already.Where(k => !k.IsClean))
                warnings.Add($"Kept attachment {file}.");
        }
        else if (keptAttachments != null)
        {
            var kept = AttachmentCarrierScrubber.Reconcile(document, keptAttachments);
            document.RedactionLedger.RecordKeptAttachments(kept);
            attachmentResults = removedAttachments.Concat(kept).ToList();
            foreach (var file in kept.Where(k => !k.IsClean))
                warnings.Add($"Kept attachment {file}.");
        }

        // #1586: an /Alt or /ActualText describing an image an AREA redaction
        // blacked out, with no /MCID link and no removed text to match on, so
        // NEITHER structure-tree pass could check it. Read off the ledger
        // because the GUI calls the void RedactArea overload and drops the
        // engine's report — see PdfDocumentRedactionLedger. Standard keeps the
        // carrier and REPORTS it; a report nobody receives is not one.
        var uncheckableAlt = document.RedactionLedger.UncheckableAlternateText;
        if (uncheckableAlt > 0)
        {
            warnings.Add(
                $"Carrier structure-tree /Alt: {uncheckableAlt} alternate-text element(s) " +
                "have no link to the content they describe, so they could NOT be " +
                "checked — read them before sharing this copy, or use the maximum output " +
                "profile to drop them.");
        }

        // #1751: a width-closing policy that could not close a line says so.
        foreach (var note in document.RedactionLedger.WidthNotes)
            warnings.Add($"{RedactionNoteSummary.WidthNotePrefix}{note}.");

        // #2045: an annotation a redaction removed that the object graph still reaches.
        foreach (var row in document.RedactionLedger.AnnotationCutRefusals)
            warnings.Add($"Carrier {row.Carrier}: {row.RefusedReason}");

        // #2066: a font the area redaction could not take the removed characters out of.
        foreach (var row in document.RedactionLedger.FontScrubRefusals)
            warnings.Add($"Carrier {row.Carrier}: {row.RefusedReason}");

        // #2656: the original of a redacted picture, form or XFA packet that something else still uses.
        foreach (var row in RetainedOriginals.Report(document, document.RedactionLedger.Originals))
            warnings.Add($"Carrier {row.Carrier}: {row.RefusedReason}");

        // #1905: the decorations sized to a redacted text selection went with it.
        if (document.RedactionLedger.DecorationsRemoved > 0)
            profileRemovals = profileRemovals
                .Append(PdfDocumentRedactionExtensions.DecorationRemovalRow(document.RedactionLedger.DecorationsRemoved))
                .ToList();

        // #2142: an area redaction that dropped an image whole removed more than the area.
        if (document.RedactionLedger.ImagesDroppedWhole > 0)
            profileRemovals = profileRemovals
                .Append(RedactionReport.WholeImageRemovalRow(document.RedactionLedger.ImagesDroppedWhole))
                .ToList();

        if (options.RunCarrierAudit)
        {
            // Runs after any surgical scrub so it reports what survived, not
            // what was present before the requested policy executed.
            var carrierAudit = RedactionCarrierAudit.Inspect(
                document, allTerms, redaction.Separators, request.Reviewed?.AllKept());
            if (carrierAudit.HasUnexaminedCarriers)
                warnings.AddRange(carrierAudit.Describe());
        }

        // #2572-#2575: what a damaged file kept from the redaction. RedactText reports the
        // same rows itself, and its callers switch this verification off.
        // A hand-drawn mark over a reviewed word captured that word; the reviewed check covers it.
        var termsToVerify = terms.Except(reviewedTerms, StringComparer.OrdinalIgnoreCase).ToArray();
        // #2670: both checks read every page, and a page's letters are not kept for the second.
        var pageTexts = new Dictionary<int, string[]>();
        if (options.VerifyRequestedTerms && (terms.Length > 0 || request.RedactionAreas.Count > 0))
            AddUnreadText(document, new UnreadTextAudit.Search(
                terms, CaseSensitive: false, redaction.WholeWord, redaction.Separators),
                termsToVerify.Any(IsLongEnoughToVerify) ? pageTexts : null, warnings, failedStages);

        var contentStatus = VerifyRequestedTerms(
            document,
            termsToVerify,
            pageTexts,
            options,
            redaction.Separators,
            out var checkedTermCount,
            out var remainingTermCount,
            out var skippedShortTermCount,
            warnings,
            failedStages);
        var reviewed = CheckReviewedTerms(
            request.Reviewed, warnings, failedStages, ref contentStatus, ref checkedTermCount, ref remainingTermCount);
        foreach (var left in document.RedactionLedger.MarkedLettersLeft)
        {
            warnings.Add($"Marked text was not fully removed: {left}. Do not share this copy.");
            contentStatus = RedactedContentVerificationStatus.Warning;
        }
        if (reviewed.Count > 0)
            profileRemovals = profileRemovals.Concat(reviewed.SelectMany(RemovalsOf))
                .GroupBy(r => (r.Feature, r.Detail)).Select(g => g.First() with { Count = g.Sum(r => r.Count) }).ToList();
        var hiddenTextStatus = RunHiddenTextAudit(
            document,
            options,
            out var hiddenTextFindingCount,
            warnings,
            failedStages);
        var rasterAuditStatus = RunRasterRedactionAudit(
            document,
            request.RedactionAreas,
            options,
            out var remainingRasterOverlapCount,
            warnings,
            failedStages);

        // #1586: Maximum destroys the document's accessibility and
        // interactivity, and the issue requires the report to SAY so. A warning,
        // not a quiet field: the user chose a destructive profile and the copy
        // they are about to ship will not read correctly to a screen reader,
        // will not submit, and has no bookmarks, links or comments.
        if (RedactionFeatureStripper.DestroysAccessibility(redaction))
        {
            warnings.Add(
                "Maximum profile: this copy is NO LONGER accessible or interactive. Forms and " +
                "annotations are flattened, and bookmarks, links, comments, field names and " +
                "alternate text have been removed. It will not pass PDF/UA and will not read " +
                "correctly to a screen reader.");
        }

        return new RedactedCopySafetyReport
        {
            RedactionAreaCount = request.RedactionAreas.Count,
            SkippedRedactionAreaCount = request.SkippedRedactionAreaCount,
            RequestedTermCount = allTerms.Length,
            ReviewedTerms = reviewed,
            CheckedTermCount = checkedTermCount,
            RemainingTermCount = remainingTermCount,
            SkippedShortTermCount = skippedShortTermCount,
            ContentVerificationStatus = contentStatus,
            MetadataScrubbed = metadataScrubbed,
            InfoFieldsScrubbed = metadataScrubbed ? infoFieldsBefore : 0,
            HadXmpMetadata = hadXmpMetadata,
            AttachmentsScrubbed = attachmentsScrubbed,
            EmbeddedFileCountBefore = removedAttachments.Count,
            HiddenTextAuditStatus = hiddenTextStatus,
            HiddenTextFindingCount = hiddenTextFindingCount,
            RasterRedactionAuditStatus = rasterAuditStatus,
            RemainingRasterOverlapCount = remainingRasterOverlapCount,
            FailedStages = failedStages,
            Warnings = request.Reviewed == null ? warnings : warnings.Distinct().ToList(),
            UnresolvedRedactAnnotationCount = unresolvedRedactMarks,
            PdfAIdentificationPreserved = pdfAIdentificationPreserved,   // #1507
            Attachments = attachmentResults,                             // #1572
            XfaRemovals = document.RedactionLedger.XfaRemovals.ToList(), // #1574
            Profile = redaction.Profile,                                 // #1586
            ProfileRemovals = profileRemovals,
            AccessibilityAndInteractivityRemoved = RedactionFeatureStripper.DestroysAccessibility(redaction),
        };
    }

    /// <summary>
    /// Count incoming <c>/Redact</c> annotations (§12.5.6.23) — reviewer marks
    /// proposing removal, whose content is still entirely present until
    /// applied (#1430).
    /// </summary>
    /// <remarks>
    /// An inspection failure is REPORTED, not treated as zero and not treated
    /// as a refusal. Returning 0 would silently claim the document is clean on
    /// exactly the malformed files where that is least knowable; refusing on
    /// any unreadable annotation would block ordinary saves of documents that
    /// have no marks at all. Surfacing it is the project's "surface, don't
    /// guess" carrier policy, and it reaches the user because a failed stage
    /// sets <see cref="RedactedCopySafetyReport.HasWarnings"/>.
    /// </remarks>
    private static int CountUnresolvedRedactAnnotations(
        PdfDocument document,
        List<string> warnings,
        List<RedactedCopySafetyFailureStage> failedStages)
    {
        try
        {
            var count = 0;
            for (var page = 1; page <= document.PageCount; page++)
                foreach (var annotation in document.GetPage(page).GetAnnotations())
                    if (annotation.Subtype == PdfAnnotationSubtype.Redact)
                        count++;
            return count;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            AddFailure(
                RedactedCopySafetyFailureStage.UnresolvedRedactAnnotationInspection,
                "Incoming /Redact annotations could not be inspected, so whether this " +
                "document carries unresolved redaction marks is unknown.",
                warnings,
                failedStages);
            return 0;
        }
    }

    /// <param name="pageTexts">Filled with <see cref="PageTexts"/> of each page read, when given.</param>
    private static void AddUnreadText(
        PdfDocument document,
        UnreadTextAudit.Search search,
        Dictionary<int, string[]>? pageTexts,
        List<string> warnings,
        List<RedactedCopySafetyFailureStage> failedStages)
    {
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
                warnings.Add($"Carrier {row.Carrier}: {row.RefusedReason}");
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            AddFailure(
                RedactedCopySafetyFailureStage.ContentVerification,
                "Damaged parts of the document could not be checked for the redacted text.",
                warnings,
                failedStages);
        }
    }

    private static RedactedContentVerificationStatus VerifyRequestedTerms(
        PdfDocument document,
        IReadOnlyList<string> terms,
        IReadOnlyDictionary<int, string[]> pageTexts,
        RedactedCopySafetyOptions options,
        Excise.Core.Text.SeparatorMatching separators,
        out int checkedTermCount,
        out int remainingTermCount,
        out int skippedShortTermCount,
        List<string> warnings,
        List<RedactedCopySafetyFailureStage> failedStages)
    {
        checkedTermCount = 0;
        remainingTermCount = 0;
        skippedShortTermCount = 0;

        if (!options.VerifyRequestedTerms || terms.Count == 0)
            return RedactedContentVerificationStatus.NotChecked;

        var checkedTerms = terms
            .Where(IsLongEnoughToVerify)
            .ToArray();
        skippedShortTermCount = terms.Count - checkedTerms.Length;

        if (checkedTerms.Length == 0)
            return RedactedContentVerificationStatus.NotChecked;

        try
        {
            // #1880: matched as the page matcher matches, so a typographic
            // spelling it would have removed does not verify clean; under the
            // redaction's own separator and accent rule, so a spelling it
            // should have removed ('café' for 'cafe') does not either. #2246:
            // with separators left out, so a survivor the page text reads as
            // spaced letters ('S E C R E T') does not verify clean.
            var documentText = ExtractDocumentText(document, pageTexts);
            checkedTermCount = checkedTerms.Length;
            remainingTermCount = checkedTerms.Count(term =>
                TermMatch.Holds(documentText, [term], caseSensitive: false, wholeWord: false, separators.IgnoringSeparators));

            if (remainingTermCount > 0)
            {
                warnings.Add(
                    $"{remainingTermCount} requested redaction term(s) still appear in extracted page text.");
                return RedactedContentVerificationStatus.Warning;
            }

            return RedactedContentVerificationStatus.Verified;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            AddFailure(
                RedactedCopySafetyFailureStage.ContentVerification,
                "Removed-text verification could not be completed.",
                warnings,
                failedStages);
            return RedactedContentVerificationStatus.Warning;
        }
    }

    /// <summary>
    /// #2567: read the copy again for each reviewed term. A match left on purpose is no warning; one that was
    /// to go and is still there is, and so is one that was to stay and is gone.
    /// </summary>
    private static IReadOnlyList<ReviewedTermOutcome> CheckReviewedTerms(
        ReviewedRedaction? reviewed,
        List<string> warnings,
        List<RedactedCopySafetyFailureStage> failedStages,
        ref RedactedContentVerificationStatus status,
        ref int checkedTermCount,
        ref int remainingTermCount)
    {
        if (reviewed == null) return [];
        try
        {
            var outcomes = reviewed.Verify();
            foreach (var outcome in outcomes)
            {
                foreach (var row in outcome.Report.Carriers.Where(c => c.RefusedReason != null))
                    warnings.Add($"Carrier {row.Carrier}: {row.RefusedReason}");
                if (outcome.RestatedCount > 0)
                    warnings.Add($"{outcome.RestatedCount} marked-content value(s) still read '{outcome.Term}' to other programs.");
            }

            var unclean = outcomes.Count(o => o.FailedPages.Count > 0 || o.LostPages.Count > 0 || o.RestatedCount > 0
                || o.Report.HyphenatedCandidates.Count > 0 || o.Report.WordWrapCandidates.Count > 0);
            checkedTermCount += outcomes.Count;
            remainingTermCount += outcomes.Count(o => o.FailedPages.Count > 0);
            if (unclean > 0) status = RedactedContentVerificationStatus.Warning;
            else if (status == RedactedContentVerificationStatus.NotChecked && outcomes.Count > 0)
                status = RedactedContentVerificationStatus.Verified;
            return outcomes;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            AddFailure(
                RedactedCopySafetyFailureStage.ContentVerification,
                "Removed-text verification could not be completed.",
                warnings,
                failedStages);
            status = RedactedContentVerificationStatus.Warning;
            return [];
        }
    }

    private static IEnumerable<RedactedFeatureRemoval> RemovalsOf(ReviewedTermOutcome outcome) =>
        outcome.Report.ImagesDroppedWhole > 0
            ? outcome.Report.Removals.Append(RedactionReport.WholeImageRemovalRow(outcome.Report.ImagesDroppedWhole))
            : outcome.Report.Removals;

    private static RedactedContentVerificationStatus RunHiddenTextAudit(
        PdfDocument document,
        RedactedCopySafetyOptions options,
        out int hiddenTextFindingCount,
        List<string> warnings,
        List<RedactedCopySafetyFailureStage> failedStages)
    {
        hiddenTextFindingCount = 0;
        if (!options.RunHiddenTextAudit)
            return RedactedContentVerificationStatus.NotChecked;

        try
        {
            hiddenTextFindingCount = HiddenTextDetector
                .Scan(document, includeVisibleFailedRedactions: true)
                .Count;
            if (hiddenTextFindingCount > 0)
            {
                warnings.Add(
                    $"{hiddenTextFindingCount} structurally hidden text finding(s) remain for manual review.");
                return RedactedContentVerificationStatus.Warning;
            }

            return RedactedContentVerificationStatus.Verified;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            AddFailure(
                RedactedCopySafetyFailureStage.HiddenTextAudit,
                "Hidden-text audit could not be completed.",
                warnings,
                failedStages);
            return RedactedContentVerificationStatus.Warning;
        }
    }

    private static RedactedContentVerificationStatus RunRasterRedactionAudit(
        PdfDocument document,
        IReadOnlyList<RedactedCopySafetyArea> areas,
        RedactedCopySafetyOptions options,
        out int remainingRasterOverlapCount,
        List<string> warnings,
        List<RedactedCopySafetyFailureStage> failedStages)
    {
        remainingRasterOverlapCount = 0;
        if (!options.RunRasterRedactionAudit || areas.Count == 0)
            return RedactedContentVerificationStatus.NotChecked;

        try
        {
            foreach (var area in areas)
            {
                if (area.PageNumber < 1 || area.PageNumber > document.PageCount)
                    continue;

                var page = document.GetPage(area.PageNumber);
                var contentArea = PdfCoordinateMapper
                    .ToContentPoints(page, area.PageArea)
                    .ToPdfRectangle()
                    .Normalize();
                remainingRasterOverlapCount += CountRasterOverlaps(page, contentArea);
            }

            if (remainingRasterOverlapCount > 0)
            {
                warnings.Add(
                    $"{remainingRasterOverlapCount} raster image invocation(s) still overlap redaction area(s); manual review or raster redaction is required.");
                return RedactedContentVerificationStatus.Warning;
            }

            return RedactedContentVerificationStatus.Verified;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            AddFailure(
                RedactedCopySafetyFailureStage.RasterRedactionAudit,
                "Raster redaction audit could not be completed.",
                warnings,
                failedStages);
            return RedactedContentVerificationStatus.Warning;
        }
    }

    // The operators come from this fresh parse, so every one carries the stamp;
    // a missing one throws and the audit reports it could not be completed.
    private static int CountRasterOverlaps(PdfPage page, PdfRectangle redactionArea) =>
        page.GetContentStream().Operators.Count(op => op.Name switch
        {
            "Do" => op.GetName(0) is { Length: > 0 } name
                    && page.GetXObject(name) is PdfStream stream
                    && string.Equals(stream.GetNameOrNull("Subtype"), "Image", StringComparison.Ordinal)
                    && op.GraphicsTransform!.Value.UnitSquareBounds().IntersectsWith(redactionArea),
            "BI" => op.BoundingBox!.Value.IntersectsWith(redactionArea),
            _ => false,
        });

    private static int CountScrubbableInfoFields(PdfDocument document) =>
        document.Info == null
            ? 0
            : InfoKeysToScrub.Count(key => document.Info.ContainsKey(key));

    private static bool HasXmpMetadata(
        PdfDocument document,
        List<string> warnings,
        List<RedactedCopySafetyFailureStage> failedStages)
    {
        try
        {
            return document.GetXmpMetadata() != null;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            AddFailure(
                RedactedCopySafetyFailureStage.MetadataInspection,
                "XMP metadata could not be inspected before scrub.",
                warnings,
                failedStages);
            return false;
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

    private static string[] CleanTerms(IEnumerable<string?> raw) => raw
        .Where(term => !string.IsNullOrWhiteSpace(term))
        .Select(term => NormalizeForSearch(term!))
        .Where(term => !string.IsNullOrWhiteSpace(term))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private static string NormalizeForSearch(string value) =>
        Whitespace.Replace(value.Trim(), " ");

    private static void AddFailure(
        RedactedCopySafetyFailureStage stage,
        string warning,
        List<string> warnings,
        List<RedactedCopySafetyFailureStage> failedStages)
    {
        warnings.Add(warning);
        if (!failedStages.Contains(stage))
            failedStages.Add(stage);
    }
}
