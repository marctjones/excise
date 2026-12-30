using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>
/// Document-level redaction helpers built on top of the per-page
/// <see cref="PdfPageRedactionExtensions.RedactArea"/> primitive. Locates
/// text by searching the extracted letter sequence of each page and
/// removes every occurrence from the content stream.
/// </summary>
/// <remarks>
/// <para>
/// This is the single source of truth for text-search-based redaction:
/// both the GUI (<c>Excise.App.Services.RedactionService.RedactText</c>)
/// and the <c>excise</c> CLI <c>redact</c> command go through
/// <see cref="RedactText(PdfDocument, string, RedactionOptions, Action{int, int})"/>.
/// </para>
/// <para>
/// A black rectangle overlay is appended by <see cref="RedactionMarkOverlay"/>
/// for visual confirmation. The overlay is purely cosmetic — the
/// <em>security</em> guarantee comes from the content-stream rewrite in
/// <see cref="PdfPageRedactionExtensions.RedactArea"/>, which deletes
/// the glyphs themselves. Callers that want pure structural removal with
/// no visual marker can set <see cref="RedactionOptions.DrawBox"/> to false.
/// <see cref="PageTermSearch"/> finds the term and <see cref="RedactionBoxes"/> works out
/// the areas that remove it and the boxes drawn over it.
/// </para>
/// </remarks>
public static partial class PdfDocumentRedactionExtensions
{
    /// <summary>
    /// Redact every occurrence of <paramref name="text"/> in
    /// <paramref name="document"/> — from page content AND from the
    /// document-level text carriers that restate it (<c>/Info</c>, the XMP
    /// <c>/Metadata</c> packet, outline titles, annotation <c>/Contents</c>).
    /// The document is mutated in place; call
    /// <see cref="PdfDocument.Save(string)"/> to persist.
    /// </summary>
    /// <remarks>
    /// The carrier scrub is ON by default and that is deliberate (#896). It used
    /// to live in the GUI's save workflow, which meant the GUI was complete and
    /// every other consumer silently was not: <c>excise redact</c> and batch
    /// <c>redaction.apply</c> left the term in seven of eight carriers while
    /// reporting success. A redaction API whose safe form is opt-in produces
    /// exactly that outcome the first time someone writes a new front end.
    /// <para>
    /// Two limits worth knowing rather than discovering:
    /// <list type="bullet">
    ///   <item>Terms shorter than 3 characters are redacted from page content
    ///     but NOT from document-level carriers — excising 1-2 character
    ///     fragments from every metadata string corrupts unrelated values for
    ///     no security benefit.</item>
    ///   <item><see cref="PdfPageRedactionExtensions.RedactArea(PdfPage, PdfRectangle, RedactionOptions)"/>
    ///     has no term to scrub and therefore does none of this. An area
    ///     redaction still needs its removed text collected and scrubbed
    ///     separately.</item>
    /// </list>
    /// </para>
    /// </remarks>
    /// <param name="document">The PDF document to redact.</param>
    /// <param name="text">The text to redact.</param>
    /// <param name="options">What to match and what to remove (#1187). Attachments are
    /// removed unless <see cref="RedactionOptions.KeepAttachments"/> is set (#1572).</param>
    /// <param name="progress">Called with (pages done, page count) as the pages are visited.</param>
    /// <returns>What was located, removed and verified, per page and per carrier.</returns>
    public static RedactionReport RedactText(
        this PdfDocument document,
        string text,
        RedactionOptions options,
        Action<int, int>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        return RedactTextCore(document, text, options, progress, depth: 0);
    }

    /// <summary>#2567: <c>RedactText</c> for one reviewed term, leaving the matches <paramref name="kept"/> follows.</summary>
    internal static RedactionReport RedactReviewedTerm(
        PdfDocument document, string text, RedactionOptions options, Action<int, int>? progress,
        ReviewedRedaction.Tracker kept) =>
        RedactTextCore(document, text, options, progress, depth: 0, kept);

    private static RedactionReport RedactTextCore(
        PdfDocument document,
        string text,
        RedactionOptions options,
        Action<int, int>? progress,
        int depth,
        ReviewedRedaction.Tracker? kept = null)
    {
        ArgumentNullException.ThrowIfNull(document);

        return string.IsNullOrEmpty(text)
            ? EmptyTermReport(document, text, options)
            : new TermRedaction(document, text, options, progress, depth, kept).Run();
    }

    /// <summary>The report for no term at all: nothing was searched for or changed.</summary>
    private static RedactionReport EmptyTermReport(PdfDocument document, string? text, RedactionOptions options) => new()
    {
        Term = text ?? "",
        SourceLoadWarnings = document.LoadWarnings,
        Pages = new List<PageRedactionResult>(),
        Carriers = new List<CarrierResult>(),
        WholeWord = options.WholeWord,
        MatchHyphenAsSpace = options.MatchHyphenAsSpace,
        MatchClosedCompounds = options.MatchClosedCompounds,
        IgnoreAccents = options.IgnoreAccents,
        MatchWordForms = options.MatchWordForms,
        Profile = options.Profile,
    };

