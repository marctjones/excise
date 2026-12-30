using System;
using System.Collections.Generic;
using System.Threading;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Redaction;

namespace Excise.Core.Redaction.Recovery;

/// <summary>
/// #1587 — runs every recovery channel that needs nothing but the PDF, and
/// assembles the one <see cref="RecoveryReport"/>.
///
/// <para><b>What is NOT here, and why that is deliberate.</b> The width-residue
/// channel needs a word list and lives outside this assembly
/// (<c>ResidueRecoveryEngine</c> in Excise.Rendering); the caller adds its
/// findings to the same builder. The report is one model either way — which is the point of
/// #1587 — and a caller that runs fewer channels says so through
/// <see cref="RecoveryReportBuilder.ChannelSkipped"/> instead of producing a
/// report that silently reads like full coverage.</para>
///
/// <para><b>#1690 — the TEXT focus.</b> By default this runs the Tier 1
/// channels only: the deferred image channels (<c>covered-image</c>,
/// <c>image-layer</c>) are declared SKIPPED with their reason. The OCR
/// differential is always declared SKIPPED: excise has no OCR (#2413). The image
/// channels are deferred, not
/// deleted — <see cref="RecoveryScanOptions.IncludingDeferred"/> runs them, and
/// the bench still measures them. See <see cref="RecoveryChannelTiers"/>, whose
/// <see cref="RecoveryChannelTiers.BlindSpot"/> is what a skipping report must
/// say out loud.</para>
///
/// <para>Runs only when an audit asks. Nothing here is on the open or render
/// path: <see cref="PdfPage.Letters"/> and one content-stream walk per page are
/// not free, and a viewer must not pay for a tool it did not invoke.</para>
/// </summary>
public static class RecoveryScanner
{
    /// <summary>Channel names, so callers and tests agree on the vocabulary.</summary>
    public static class Channels
    {
        public const string HiddenText = "hidden-text";
        public const string Carrier = "carrier";
        public const string MarkedContent = "marked-content";
        public const string CoveredImage = "covered-image";
        public const string CoveredVector = "covered-vector";
        public const string ImageLayer = "image-layer";
        public const string FormField = "form-field";
        public const string Residue = "residue";
        public const string OcrDifferential = "ocr-differential";
        public const string PriorRevision = "prior-revision";
        public const string MarkRegion = "mark-region";
        public const string Thumbnail = "thumbnail";
        public const string Attachment = "attachment";
        public const string Xfa = "xfa";
        public const string Spacing = "spacing";
        public const string BrokenText = "broken-text";
        public const string ScanBox = "scan-box";
        public const string Bookmark = "bookmark";

        /// <summary>
        /// Every channel name this assembly knows, so a caller declaring what
        /// it did NOT run can derive the list instead of hand-copying it.
        ///
        /// <para>The CLI's residue-only path used to hand-list six of them and
        /// silently omitted the rest, which is the #1181 Coverage failure in
        /// miniature: a report over six declared channels read like one over
        /// fourteen. Deriving makes adding a channel enough.</para>
        /// </summary>
        public static IReadOnlyList<string> All { get; } = new[]
        {
            HiddenText, Carrier, MarkedContent, CoveredImage, CoveredVector,
            ImageLayer, FormField, Residue, OcrDifferential, PriorRevision,
            MarkRegion, Thumbnail, Attachment, Xfa, Spacing, BrokenText, ScanBox, Bookmark,
        };
    }