    /// <summary>
    /// One run of <see cref="RedactTextCore"/>: the steps of a term redaction, and what they
    /// hand on to each other and to the report. Used once.
    /// </summary>
    private sealed class TermRedaction(
        PdfDocument document,
        string text,
        RedactionOptions options,
        Action<int, int>? progress,
        int depth,
        ReviewedRedaction.Tracker? kept)
    {
        private readonly TermQuery _query = TermQuery.From(text, options);

        // What the report is made of.
        private readonly List<PageRedactionResult> _pageResults = new();
        private readonly List<HyphenatedTermCandidate> _hyphenCandidates = new();
        private readonly List<WordWrapTermCandidate> _wordWrapCandidates = new();
        private readonly List<CarrierResult> _carrierResults = new();
        private readonly List<RedactedFeatureRemoval> _profileRemovals = new();
        private ImageRedactionCounts _imageCounts;   // #1187/#1195 surfacing

        // What the page loop finds for the steps after it.
        private readonly List<(Excise.Core.Primitives.PdfStream Form, int Page)> _undecodableForms = new();   // #1863
        private readonly List<(Excise.Core.Text.NestedTextCarrier Carrier, int Page)> _nestedTextCarriers = new();
        // #2041: which appearance streams this redaction has rewritten, across pages and passes.
        private readonly TermScrubState _termScrubState = new();

        private readonly UnreadTextAudit.Search _unreadText = new([text], options.Rules);

        // The document as it was before a step changed it.
        private FontGlyphUsage? _fontUsageBefore;
        private List<PdfStream> _xfaPackets = [];
        private int _annotationCutBefore;
        private int _annotationRefusalsBefore;
        private int _uncertainScansBefore;

        private List<(Excise.Core.Document.PdfAttachmentGraph.Found File, Excise.Core.Document.AttachmentRedactionResult Result)>? _keptAttachments;
        private IReadOnlyList<Excise.Core.Document.AttachmentRedactionResult> _removedAttachments =
            Array.Empty<Excise.Core.Document.AttachmentRedactionResult>();

        /// <summary>
        /// What a redaction does, in order. The order matters: a step moved past another can
        /// leave text in the saved file or make the report wrong. The comments in the steps say why.
        /// </summary>
        public RedactionReport Run()
        {
            RecordFontUsage();
            RedactKeptAttachmentsOrRefuse();
            RemoveXfaForm();
            RemoveAttachments();
            RemoveProfileFeatures();
            RedactPages();
            RedactNestedTextCarriers();
            RemoveSignatures();
            RedactDocumentCarriers();
            ReportTextLeftInPlace();
            ReportFurtherRemovals();
            ScrubFonts();
            var attachments = AttachmentResults();
            document.ReplaceFileId();   // #2662
            return Report(attachments);
        }

        private void RecordFontUsage()
        {
            // #1920: what every font draws before anything is removed; compared with
            // what it draws at the end, so only characters this redaction stopped
            // drawing everywhere leave the fonts.
            _fontUsageBefore = options.ScrubFontGlyphs ? FontGlyphUsage.Collect(document) : null;
        }

        private void RedactKeptAttachmentsOrRefuse()
        {
            // #1572: attachments. Everything that can refuse runs first, so a
            // refused redaction leaves the document exactly as it was: a portfolio
            // (whose attachments ARE the documents) when they would be removed,
            // and a nested PDF that cannot be redacted when they are kept.
            if (options.KeepAttachments)
            {
                // A nested PDF is redacted with exactly these options, its own
                // attachments included.
                _keptAttachments = AttachmentCarrierScrubber.RedactKept(
                    document, new[] { text }, options.Rules, depth,
                    (nested, term) => RedactTextCore(nested, term, options, null, depth + 1));
            }
            else
            {
                Excise.Core.Document.PdfAttachmentGraph.ThrowIfPortfolio(document);
            }
        }

        private void RemoveXfaForm()
        {
            // #1547/#1574: an XFA packet restates the form — every page of a form
            // excise laid out, every field value of a static form — and XFA viewers
            // put it back on the page. It goes before anything else, whatever the
            // carrier scope: a surviving packet would undo this redaction in the
            // next viewer. #2037 (decision 17): first, the AcroForm widgets excise
            // generated for the form are stamped into their pages and removed, so a
            // hidden or duplicate widget keeps no copy of a value, and the stamped
            // glyphs are page content the page loop locates and removes.
            _xfaPackets = RetainedOriginals.XfaPackets(document);
            foreach (var xfaRow in Excise.Core.Xfa.PdfXfaLayout.RemoveXfaFormForRedaction(document))
                _carrierResults.Add(new CarrierResult(xfaRow, true, null));
        }

        private void RemoveAttachments()
        {
            if (!options.KeepAttachments)
            {
                // #1572, decided 2026-09-17: redacted output carries no attachments.
                _removedAttachments = Excise.Core.Document.PdfAttachmentGraph.RemoveAll(document);
                if (_removedAttachments.Count > 0)
                    document.RedactionLedger.RecordRemovedAttachments(_removedAttachments);
            }
        }

        private void RemoveProfileFeatures()
        {
            // #1586: the output-profile removals. Before the page loop, so hidden
            // optional-content the profile deletes is not also walked for glyph
            // removal, and before the carrier term-scrub, so a carrier this
            // deletes outright is not reported as having been scrubbed by term.
            if (RedactionFeatureStripper.ApplyMetadataStrip(document, options) is { } metadataRow)
                _profileRemovals.Add(metadataRow);
            _profileRemovals.AddRange(RedactionFeatureStripper.Apply(document, options, _carrierResults));
            // #2045/#1753: what the page loop's annotation removal cut from the structure tree.
            _annotationCutBefore = document.RedactionLedger.AnnotationStructureItemsCut;
            _annotationRefusalsBefore = document.RedactionLedger.AnnotationCutRefusals.Count;
            _uncertainScansBefore = document.RedactionLedger.UncertainScanPages.Count;
        }

        private void RemoveSignatures()
        {
            if (RedactionFeatureStripper.RemoveVoidedSignatures(document, options, _carrierResults) is { } row)
                _profileRemovals.Add(row);
        }

        private void RedactPages()
        {
            var pageCount = document.PageCount;
            progress?.Invoke(0, pageCount);
            for (int pageNum = 1; pageNum <= pageCount; pageNum++)
            {
                RedactPage(pageNum);
                progress?.Invoke(pageNum, pageCount);
            }
        }

        private void RedactPage(int pageNum)
        {
            var page = document.GetPage(pageNum);
            var pageLocated = 0;
            // Pattern cells, soft-mask groups and Type3 glyph procedures this
            // page draws BEFORE anything is removed: a removal can stop the
            // page drawing one while the saved file still holds it.
            _ = page.Letters;
            _nestedTextCarriers.AddRange(page.NestedTextCarriers.Select(c => (c, pageNum)));
            // #1101: the window this page actually shows. Letters stays
            // unclipped so REMOVAL keeps full reach into off-page content (a
            // string in the content stream is extractable and therefore a leak,
            // even where this page's window does not show it) — but the COUNT a
            // user acts on must be what a reader sees, not the full shared
            // canvas. On a tiled document (issue1350.pdf: three pages are
            // byte-identical copies of one canvas cropped to three different
            // MediaBox windows) the unclipped tally counted the same canvas once
            // per page and reported 36 for a term mutool — and a human paging
            // through — sees 9 times.
            var cropWindow = page.CropBox.Normalize();
            string? previousSearchText = null;
            // The steps before the page loop, or another term's, may have changed the page.
            kept?.Follow(page, []);

            for (var pass = 0; pass < 10; pass++)
            {
                if (!RedactPass(page, pageNum, cropWindow, ref previousSearchText, ref pageLocated))
                    break;
            }

            VerifyPage(page, pageNum, pageLocated);
        }

        /// <summary>
        /// Finds the term on the page and removes what it finds. Returns false when there is
        /// nothing left to do on this page, or the last pass changed nothing.
        /// </summary>
        private bool RedactPass(
            PdfPage page, int pageNum, PdfRectangle cropWindow, ref string? previousSearchText, ref int pageLocated)
        {
            var letters = page.Letters;
            if (letters.Count == 0) return false;

            var searchLetters = SearchedLetters(letters, options);

            if (searchLetters.Count == 0) return false;

            var searchTextSnapshot = string.Concat(searchLetters.Select(l => l.Value));
            var matches = SearchOf(searchLetters).FindMatches(_query);
            if (kept != null)
            {
                var owners = new InteractiveOwners(page, text, options);
                matches.RemoveAll(m => kept.Keeps(pageNum, m.Letters, owners));
            }
            if (matches.Count == 0) return false;

            // #1090: a stalled page STOPS. It used to fall back to
            // deleting every operator overlapping the match box, which
            // removed the term and an unbounded amount of its neighbours.
            // Stopping leaves the match in place and #1089's verification
            // reports it as RemovalUnverified — the caller is told the
            // truth instead of handed a quietly mutilated document.
            var stalled = searchTextSnapshot == previousSearchText;
            previousSearchText = searchTextSnapshot;
            if (stalled)
                return false;

            var areas = new PassAreas();
            foreach (var (matchLetters, matchLines) in matches)
            {
                var bbox = RedactionBoxes.BoundingBoxOf(matchLetters);
                CountIfVisible(bbox, cropWindow, areas);
                var interactiveOnly = IsInteractiveOnlyMatch(matchLetters);
                if (interactiveOnly)
                    AddInteractiveMatch(matchLetters, bbox, pageNum, areas);
                AddLineAreas(matchLines, interactiveOnly, searchLetters, cropWindow, areas);
            }

            if (areas.Interactive.Count > 0)
                InteractiveRedactionScrubber.ScrubTerm(
                    page, areas.Interactive, areas.DrawingWidgets, areas.Unattributed,
                    _query, _termScrubState);

            if (areas.Content.Count > 0)
                RemovePageContent(page, areas);

            // A box whose width equals the removed run is itself a
            // width-residue oracle (#1140). Plain width-closing
            // (CloseGap) therefore draws none at all (#1725: the
            // resulting redaction has no visible mark). FixedMarker is
            // the exception: its box is ALREADY content-independent —
            // exactly the property this guard exists to protect — so it
            // draws unconditionally, answering both #1715 and #1725
            // instead of trading one for the other (#1755).
            if (options.DrawBox && (options.FixedMarker || !options.CloseWidth))
                RedactionMarkOverlay.AppendBlackRectangles(page, areas.Markers, options.BoxColor);

            // #1101: count what this page's window shows, not the full
            // shared canvas. Removal above already took every match.
            // #2166: a later pass re-locates what an earlier pass failed
            // to remove, never a new occurrence, so summing the passes
            // counted each survivor once per pass and the headline
            // claimed removals that never landed. Pass 0 sees them all.
            pageLocated = Math.Max(pageLocated, areas.VisibleMatches);
            kept?.Follow(page, matches.SelectMany(m => m.Letters).ToList());
            return true;
        }

        /// <summary>Where one pass over a page found the term, and what each step of the pass needs of it.</summary>
        private sealed class PassAreas
        {
            public List<GlyphArea> Content { get; } = new();
            // #1195: the image pass needs the full glyph bbox (real
            // height), not the thin glyph-match centreline in
            // Content — else region blackout zeroes a 1-sample strip
            // and the term stays readable in a scanned image.
            public List<PdfRectangle> Images { get; } = new();
            /// <summary>The letters of each of <see cref="Images"/>.</summary>
            public List<IReadOnlyList<Letter>> Lines { get; } = new();
            public List<PdfRectangle> Markers { get; } = new();
            // #1904: which content area each marker belongs to, so it
            // can follow its line when the glyph pass re-anchors it.
            public List<int> MarkerContent { get; } = new();

            public int VisibleMatches { get; set; }

            // #1101: centers of matches already tallied on this pass, so
            // an OVERPRINT — the identical run drawn twice at the same
            // position (issue1350.pdf draws "…your ID" at 252.0 76.976 Td
            // twice, faux-bold) — is counted once. This is distinct from
            // the cross-page tiling the crop window handles, and from
            // issue14297's genuine tiled copies, which sit at DIFFERENT
            // positions and stay separate. Two different visible words
            // can never share a position, so coincidence ⟺ overprint.
            public List<(double X, double Y)> CountedCenters { get; } = new();

            // #2041: the interactive matches of this pass, scrubbed
            // together after all are found (one scrub per pass, so a field
            // holding the term several times is rewritten once).
            public List<PdfRectangle> Interactive { get; } = new();
            public HashSet<PdfDictionary> DrawingWidgets { get; } = new(ReferenceEqualityComparer.Instance);
            public List<PdfRectangle> Unattributed { get; } = new();
        }

        private static void CountIfVisible(PdfRectangle bbox, PdfRectangle cropWindow, PassAreas areas)
        {
            // #1101: tally only matches VISIBLE in this page's
            // window; the removal is unconditional. Center-in-box,
            // not full containment — robust to the horizontal
            // advance-width drift (#90) that an edge test would trip
            // on, and enough to separate the well-gapped tiled
            // windows here. A match off this window is still shown
            // (and counted) on whichever page's window does show it.
            var cx = (bbox.Left + bbox.Right) / 2.0;
            var cy = (bbox.Bottom + bbox.Top) / 2.0;
            if (cx >= cropWindow.Left && cx <= cropWindow.Right &&
                cy >= cropWindow.Bottom && cy <= cropWindow.Top)
            {
                // #1101: count coincident boxes once (overprint).
                // Tolerance is 2 pt — overprints are pixel-exact
                // (same Td), while distinct occurrences of one term
                // are line-height or word-width apart. The removal
                // is unconditional regardless of this tally.
                const double overprintTol = 2.0;
                var overprint = areas.CountedCenters.Any(c =>
                    Math.Abs(c.X - cx) <= overprintTol &&
                    Math.Abs(c.Y - cy) <= overprintTol);
                if (!overprint)
                {
                    areas.CountedCenters.Add((cx, cy));
                    areas.VisibleMatches++;
                }
            }
        }

        private void AddInteractiveMatch(List<Letter> matchLetters, PdfRectangle bbox, int pageNum, PassAreas areas)
        {
            // TERM-aware (#1038). The area-only form deletes the
            // whole field value; on issue18036.pdf that was 545
            // of 568 characters to remove one word. #2041: a
            // glyph a widget's appearance drew selects that
            // widget's field by identity, wherever it landed;
            // only letters no widget drew select by rectangle.
            areas.Interactive.Add(bbox);
            var unattributed = new List<Letter>();
            foreach (var letter in matchLetters)
            {
                if (letter.SourceWidget is { } widget)
                    areas.DrawingWidgets.Add(widget);
                else
                    unattributed.Add(letter);
            }
            if (unattributed.Count > 0)
                areas.Unattributed.Add(RedactionBoxes.BoundingBoxOf(unattributed));
            // #1751: width closing works on page content. A field's
            // value is rewritten without the term and its appearance
            // drawn again where its text was, so the gap stays.
            // Report it, never hand back a gap that looks closed.
            if (options.Width is WidthPolicy.CloseGap or WidthPolicy.FixedMarker or WidthPolicy.QuantizeGap)
                document.RedactionLedger.RecordWidthNote(
                    $"page {pageNum}, line at y={bbox.Bottom:F1}: form-field text; the term was " +
                    "removed from the field, but the gap it left was not closed");
        }

        private void AddLineAreas(
            List<List<Letter>> matchLines, bool interactiveOnly, IReadOnlyList<Letter> searchLetters, PdfRectangle cropWindow, PassAreas areas)
        {
            // #1791: one set of boxes per LINE of the match. A match
            // that wraps spans two lines, and one box around it covers
            // everything between them (#942).
            foreach (var line in matchLines)
            {
                var lineBox = RedactionBoxes.BoundingBoxOf(line);
                areas.MarkerContent.Add(interactiveOnly ? -1 : areas.Content.Count);
                if (!interactiveOnly)
                {
                    areas.Content.Add(RedactionBoxes.GlyphAreaOf(line, lineBox, options.Strategy));
                    areas.Images.Add(lineBox); // full height for the image pass (#1195)
                    areas.Lines.Add(line);
                }
                // #1189: under the overshoot policy the covering box is
                // widened out toward the surviving neighbours, so its
                // width stops being a ruler for the removed string.
                // #1755: under FixedMarker the box is a FIXED size —
                // never derived from bbox's own width at all, unlike
                // overshoot which still rounds UP from it.
                areas.Markers.Add(options.FixedMarker
                    ? RedactionBoxes.FixedMarkerBoxFor(lineBox, line)
                    : options.Width == WidthPolicy.OvershootPreserveLayout
                        ? RedactionBoxes.OvershootBoxFor(lineBox, line, searchLetters, cropWindow)
                        : lineBox);
            }
        }

        private void RemovePageContent(PdfPage page, PassAreas areas)
        {
            // ScrubDocumentCarriers stays off: RedactText owns its own
            // carrier policy and applies it once, at the end, BY TERM
            // (#896). RedactArea's default is the WHOLESALE strip,
            // which exists for callers who have only a rectangle
            // (#897); letting it fire here would silently override
            // RedactText's own opt-out and destroy /Info and XMP on
            // every RedactText call — including the documented case
            // where a term below the sanitizer's 3-character floor
            // deliberately leaves carriers alone.
            // #1753: word-sized decorations go under EVERY width policy.
            // Beside a closed gap one states the word's width; under a
            // keep-layout box an underline below it, or an annotation
            // drawn on top of it, states the width the box was widened
            // to blur. Matched against areas.Images (the word's own
            // extent), never the widened marker.
            var redaction = new PageAreaRedaction(page, areas.Content, areas.Images)
            {
                Strategy = options.Strategy,
                Width = options.Width,
                EvenOutLetterShifts = options.EvenOutLetterShifts,
                RemoveWordDecorations = true,
                AreaLetters = areas.Lines,
            };
            _imageCounts += redaction.Run();
            // #1904: a centred, right-aligned or justified line was
            // re-anchored around its kept gap; its marker moves with it.
            if (options.FixedMarker)
                for (var m = 0; m < areas.Markers.Count; m++)
                    if (areas.MarkerContent[m] >= 0 && redaction.MarkerShifts.TryGetValue(areas.MarkerContent[m], out var shift))
                        areas.Markers[m] = RedactionBoxes.Shifted(areas.Markers[m], shift.Dx, shift.Dy);
        }

        private void VerifyPage(PdfPage page, int pageNum, int pageLocated)
        {
            // #1089 VERIFICATION. Re-read the page and count what is STILL
            // findable. This is the difference between "excise tried" and
            // "excise checked", and the whole reason the old int return was a
            // lie: it reported attempts.
            // #1372/#1750/#1791: an occurrence split across a line break the
            // matcher does not join — a line-end hyphen, or a continuation that
            // is not the next line of the same block. Detected after removal so
            // it describes what is still in the output, and reported.
            SearchOf(page.Letters).FindWrapped(_query, pageNum, _hyphenCandidates, _wordWrapCandidates);
            if (UnreadTextAudit.SplitTerm(page.Letters, pageNum, _unreadText) is { } split)
                _carrierResults.Add(split);

            var remaining = CountOccurrences(page, pageNum);
            _undecodableForms.AddRange(page.UndecodableForms.Select(form => (form, pageNum)));
            _nestedTextCarriers.AddRange(page.NestedTextCarriers.Select(c => (c, pageNum)));
            _pageResults.Add(new PageRedactionResult(
                pageNum,
                pageLocated,
                remaining,
                remaining > 0 ? RedactionOutcome.RemovalUnverified
                : pageLocated > 0 ? RedactionOutcome.RemovedVerified
                : RedactionOutcome.NothingToRemove));
        }

        /// <summary>
        /// Occurrences of the term still findable on the page AFTER
        /// redaction -- the verification half of #1089.
        ///
        /// <para>⚠️ This is excise reading its own output, which the no-self-oracle
        /// rule says cannot PROVE removal. It does not claim to: it catches removal
        /// that DID NOT LAND, a different and very common failure. Text excise
        /// could never see is bounded by extraction coverage (Limitations #1) and
        /// needs an independent extractor -- #1094.</para>
        /// </summary>
        private int CountOccurrences(PdfPage page, int pageNum)
        {
            try
            {
                // #1052: the verification pass MUST use the same match rule as the
                // removal pass. A stricter re-read would report "gone" for a match
                // the removal never made.
                var matches = SearchOf(SearchedLetters(page.Letters, options)).FindMatches(_query);
                if (kept == null) return matches.Count;
                // #2567: a match the reviewer kept is not a failed removal.
                var owners = new InteractiveOwners(page, text, options);
                return matches.Count(m => !kept.Keeps(pageNum, m.Letters, owners));
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                // A page that will not re-extract cannot be verified. Report it as
                // survived rather than as success: assuming the term is still there
                // is the safe direction, and the row says that nobody looked.
                _carrierResults.Add(new CarrierResult($"page {pageNum}", false,
                    "its text could not be read again after the redaction, so excise couldn't check that the term is gone"));
                return 1;
            }
        }

        private (IReadOnlyList<Letter> Letters, PageTermSearch Search)? _search;

        /// <summary>
        /// The search over <paramref name="letters"/>, kept until other letters are searched: most pages do not hold
        /// the term, and are searched again only for the check. A page that changes gets new letters.
        /// </summary>
        private PageTermSearch SearchOf(IReadOnlyList<Letter> letters)
        {
            if (_search is not { } last || !ReferenceEquals(last.Letters, letters))
                _search = last = (letters, new PageTermSearch(letters));
            return last.Search;
        }

        private void RedactNestedTextCarriers()
        {
            // The term inside a tiling-pattern cell, soft-mask group or Type3
            // glyph procedure: cut out of that stream in its own space, exactly as
            // a widget appearance's is (#2041), or reported when it cannot be.
            // Before the document-carrier scrub: its #2257 backstop counts every
            // content stream that still spells the term, so a carrier rewritten
            // after it was reported as an unscrubbed residual.
            var rewroteNested = false;
            if (_nestedTextCarriers.Count > 0)
                _carrierResults.AddRange(NestedTextCarrierResults(_nestedTextCarriers, _query,
                    document.ComputeReachableObjects(),
                    rewrite: (carrier, pageNum) =>
                    {
                        if (AppearanceStreamRedactor.RewrittenContent(document.GetPage(pageNum), carrier.Stream,
                                carrier.Resources, _query) is not { } content)
                            return false;
                        carrier.Stream.DecodedData = content;
                        rewroteNested = true;
                        return true;
                    }));
            // A page's letters do not hold the carrier's text, but its record of
            // what each carrier draws does: the next walk must read the rewrite.
            if (rewroteNested)
                foreach (var pageNum in _nestedTextCarriers.Select(d => d.Page).Distinct())
                    document.GetPage(pageNum).InvalidateTextExtractionCache();
        }

        private void RedactDocumentCarriers()
        {
            // #896: document-level carriers are part of redaction, not part of a
            // caller's save workflow.
            //
            // Every step before this one rewrites PAGE CONTENT. A PDF restates the
            // same string in /Info, the XMP packet, outline titles and annotation
            // /Contents — the four carriers #608 was filed for after they shipped a
            // leak past a fully green suite. Scrubbing them lived in Excise.App, so
            // the GUI was complete and every other consumer was not: `excise redact`
            // and batch `redaction.apply` left the term in SEVEN of eight carriers
            // while reporting success.
            //
            // Doing it here rather than in each caller is the actual fix. A
            // guarantee re-established by every front end is a guarantee that holds
            // until someone writes a new front end.
            //
            // Runs even when no page matched: "redact this term" means remove it
            // from the document, and a term present only in the title is exactly
            // the case a page-content match count cannot see.
            //
            // NOTE: ScrubTerms ignores terms shorter than 3 characters — excising
            // 1-2 character fragments from every metadata string would corrupt
            // unrelated values for no security benefit. Page content is still
            // redacted for such terms; their document-level carriers are not.
            if (options.ScrubDocumentCarriers)
            {
                // #999: the scrubber ignores terms shorter than 3 characters. That
                // is deliberate -- excising 1-2 character fragments from every
                // metadata string would corrupt unrelated values -- but the old int
                // return could not SAY it, so a caller redacting "Ro" got a success
                // count while /Info, XMP, outlines and annotation /Contents kept the
                // term. Reported now, per the decided policy: surface, don't guess.
                const int minTermLength = 3;
                // #1586: a sub-floor term is no longer a blanket skip. The floor is
                // a STRIP rule — excising "of" from every /Alt corrupts unrelated
                // values — and it does not apply to a carrier the caller set to
                // RemoveWhole, which drops the value instead of cutting a fragment
                // out of it. Skipping the whole pass meant Maximum, whose promise is
                // that no carrier keeps the term, silently kept a 2-character one.
                // ScrubTerms itself reports the floor per carrier now.
                var actsOnShortTerms = PdfDocumentSanitizer.AnyCarrierActsOnShortTerms(options.Carriers, options.CarrierPolicy);
                if (text.Length < minTermLength && !actsOnShortTerms)
                {
                    foreach (var (carrier, _) in DocumentCarriers)
                        _carrierResults.Add(new CarrierResult(carrier, false,
                            $"term is {text.Length} characters; the carrier scrub floor is {minTermLength}"));
                }
                else
                {
                    ScrubCarriersByPolicy();
                }
            }
            else
            {
                foreach (var (carrier, _) in DocumentCarriers)
                    _carrierResults.Add(new CarrierResult(carrier, false,
                        "scrubDocumentCarriers: false was requested by the caller"));
            }
        }

        private void ScrubCarriersByPolicy()
        {
            var policy = options.CarrierPolicy;
            var outcome = Excise.Core.Redaction.PdfDocumentSanitizer.ScrubTerms(
                document, new[] { text }, options.Rules, options.Carriers, policy);
            _profileRemovals.AddRange(WholeValueRows.Of([outcome]));

            // #1188/#1169: the report says WHICH POLICY RAN on each carrier,
            // not just "scrubbed". A ReportOnly carrier still holds the term
            // — reporting it as scrubbed would be the "reported success
            // anyway" failure this report type exists to end.
            foreach (var (carrier, flag) in DocumentCarriers)
            {
                if ((options.Carriers & flag) == 0)
                {
                    _carrierResults.Add(new CarrierResult(carrier, false,
                        "carrier disabled via RedactionOptions.Carriers (#1188)"));
                    continue;
                }

                var row = outcome.For(flag);
                if (row?.RefusedReason != null)
                {
                    _carrierResults.Add(new CarrierResult(carrier, false, row.RefusedReason));
                    continue;
                }

                var mode = row?.Mode ?? Excise.Core.Redaction.CarrierScrubMode.Strip;
                if (mode == Excise.Core.Redaction.CarrierScrubMode.ReportOnly)
                {
                    // A ReportOnly carrier that does NOT hold the term is a
                    // clean outcome and must carry no RefusedReason:
                    // IsCleanSuccess keys off that field, so flagging it
                    // would report a leak-free run as unclean and train the
                    // user to ignore the one field that matters.
                    _carrierResults.Add(new CarrierResult(carrier, false,
                        row is { TermFound: true }
                            ? "ReportOnly (#1169): this carrier HOLDS THE TERM and was deliberately left unchanged"
                            : null));
                    continue;
                }

                _carrierResults.Add(new CarrierResult(carrier, true, null));
            }

            // #1188: a carrier this report does not name individually can
            // still REFUSE a requested mode, or hold the term under
            // ReportOnly. Dropping those rows because the carrier is absent
            // from the summary list is exactly the silent skip the carrier
            // policy exists to prevent — append whatever needs attention.
            var named = DocumentCarriers.Aggregate(
                Excise.Core.Redaction.RedactionCarriers.None,
                (acc, c) => acc | c.Flag);
            foreach (var extra in outcome.NeedingAttention)
            {
                if ((extra.Carrier & named) != 0) continue;
                _carrierResults.Add(new CarrierResult(
                    $"/{extra.Carrier}",
                    false,
                    extra.RefusedReason
                        ?? $"{extra.Mode} (#1169): this carrier HOLDS THE TERM and was deliberately left unchanged"));
            }
        }

        private void ReportTextLeftInPlace()
        {
            _carrierResults.AddRange(document.RedactionLedger.UncertainScanRows(_uncertainScansBefore));
            // #1493: an image region-redacted (or dropped) on one page is replaced on
            // THAT page only. Every page that still references the same image
            // object keeps the original pixels, including the redacted area's, and
            // the writer saves them. Reported per the carrier policy rather than
            // silently redacted on pages the caller did not ask about. Runs after
            // every page, so a page this call also redacted is not named.
            _carrierResults.AddRange(RetainedOriginals.Report(document, _xfaPackets.Concat(_imageCounts.TouchedOriginals ?? [])));
            _carrierResults.AddRange(UndecodableFormResults(_undecodableForms));
            _carrierResults.AddRange(UnreadTextAudit.Inspect(document, _unreadText));
            _carrierResults.AddRange(RedactedCopyWholeFileCheck.UnreadRows(document));
            _carrierResults.AddRange(RestatedFieldValues.StillShown(document, document.RedactionLedger.RestatedXfaValues, text, options));
            // #1599: a NAMED marked-content property list (/Span /P1 BDC) this
            // redaction could not scrub because a span that SURVIVES it still
            // references the same dictionary — scrubbing it would have corrupted
            // that surviving span's /ActualText, the over-removal #1182 deferred
            // this case over. Reported rather than silently left behind: the
            // report must not claim clean over a carrier the engine refused to
            // touch (rule 6).
            if (_imageCounts.UnscrubbedSharedMarkedContentCarriers is { Count: > 0 } sharedNames)
            {
                foreach (var name in sharedNames)
                {
                    _carrierResults.Add(new CarrierResult(
                        $"marked-content /Properties /{name}",
                        false,
                        "a shared named property list (#1599): another span not covered by this " +
                        "redaction still references it, so its /ActualText/Alt/E was left in place " +
                        "to avoid corrupting that span"));
                }
            }
        }

        private void ReportFurtherRemovals()
        {
            // #1753: an underline, box or highlight sized to a removed word went with it.
            if (_imageCounts.DecorationsRemoved > 0)
                _profileRemovals.Add(DecorationRemovalRow(_imageCounts.DecorationsRemoved));
            if (_imageCounts.DrawingsRemoved > 0)
                _profileRemovals.Add(PdfPageRedactionExtensions.DrawingRemovalRow(_imageCounts.DrawingsRemoved));
            _carrierResults.AddRange((_imageCounts.DrawingRefusals ?? []).Distinct());

            // #2045: an annotation the page loop removed is out of the file only once
            // the structure tree stops naming it; one the graph still reaches is refused.
            AddAnnotationCutRows(document, _annotationCutBefore, _annotationRefusalsBefore, _profileRemovals, _carrierResults);

            // #2043: a scrubbed field's pressed (/D) or hovered (/R) appearance that
            // could not be rewritten free of the term (its font reads as something
            // else, or it is not one stream) was dropped, not kept and counted clean.
            if (_termScrubState.DroppedStateAppearances > 0)
                _profileRemovals.Add(new RedactedFeatureRemoval(
                    "pressed or hovered appearance of a redacted form field", _termScrubState.DroppedStateAppearances,
                    "its text could not be rewritten free of the term; the field shows its normal appearance instead"));

            // #2059: a scrubbed field's widget whose normal appearance neither read
            // the term nor could be shown free of it was dropped, not kept.
            if (_termScrubState.DroppedUndecidedAppearances > 0)
                _profileRemovals.Add(new RedactedFeatureRemoval(
                    "appearance of a redacted form field's widget", _termScrubState.DroppedUndecidedAppearances,
                    "it could not be shown free of the term, or the field formats the value it shows"));

            // #2369: a value stored in another form than the page showed it in.
            if (_termScrubState.DroppedFormattedValues > 0)
                _profileRemovals.Add(new RedactedFeatureRemoval(
                    "stored value of a redacted form field", _termScrubState.DroppedFormattedValues,
                    "the field formats its value, so the stored text restates what the page showed"));
        }

        private void ScrubFonts()
        {
            // #1920: the removed characters' glyphs, widths and /ToUnicode entries,
            // from every font that no longer draws them anywhere in the document.
            if (_fontUsageBefore != null)
                _carrierResults.AddRange(FontGlyphScrubber.Scrub(document, _fontUsageBefore, FontGlyphUsage.Collect(document)));
        }

        private List<Excise.Core.Document.AttachmentRedactionResult> AttachmentResults()
        {
            // #1572: a kept attachment the term-based carrier scrub removed after
            // all (its name or description held the term) is reported as removed.
            return _keptAttachments != null
                ? AttachmentCarrierScrubber.Reconcile(document, _keptAttachments)
                : _removedAttachments.ToList();
        }

        private RedactionReport Report(IReadOnlyList<Excise.Core.Document.AttachmentRedactionResult> attachments)
        {
            return new RedactionReport
            {
                Attachments = attachments,
                SourceLoadWarnings = document.LoadWarnings,
                Term = text,
                Pages = _pageResults,
                Carriers = _carrierResults,
                WholeWord = options.WholeWord,
                MatchHyphenAsSpace = options.MatchHyphenAsSpace,
                MatchClosedCompounds = options.MatchClosedCompounds,
                IgnoreAccents = options.IgnoreAccents,
                MatchWordForms = options.MatchWordForms,
                ImageRegionsRedacted = _imageCounts.RegionEdited,
                ImagesDroppedWhole = _imageCounts.RemovedWhole,
                HyphenatedCandidates = _hyphenCandidates,
                WordWrapCandidates = _wordWrapCandidates,
                Profile = options.Profile,
                Removals = _profileRemovals,
                AccessibilityAndInteractivityRemoved =
                    RedactionFeatureStripper.DestroysAccessibility(options),
            };
        }
    }

    /// <summary>#1753/#1905: the report row for the decorations sized to a redacted word that went with it.</summary>
    internal static RedactedFeatureRemoval DecorationRemovalRow(int count) => new(
        "underline, box or highlight sized to a redacted word", count,
        "left in place it would state the removed word's width, beside a closed gap or around "
        + "or on top of the covering box");

    /// <summary>
    /// #2045/#1753: the structure-tree items the redaction's own annotation
    /// removal cut since the ledger read <paramref name="cutBefore"/> and
    /// <paramref name="refusalsBefore"/>, added to the profile's row of the same
    /// name (one row, whichever pass cut), and every annotation still reachable
    /// after the cut, as a refused carrier.
    /// </summary>
    internal static void AddAnnotationCutRows(
        PdfDocument document, int cutBefore, int refusalsBefore,
        List<RedactedFeatureRemoval> removals, ICollection<CarrierResult> carriers)
    {
        var ledger = document.RedactionLedger;
        foreach (var refusal in ledger.AnnotationCutRefusals.Skip(refusalsBefore))
            carriers.Add(refusal);
        var cut = ledger.AnnotationStructureItemsCut - cutBefore;
        if (cut <= 0) return;
        var index = removals.FindIndex(r => r.Feature == RedactionFeatureStripper.CutItemsRow);
        if (index >= 0)
            removals[index] = removals[index] with { Count = removals[index].Count + cut };
        else
            removals.Add(new RedactedFeatureRemoval(RedactionFeatureStripper.CutItemsRow, cut,
                "an /OBJR that named an annotation the redaction removed, and would have kept it and its text in the file"));
    }