    /// <summary>
    /// Run the document-only channels into a builder the caller can add more to.
    /// </summary>
    /// <param name="pdfBytes">
    /// The file's literal bytes, enabling the PRIOR-REVISION channel. Optional
    /// only because an already-open <see cref="PdfDocument"/> cannot produce
    /// them — the channel needs the file's prefix to walk <c>/Prev</c>.
    ///
    /// <para>⚠️ When null the channel is declared SKIPPED, with the reason. It
    /// used to be neither run nor declared (#1665): one caller existed, in the
    /// CLI, and every library caller — including the bench's own real-world
    /// survey — silently got a report with no prior-revision channel in it and
    /// no way to notice. A report over thirteen channels must not read like one
    /// over fourteen, which is what ChannelsRun/ChannelsSkipped are for.</para>
    /// </param>
    public static RecoveryReportBuilder ScanInto(
        PdfDocument document,
        RecoveryReportBuilder builder,
        CancellationToken cancellationToken = default,
        IReadOnlyList<string>? dictionary = null,
        byte[]? pdfBytes = null,
        RecoveryScanOptions? options = null)
    {
        ScanWithHits(document, builder, cancellationToken, dictionary, pdfBytes, options);
        return builder;
    }

    /// <summary>What two channels found, as they found it: more than a report keeps, such as text the reader can already see.</summary>
    internal sealed record ScanHits(
        IReadOnlyList<HiddenTextRecord> HiddenText,
        IReadOnlyList<CarrierTextRecovery.CarrierText> Carriers);

    /// <summary><see cref="ScanInto"/>, for a caller that also lists what the hidden text and carrier channels found.</summary>
    internal static ScanHits ScanWithHits(
        PdfDocument document,
        RecoveryReportBuilder builder,
        CancellationToken cancellationToken,
        IReadOnlyList<string>? dictionary,
        byte[]? pdfBytes,
        RecoveryScanOptions? options)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(builder);
        options ??= RecoveryScanOptions.Default;

        // Each step's share of the time, measured on long documents. A step that goes page by page moves within its share.
        var steps = new Steps(options.Progress, document.PageCount, cancellationToken);
        var unreadMarks = new List<string>();
        var marks = RedactionMarkDetector.Detect(document, steps.Next(5), unreadMarks.Add);
        AddIncomplete(builder, "Redaction marks (partial)", unreadMarks);
        builder.AddMarks(marks);

        var hiddenText = AddHiddenText(document, builder, cancellationToken, steps.Next(25));
        AddMarkRegionText(document, marks, builder, cancellationToken, steps.Next(2));
        steps.Next(50);
        var carriers = CarrierTextRecovery.Scan(document, cancellationToken);
        AddIncomplete(builder, "Text outside the pages (partial)",
            [.. WholeFileCheck.Find(document, [], isKept: null, isSavedFile: false).Unread.Select(place => $"{place.Describe()} could not be read, so it was not searched")]);
        var visibleCarrierText = AddCarriers(carriers, builder, cancellationToken);
        AddMarkedContent(document, builder, cancellationToken, steps.Next(2));
        AddCoveredContent(document, builder, cancellationToken, options, steps.Next(1));
        steps.Next(3);
        AddFormFields(document, builder, visibleCarrierText, cancellationToken);
        AddResidualArtefacts(document, builder, cancellationToken);
        AddXfaValues(document, builder, cancellationToken);
        AddImageLayerLeaks(document, builder, cancellationToken, options);
        AddMarkFits(document, marks, builder, dictionary, options, cancellationToken);
        AddSpacing(document, marks, builder, cancellationToken, steps.Next(2));
        AddBrokenText(document, marks, builder, cancellationToken);
        AddBookmarks(document, marks, builder, cancellationToken);
        AddScanBoxes(document, marks, ScanPagesOf(hiddenText), options.DrawPage, builder, cancellationToken, steps.Next(Steps.Drawing));
        steps.Next(10);
        AddPriorRevision(pdfBytes, builder, cancellationToken);
        steps.Next(0);

        // #2413: no OCR engine, so text inside images is never checked. Declared
        // here, not by each caller, so no report can read as covering it.
        builder.ChannelSkipped(Channels.OcrDifferential,
            RecoveryChannelTiers.DeferralReason(Channels.OcrDifferential));

        return new ScanHits(hiddenText, carriers);
    }

    /// <summary>
    /// Convenience overload. ⚠️ Declares the prior-revision channel SKIPPED,
    /// because a <see cref="PdfDocument"/> cannot supply the bytes it needs.
    /// Prefer the byte overload when you have them.
    /// </summary>
    public static RecoveryReport Scan(
        PdfDocument document,
        CancellationToken cancellationToken = default,
        RecoveryScanOptions? options = null)
        => ScanInto(document, new RecoveryReportBuilder(), cancellationToken, null, null, options).Build();

    /// <summary>
    /// Every document-only channel INCLUDING prior-revision. This is the
    /// overload a caller with the file should use (#1665).
    /// </summary>
    public static RecoveryReport Scan(
        byte[] pdfBytes,
        CancellationToken cancellationToken = default,
        RecoveryScanOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        using var document = PdfDocument.Open(pdfBytes);
        return ScanInto(document, new RecoveryReportBuilder(), cancellationToken, null, pdfBytes, options).Build();
    }

    /// <summary>
    /// #1592 — text earlier revisions still hold. An incremental update leaves
    /// the pre-redaction document whole at the front of the file.
    ///
    /// <para>Lived in the CLI handler until #1665. Moved here so there is ONE
    /// implementation: the CLI had the only correct call, and the library had
    /// none.</para>
    /// </summary>
    private static void AddPriorRevision(
        byte[]? pdfBytes, RecoveryReportBuilder builder, CancellationToken cancellationToken)
    {
        if (pdfBytes == null)
        {
            builder.ChannelSkipped(Channels.PriorRevision,
                "needs the file bytes to walk /Prev; call RecoveryScanner.Scan(byte[]) " +
                "or pass pdfBytes to ScanInto");
            return;
        }

        var (findings, summary) = PriorRevisionRecovery.Scan(pdfBytes, cancellationToken);
        builder.ChannelRan(Channels.PriorRevision);

        // An earlier revision excise cannot open is NOT evidence that it is
        // clean -- another tool may well read it -- so the shortfall is
        // reported rather than swallowed.
        if (summary.RevisionsUnreadable > 0 || summary.PagesUnreadable > 0)
        {
            var shortfall = new List<string>();
            if (summary.RevisionsUnreadable > 0)
                shortfall.Add($"{summary.RevisionsUnreadable} of {summary.RevisionCount} revision(s) would not parse; " +
                    $"{summary.RevisionsParsed} read, {summary.PagesRemoved} page(s) gone since the earliest");
            if (summary.PagesUnreadable > 0)
                shortfall.Add($"{summary.PagesUnreadable} page(s) of an earlier revision would not lay out, " +
                    "so their words were not compared");
            builder.ChannelSkipped(Channels.PriorRevision + " (partial)", string.Join("; ", shortfall));
        }

        foreach (var finding in findings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            builder.AddFinding(RecoveredFinding.Certain(
                Channels.PriorRevision,
                $"revision {finding.RevisionIndex} of {summary.RevisionCount}",
                finding.Text,
                new RecoveryLocation(finding.PageNumber, finding.Rect, "prior-revision glyph boxes")));
        }
    }

    /// <summary>How far a scan has come, and the place where it can be stopped.</summary>
    private sealed class Steps(IProgress<int>? progress, int pageCount, CancellationToken cancellationToken)
    {
        /// <summary>Drawing the pages of a scan takes as long as all the rest or longer. It comes on top of the other shares.</summary>
        public const int Drawing = 100;

        private int _done;
        private int _share;

        /// <summary>The step before is done and one with this share of the whole begins. Returns what to call before each page.</summary>
        public Action<int> Next(int share)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _done += _share;
            _share = share;
            progress?.Report(_done * 100 / (100 + Drawing));
            var done = _done;
            return page =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report((done + share * (page - 1) / Math.Max(1, pageCount)) * 100 / (100 + Drawing));
            };
        }
    }

    private static List<HiddenTextRecord> AddHiddenText(
        PdfDocument document, RecoveryReportBuilder builder, CancellationToken cancellationToken, Action<int> beforePage)
    {
        builder.ChannelRan(Channels.HiddenText);
        var hits = new List<HiddenTextRecord>();
        var labels = new List<HiddenTextRecord>();
        foreach (var hit in HiddenTextDetector.ScanForAudit(document, beforePage, labels))
        {
            cancellationToken.ThrowIfCancellationRequested();
            hits.Add(hit);
            builder.AddFinding(
                RecoveredFinding.Certain(
                    Channels.HiddenText, hit.HiddenBy, hit.Text,
                    new RecoveryLocation(hit.PageNumber, hit.BoundingBox, "glyph boxes")) with { IsScanText = hit.IsScanText, Words = hit.Words },
                // The detector knows exactly which fill covered this run; the
                // hint keeps the link exact instead of re-deriving it.
                hit.ObstructionBox);
        }
        foreach (var label in labels) builder.AddLabel(label.PageNumber, label.BoundingBox, label.Text);
        return hits;
    }

    /// <summary>The pages with the searchable text of a scan.</summary>
    private static SortedSet<int> ScanPagesOf(IEnumerable<HiddenTextRecord> hiddenText) =>
        [.. hiddenText.Where(hit => hit.IsScanText).Select(hit => hit.PageNumber)];

    /// <summary>Words blacked out in the picture of a scan that its searchable text still holds.</summary>
    private static void AddScanBoxes(
        PdfDocument document, IReadOnlyList<RedactionMark> marks, SortedSet<int> scanPages, Func<PdfPage, CancellationToken, ScanPicture>? drawPage,
        RecoveryReportBuilder builder, CancellationToken cancellationToken, Action<int> beforePage)
    {
        if (drawPage == null)
        {
            builder.ChannelSkipped(Channels.ScanBox, "needs the pages drawn, and this caller does not draw");
            return;
        }
        builder.ChannelRan(Channels.ScanBox);
        foreach (var hit in ScanBoxRecovery.Scan(
                     document, scanPages, drawPage, reason => builder.ChannelSkipped(Channels.ScanBox + " (partial)", reason),
                     beforePage, cancellationToken))
        {
            // A box that the page draws is in the picture too, and the hidden-text channel has read under it.
            if (marks.Any(mark => mark.PageNumber == hit.PageNumber && RecoveryReportBuilder.OverlapFraction(hit.Area, mark.Rect) >= 0.5))
                continue;
            builder.AddFinding(
                RecoveredFinding.Certain(
                    Channels.ScanBox, ScanBoxRecovery.Carrier, hit.Text, new RecoveryLocation(hit.PageNumber, hit.Area, "word boxes")),
                hit.Box);
        }
    }

    /// <summary>
    /// #1606 — text still inside an ANNOTATION-derived mark. The one channel
    /// that reads the page instead of watching draw order, which is what makes
    /// it the only one that can see an unapplied /Redact annotation or a box
    /// drawn as an annotation.
    /// </summary>
    private static void AddMarkRegionText(
        PdfDocument document,
        IReadOnlyList<RedactionMark> marks,
        RecoveryReportBuilder builder,
        CancellationToken cancellationToken,
        Action<int> beforePage)
    {
        builder.ChannelRan(Channels.MarkRegion);
        foreach (var hit in MarkRegionTextRecovery.Scan(
                     document, marks, reason => builder.ChannelSkipped(Channels.MarkRegion + " (partial)", reason), beforePage))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (hit.IsLabel)
            {
                builder.AddLabel(hit.PageNumber, hit.Rect, hit.Text);
                continue;
            }
            builder.AddFinding(RecoveredFinding.Certain(
                Channels.MarkRegion, hit.Kind, hit.Text,
                new RecoveryLocation(hit.PageNumber, hit.Rect, "glyph boxes inside the mark")));
        }
    }

    /// <summary>
    /// Reports what the carrier scan found and returns the values it judged ALREADY VISIBLE to
    /// a reader, so a later channel does not report the same string as hidden.
    /// </summary>
    private static HashSet<string> AddCarriers(
        IReadOnlyList<CarrierTextRecovery.CarrierText> carriers, RecoveryReportBuilder builder, CancellationToken cancellationToken)
    {
        var visible = new HashSet<string>(StringComparer.Ordinal);
        builder.ChannelRan(Channels.Carrier);
        foreach (var carrier in carriers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Its own channel reports it, with the enclosed glyphs' location.
            if (carrier.Carrier.StartsWith("marked-content", StringComparison.Ordinal)) continue;

            // The carrier scan classifies what it finds, and the recovery model
            // has a confidence class for each. Collapsing them all to Certain
            // would report a document TITLE and an unopened attachment as
            // recovered text, and set the "text was recovered" exit code on a
            // document with no leak at all.
            if (carrier.VisibleElsewhere)
            {
                // The reader can already see it. Remember the string: the
                // form-field channel looks at the same values from the other
                // side and has no visibility model of its own.
                visible.Add(carrier.Text);
                continue;
            }

            // Page 0 means the carrier could not be placed. It keeps no
            // location, so the report files it document-level -- an honest
            // "this text is in the file somewhere" rather than a position the
            // channel does not have.
            var location = carrier.PageNumber > 0 && carrier.Area is { } rect
                ? new RecoveryLocation(carrier.PageNumber, rect,
                    carrier.Carrier.StartsWith("annotation", StringComparison.Ordinal)
                        ? "annotation /Rect" : "MCID content")
                : null;

            // Presence is "something is there", never a decoded value — which is
            // exactly what PresentOnly means here.
            builder.AddFinding(carrier.Kind == CarrierTextRecovery.CarrierFindingKind.Presence
                // PresentOnly deliberately has no Text: a description of what is
                // there is not a recovered value, and putting it in the text slot
                // is how a description becomes an "answer". It rides in the
                // carrier label instead.
                ? RecoveredFinding.PresentOnly(
                    Channels.Carrier, $"{carrier.Carrier}: {carrier.Text}", location)
                : RecoveredFinding.Certain(Channels.Carrier, carrier.Carrier, carrier.Text, location));
        }

        return visible;
    }

    private static void AddMarkedContent(
        PdfDocument document, RecoveryReportBuilder builder, CancellationToken cancellationToken, Action<int> beforePage)
    {
        builder.ChannelRan(Channels.MarkedContent);
        foreach (var hit in MarkedContentTextRecovery.Scan(
                     document, reason => builder.ChannelSkipped(Channels.MarkedContent + " (partial)", reason), beforePage))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var carrier = hit.NamedPropertyList
                ? $"{hit.Carrier} (named property list)"
                : hit.Carrier;
            var location = hit.Enclosed is { } box
                ? new RecoveryLocation(hit.PageNumber, box, "enclosed glyph boxes")
                : null;
            builder.AddFinding(RecoveredFinding.Certain(
                Channels.MarkedContent, carrier, hit.Text, location));
        }
    }

    /// <summary>
    /// #1690 — the VECTOR half is Tier 1 and always runs; the RASTER half is
    /// deferred. Split by filtering what is EMITTED, not by splitting the
    /// class: one walk finds both, the cost is paid either way, and a second
    /// scanner would be a second thing to keep in step.
    /// </summary>
    private static void AddCoveredContent(
        PdfDocument document, RecoveryReportBuilder builder, CancellationToken cancellationToken,
        RecoveryScanOptions options, Action<int> beforePage)
    {
        builder.ChannelRan(Channels.CoveredVector);
        if (options.IncludeDeferredChannels)
            builder.ChannelRan(Channels.CoveredImage);
        else
            builder.ChannelSkipped(Channels.CoveredImage,
                RecoveryChannelTiers.DeferralReason(Channels.CoveredImage));

        foreach (var hit in CoveredContentRecovery.Scan(
                     document, reason => builder.ChannelSkipped(Channels.CoveredVector + " (partial)", reason), beforePage))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var isImage = hit.Kind == "image";
            if (isImage && !options.IncludeDeferredChannels) continue;
            var channel = isImage ? Channels.CoveredImage : Channels.CoveredVector;
            builder.AddFinding(
                RecoveredFinding.PresentOnly(
                    channel, hit.Description,
                    new RecoveryLocation(hit.PageNumber, hit.Covered, "covered content box")),
                hit.Obstruction);
        }
    }

    /// <summary>
    /// #1592 — containers whose contents predate the redaction: page
    /// thumbnails and embedded files. Reported present-only; the channel names
    /// the leak and does not decode it.
    /// </summary>
    private static void AddResidualArtefacts(
        PdfDocument document, RecoveryReportBuilder builder, CancellationToken cancellationToken)
    {
        builder.ChannelRan(Channels.Thumbnail);
        builder.ChannelRan(Channels.Attachment);
        foreach (var artefact in ResidualArtefactRecovery.Scan(
                     document, reason => builder.ChannelSkipped(Channels.Thumbnail + " (partial)", reason)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var channel = artefact.Kind == "thumbnail" ? Channels.Thumbnail : Channels.Attachment;
            // A thumbnail covers its whole page, so it gets no rectangle: a box
            // the size of the page would link to every mark on it and say
            // nothing. It is the PAGE that leaks, and the report says so.
            builder.AddFinding(RecoveredFinding.PresentOnly(
                channel, artefact.Description,
                artefact.PageNumber > 0
                    ? new RecoveryLocation(artefact.PageNumber, document.GetPage(artefact.PageNumber).CropBox,
                        "whole page")
                    : null));
        }
    }

    /// <summary>#1689 — what the spacing on a redacted line can tell about the removed text.</summary>
    private static void AddSpacing(
        PdfDocument document, IReadOnlyList<RedactionMark> marks, RecoveryReportBuilder builder, CancellationToken cancellationToken,
        Action<int> beforePage)
    {
        builder.ChannelRan(Channels.Spacing);
        foreach (var finding in LineSpacingRecovery.Scan(
                     document, marks, reason => builder.ChannelSkipped(Channels.Spacing + " (partial)", reason), beforePage))
        {
            cancellationToken.ThrowIfCancellationRequested();
            builder.AddFinding(RecoveredFinding.PresentOnly(
                Channels.Spacing, finding.Description,
                finding.Rect is { } rect ? new RecoveryLocation(finding.PageNumber, rect, "the line's text") : null));
        }
    }

    /// <summary>
    /// Links, scripts, names and attached data that a word was cut out of, and what the word may be. A word that also
    /// fits a mark is linked to that mark; without one the break is only listed, because ordinary files have them too.
    /// </summary>
    private static void AddBrokenText(
        PdfDocument document, IReadOnlyList<RedactionMark> marks, RecoveryReportBuilder builder, CancellationToken cancellationToken)
    {
        builder.ChannelRan(Channels.BrokenText);
        var broken = BrokenTextRecovery.Scan(
            document, CarrierTextRecovery.ScanForBrokenText(document, cancellationToken),
            reason => builder.ChannelSkipped(Channels.BrokenText + " (partial)", reason), cancellationToken);
        var fits = broken.Any(b => b.Words.Count > 0)
            ? WordsThatFit(document, marks, broken.SelectMany(b => b.Words).Distinct(StringComparer.Ordinal).ToList(), cancellationToken)
            : [];

        foreach (var text in broken)
        {
            // The mark that the fewest of these words fit says the most.
            var best = fits
                .Select(fit => (fit.Mark, Words: text.Words.Where(fit.Words.Contains).ToList()))
                .Where(fit => fit.Words.Count > 0)
                .OrderByDescending(fit => fit.Mark.PageNumber == text.PageNumber).ThenBy(fit => fit.Words.Count)
                .FirstOrDefault();
            if (best.Mark is { } mark)
                builder.AddFinding(RecoveredFinding.Candidate(Channels.BrokenText, text.Describe(), best.Words, Math.Log2(best.Words.Count),
                    new RecoveryLocation(mark.PageNumber, mark.Rect, "a mark the word fits")), mark.Rect);
            else
                builder.AddFinding(text.Words.Count > 0
                    ? RecoveredFinding.Candidate(Channels.BrokenText, text.Describe(), text.Words, Math.Log2(text.Words.Count), location: null)
                    : RecoveredFinding.PresentOnly(Channels.BrokenText, text.Describe(), location: null));
        }
    }

    /// <summary>#3009: words that a bookmark or the document's title has where the page has a box.</summary>
    private static void AddBookmarks(
        PdfDocument document, IReadOnlyList<RedactionMark> marks, RecoveryReportBuilder builder, CancellationToken cancellationToken)
    {
        builder.ChannelRan(Channels.Bookmark);
        foreach (var hit in BookmarkRecovery.Scan(
                     document, marks, reason => builder.ChannelSkipped(Channels.Bookmark + " (partial)", reason), cancellationToken))
            builder.AddFinding(RecoveredFinding.Certain(
                Channels.Bookmark, hit.Carrier, hit.Words,
                new RecoveryLocation(hit.PageNumber, hit.Parts[0].Rect, "beside the words that it shares with the page")) with
            { Parts = hit.Parts });
    }

    /// <summary>
    /// The marks that some of <paramref name="words"/> fit, as written, in small letters, in capitals or with a first
    /// capital: a script or an address often writes a word in another case than the page.
    /// </summary>
    private static List<(RedactionMark Mark, HashSet<string> Words)> WordsThatFit(
        PdfDocument document, IReadOnlyList<RedactionMark> marks, IReadOnlyList<string> words, CancellationToken cancellationToken)
    {
        var written = words.SelectMany(word => new[]
            {
                word, word.ToLowerInvariant(), word.ToUpperInvariant(), char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant(),
            }.Distinct(StringComparer.Ordinal).Select(form => (Form: form, Word: word)))
            .ToLookup(pair => pair.Form, pair => pair.Word, StringComparer.Ordinal);
        var fitting = marks.ToDictionary(mark => mark.Id, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);

        // A fit report names at most 50 words.
        foreach (var some in written.Select(form => new CandidateWord(form.Key, false, [], 0, 0)).Chunk(50))
        {
            var fitter = new MarkFitter(document, some);
            foreach (var mark in marks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var candidate in fitter.Analyse(mark)?.Candidates ?? [])
                    fitting[mark.Id].UnionWith(written[candidate.Text]);
            }
        }
        return marks.Where(mark => fitting[mark.Id].Count > 0).Select(mark => (mark, fitting[mark.Id])).ToList();
    }

    /// <summary>
    /// #1609 — XFA field values. The read mirror of XfaXmlCarrier's scrub:
    /// every carrier the scrub side knows about needs one, or the audit
    /// under-reports by construction.
    /// </summary>
    private static void AddXfaValues(
        PdfDocument document, RecoveryReportBuilder builder, CancellationToken cancellationToken)
    {
        var (values, summary) = XfaValueRecovery.Scan(document);
        if (!summary.HasXfa)
        {
            builder.ChannelSkipped(Channels.Xfa, "document has no /AcroForm /XFA");
            return;
        }

        builder.ChannelRan(Channels.Xfa);
        // A packet excise cannot parse may still be readable by another tool,
        // so the shortfall is reported rather than treated as clean.
        if (summary.PacketsUnexamined > 0)
        {
            builder.ChannelSkipped(
                Channels.Xfa + " (partial)",
                $"{summary.PacketsUnexamined} of {summary.PacketsExamined + summary.PacketsUnexamined} " +
                "XFA packet(s) would not parse as XML");
        }

        foreach (var value in values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Document-level: an XFA value has no laid-out box until #1547's
            // layout can supply one, and inventing a position would be worse
            // than admitting there is none.
            builder.AddFinding(RecoveredFinding.Certain(
                Channels.Xfa, $"XFA {(value.IsMetadata ? "metadata" : "field")} {value.FieldPath}", value.Value, location: null));
        }
    }

    /// <summary>
    /// #1608 — image data still in the file but not shown: an orphaned
    /// original left by a replace-rather-than-remove edit, or one hidden behind
    /// a fully transparent soft mask. Neither is drawn, so the covered-image
    /// channel cannot see them.
    /// </summary>
    /// <summary>
    /// #1589 — for each mark, what could fit it. The font and size come from
    /// the surviving glyphs nearest the mark on the same line, because a mark
    /// carries no font of its own and the removed run almost certainly used its
    /// neighbours'. <see cref="MarkFitter"/> does the measuring.
    /// </summary>
    private static void AddMarkFits(
        PdfDocument document,
        IReadOnlyList<RedactionMark> marks,
        RecoveryReportBuilder builder,
        IReadOnlyList<string>? dictionary,
        RecoveryScanOptions options,
        CancellationToken cancellationToken)
    {
        if (marks.Count == 0) return;

        var words = Words(document, builder, dictionary, options);
        var fitter = new MarkFitter(document, words);
        foreach (var mark in marks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (fitter.Analyse(mark) is { } fit) builder.AddFit(mark.Id, fit);
        }
    }

    /// <summary>
    /// The words to test: the caller's list alone, or with it those the caller collected and, when asked, the file's
    /// own.
    /// </summary>
    private static IReadOnlyList<CandidateWord> Words(
        PdfDocument document, RecoveryReportBuilder builder, IReadOnlyList<string>? dictionary, RecoveryScanOptions options)
    {
        var words = options.Words?.Copy() ?? new CandidateWords();
        if (options.UseOwnWords)
        {
            var unread = words.AddPdf(document, CandidateWords.ThisFile);
            if (unread > 0) builder.ChannelSkipped("own words (partial)", $"{unread} page(s) could not be read for words to test");
        }
        if (dictionary != null) words.AddList(dictionary, CandidateWords.CallersList);
        return words.Words;
    }

    private static void AddImageLayerLeaks(
        PdfDocument document, RecoveryReportBuilder builder, CancellationToken cancellationToken,
        RecoveryScanOptions options)
    {
        // #1690: deferred. Declared skipped with its reason, never silently
        // absent -- ChannelWiringGateTests holds the whole file to that.
        if (!options.IncludeDeferredChannels)
        {
            builder.ChannelSkipped(Channels.ImageLayer,
                RecoveryChannelTiers.DeferralReason(Channels.ImageLayer));
            return;
        }

        builder.ChannelRan(Channels.ImageLayer);
        var incomplete = new List<string>();
        var leaks = ImageLayerRecovery.Scan(document, incomplete.Add);
        AddIncomplete(builder, Channels.ImageLayer + " (partial)", incomplete);
        foreach (var leak in leaks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // No page location: an orphan is referenced by no page, and a
            // masked original's position tells you nothing useful about a leak
            // whose subject is the object itself.
            builder.AddFinding(RecoveredFinding.PresentOnly(
                Channels.ImageLayer, leak.Description, location: null));
        }
    }

    /// <summary>All <paramref name="reasons"/> as one: the builder keeps only the last reason of a channel.</summary>
    private static void AddIncomplete(RecoveryReportBuilder builder, string channel, List<string> reasons)
    {
        const int most = 8;
        var all = reasons.Distinct().ToList();
        if (all.Count == 0) return;
        builder.ChannelSkipped(channel, string.Join("; ", all.Take(most)) + (all.Count > most ? $"; and {all.Count - most} more" : ""));
    }

    private static void AddFormFields(
        PdfDocument document, RecoveryReportBuilder builder,
        IReadOnlySet<string> visibleCarrierText, CancellationToken cancellationToken)
    {
        builder.ChannelRan(Channels.FormField);
        foreach (var field in FormFieldValueRecovery.Scan(
                     document, reason => builder.ChannelSkipped(Channels.FormField + " (partial)", reason)))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // A field whose value its own widget paints is not hidden — it is a
            // filled form. The carrier scan already decided that (it compares the
            // value against what the widget draws); this channel reads /V
            // directly and would otherwise call every filled field a leak.
            if (visibleCarrierText.Contains(field.Value)) continue;

            var location = field.PageNumber > 0 && field.Rect is { } rect
                ? new RecoveryLocation(field.PageNumber, rect, "widget /Rect")
                : null;
            builder.AddFinding(RecoveredFinding.Certain(
                Channels.FormField, $"form field /V ({field.FieldName})", field.Value, location));
        }
    }
}