    /// <summary>
    /// #1863: one "not scrubbed" row per form a page draws that excise could
    /// not decode, naming the pages. None of its text reached a letter, so
    /// nothing in it was matched or removed; the form is kept and reported,
    /// never skipped in silence (CLAUDE.md rules 5 and 6).
    /// </summary>
    internal static IEnumerable<CarrierResult> UndecodableFormResults(
        IEnumerable<(Excise.Core.Primitives.PdfStream Form, int Page)> drawn) =>
        drawn.GroupBy(d => d.Form, d => d.Page)
            .Select(g => new CarrierResult(
                $"form XObject {g.Key.ObjectNumber ?? 0} {g.Key.GenerationNumber ?? 0} R on page(s) " +
                string.Join(", ", g.Distinct()),
                false,
                !g.Key.IsFiltered || g.Key.TryEnsureDecoded()
                ? "the pages draw it too often to read every copy, so not all of the text it draws was examined"
                : $"its /Filter {string.Join(" ", g.Key.Filters.Select(f => "/" + f))} could not be decoded" +
                (g.Key.DecodeFailureReason is { } why ? $" ({why})" : "") +
                ", so the text it draws was not examined and was left in place"));

    /// <summary>
    /// One "not scrubbed" row per tiling-pattern cell, soft-mask group or
    /// Type3 glyph procedure a page draws that itself draws text. Extraction
    /// does not make that text page letters, so the glyph pass can neither
    /// match nor remove it, and the saved file keeps it. Reported, never left
    /// behind in silence (CLAUDE.md rules 5 and 6).
    /// </summary>
    /// <param name="drawn">The carriers and the pages that draw them.</param>
    /// <param name="query">A term redaction's term and rules: only carriers whose text contains it
    /// (or could not be read) are reported. Null for an area redaction, which
    /// has no term and does not map the carrier's text to page space, so every
    /// carrier with text on the page is reported.</param>
    /// <param name="reachable">Objects the saved file still holds; a carrier
    /// the redaction removed is not reported. Null keeps every row.</param>
    internal static IEnumerable<CarrierResult> NestedTextCarrierResults(
        IEnumerable<(Excise.Core.Text.NestedTextCarrier Carrier, int Page)> drawn,
        TermQuery? query, ISet<int>? reachable,
        Func<Excise.Core.Text.NestedTextCarrier, int, bool>? rewrite = null)
    {
        bool Holds(Excise.Core.Text.NestedTextCarrier c)
        {
            if (c.Text == null || query is not var (term, rules)) return true;
            var comparison = rules.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            // Over-report rather than miss: the carrier's spacing is not the page's.
            return c.Text.Contains(term, comparison) ||
                   RemoveWhitespace(c.Text).Contains(RemoveWhitespace(term), comparison) ||
                   TermMatch.Holds(c.Text, [term], rules.InsideWords());
        }

        return drawn
            .Where(d => Holds(d.Carrier))
            .Where(d => reachable == null || d.Carrier.Stream.ObjectNumber is not { } n || reachable.Contains(n))
            .GroupBy(d => d.Carrier.Stream, d => d)
            .Select(g =>
            {
                var c = g.First().Carrier;
                var label = $"text inside {c.Kind} {c.Stream.ObjectNumber ?? 0} {c.Stream.GenerationNumber ?? 0} R on page(s) " +
                    string.Join(", ", g.Select(d => d.Page).Distinct().OrderBy(p => p));
                if (c.Text != null && rewrite != null && rewrite(c, g.Min(d => d.Page)))
                    return new CarrierResult(label, true, null);
                var what = c.Text == null
                    ? $"{c.Unread ?? "it could not be read"}, so the text it may draw was not examined"
                    : query == null
                        ? "excise does not read or rewrite text drawn inside it, and the text it draws may lie in the redacted area"
                        : "it draws text containing the term, and excise could not rewrite its stream without it";
                return new CarrierResult(label, false, what + "; it was left in place and the saved file keeps it");
            })
            .ToList();

        static string RemoveWhitespace(string s) => new(s.Where(ch => !char.IsWhiteSpace(ch)).ToArray());
    }

    /// <summary>The document-level carriers the term is scrubbed from and
    /// reported on: #608's set (/Info, XMP, outline titles, annotation
    /// /Contents) plus link-action URIs (#1155).</summary>
    // The document-level carriers RedactText REPORTS on, each mapped to its
    // #1188 scope flag. (A representative subset — ScrubTerms scrubs more; this
    // is what the report names.)
    private static readonly (string Name, Excise.Core.Redaction.RedactionCarriers Flag)[] DocumentCarriers =
    {
        ("/Info", Excise.Core.Redaction.RedactionCarriers.Info),
        ("XMP /Metadata", Excise.Core.Redaction.RedactionCarriers.Xmp),
        ("/Outlines titles", Excise.Core.Redaction.RedactionCarriers.Outlines),
        ("annotation /Contents", Excise.Core.Redaction.RedactionCarriers.Annotations),
        ("link /A /URI", Excise.Core.Redaction.RedactionCarriers.ActionUris),
        ("marked-content /ActualText, /Alt, /E", Excise.Core.Redaction.RedactionCarriers.MarkedContent),
        ("/PageLabels /P", Excise.Core.Redaction.RedactionCarriers.PageLabels),
        ("/Names and /Dests keys", Excise.Core.Redaction.RedactionCarriers.NameTreeKeys),
        ("signature dictionaries and certificates", Excise.Core.Redaction.RedactionCarriers.Signatures),
        ("optional-content names and labels", Excise.Core.Redaction.RedactionCarriers.OptionalContent),
        ("content-stream strings no operator draws", Excise.Core.Redaction.RedactionCarriers.UnexecutedOperands),
    };

    /// <summary>The letters a term is looked for in: all of them, or those of the layers that are shown.</summary>
    private static IReadOnlyList<Letter> SearchedLetters(IReadOnlyList<Letter> letters, RedactionOptions options) =>
        options.IncludeHiddenLayers || !letters.Any(l => l.IsInHiddenOptionalContent)
            ? letters
            : letters.Where(l => !l.IsInHiddenOptionalContent).ToList();

    /// <summary>
    /// True when every letter in a match was synthesized from something OTHER
    /// than the content stream — an AcroForm widget value or FreeText
    /// annotation content (#660) — meaning there is no content-stream glyph
    /// for <see cref="PdfPage.RedactArea"/>'s glyph/image passes to find.
    /// These route to <see cref="InteractiveRedactionScrubber"/> directly
    /// instead, which removes the underlying field value/appearance or
    /// annotation object.
    /// </summary>
    private static bool IsInteractiveOnlyMatch(IReadOnlyList<Letter> letters) =>
        letters.Count > 0 &&
        letters.All(l => l.FontName.StartsWith("AcroForm:", StringComparison.Ordinal) ||
                          l.FontName.StartsWith("Annotation:", StringComparison.Ordinal));

    /// <summary>
    /// Append a filled black rectangle for each of <paramref name="rects"/> to the page's content stream: the standard
    /// <c>q 0 0 0 rg X Y W H re f Q</c> sequence (marked as an artifact), used as a cosmetic overlay on top of
    /// structural glyph removal. The area overloads of <see cref="PdfPageRedactionExtensions"/> draw with it too (#1834).
    /// One parse and one write of the page's content stream cover all of them, instead of one of each per rectangle
    /// (#2075); the operators appended are exactly the ones separate per-rectangle calls would append, in order. A page that
    /// leaves a scale, a clip or anything else on is closed off first (<see cref="PageContentIsolation"/>).
    /// </summary>
    internal static void AppendBlackRectangles(PdfPage page, IReadOnlyCollection<PdfRectangle> rects, (double R, double G, double B)? boxColor = null)
        => RedactionMarkOverlay.AppendBlackRectangles(page, rects, boxColor);
}
