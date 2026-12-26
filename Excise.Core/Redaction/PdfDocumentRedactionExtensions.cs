using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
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
/// A black rectangle overlay is appended to each page's content stream
/// for visual confirmation. The overlay is purely cosmetic — the
/// <em>security</em> guarantee comes from the content-stream rewrite in
/// <see cref="PdfPageRedactionExtensions.RedactArea"/>, which deletes
/// the glyphs themselves. Callers that want pure structural removal with
/// no visual marker can set <see cref="RedactionOptions.DrawBox"/> to false.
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
        private readonly InteractiveRedactionScrubber.TermScrubState _termScrubState = new();

        private readonly UnreadTextAudit.Search _unreadText = new([text], options.CaseSensitive, options.WholeWord, options.Separators);

        // The document as it was before a step changed it.
        private FontGlyphUsage? _fontUsageBefore;
        private List<PdfStream> _xfaPackets = [];
        private int _annotationCutBefore;
        private int _annotationRefusalsBefore;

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
                    document, new[] { text }, options.CaseSensitive, options.WholeWord, options.Separators, depth,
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

            // Filter letters based on includeHiddenLayers setting
            var searchLetters = options.IncludeHiddenLayers
                ? letters
                : letters.Where(l => !l.IsInHiddenOptionalContent).ToList();

            if (searchLetters.Count == 0) return false;

            var searchTextSnapshot = string.Concat(searchLetters.Select(l => l.Value));
            var matches = FindTextMatchLines(searchLetters, text, options.CaseSensitive, options.WholeWord, options.Separators);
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
                var bbox = BoundingBoxOf(matchLetters);
                CountIfVisible(bbox, cropWindow, areas);
                var interactiveOnly = IsInteractiveOnlyMatch(matchLetters);
                if (interactiveOnly)
                    AddInteractiveMatch(matchLetters, bbox, pageNum, areas);
                AddLineAreas(matchLines, interactiveOnly, searchLetters, cropWindow, areas);
            }

            if (areas.Interactive.Count > 0)
                InteractiveRedactionScrubber.ScrubTerm(
                    page, areas.Interactive, areas.DrawingWidgets, areas.Unattributed,
                    text, options.CaseSensitive, options.WholeWord, _termScrubState, options.Separators);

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
                AppendBlackRectangles(page, areas.Markers, options.BoxColor);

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
                areas.Unattributed.Add(BoundingBoxOf(unattributed));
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
                var lineBox = BoundingBoxOf(line);
                areas.MarkerContent.Add(interactiveOnly ? -1 : areas.Content.Count);
                if (!interactiveOnly)
                {
                    areas.Content.Add(GlyphAreaOf(line, lineBox, options.Strategy));
                    areas.Images.Add(lineBox); // full height for the image pass (#1195)
                }
                // #1189: under the overshoot policy the covering box is
                // widened out toward the surviving neighbours, so its
                // width stops being a ruler for the removed string.
                // #1755: under FixedMarker the box is a FIXED size —
                // never derived from bbox's own width at all, unlike
                // overshoot which still rounds UP from it.
                areas.Markers.Add(options.FixedMarker
                    ? FixedMarkerBoxFor(lineBox, line)
                    : options.Width == WidthPolicy.OvershootPreserveLayout
                        ? OvershootBoxFor(lineBox, line, searchLetters, cropWindow)
                        : lineBox);
            }
        }

        private void RemovePageContent(PdfPage page, PassAreas areas)
        {
            // scrubDocumentCarriers: false — RedactText owns its own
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
            var markerShifts = new Dictionary<int, (double Dx, double Dy)>();
            _imageCounts += page.RedactAreasInternal(areas.Content, areas.Images, options.Strategy, scrubDocumentCarriers: false, width: options.Width, removeAttachments: false,
                removeWordDecorations: true, markerShifts: markerShifts);
            // #1904: a centred, right-aligned or justified line was
            // re-anchored around its kept gap; its marker moves with it.
            if (options.FixedMarker)
                for (var m = 0; m < areas.Markers.Count; m++)
                    if (areas.MarkerContent[m] >= 0 && markerShifts.TryGetValue(areas.MarkerContent[m], out var shift))
                        areas.Markers[m] = Shifted(areas.Markers[m], shift.Dx, shift.Dy);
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
            FindWrappedCandidates(page.Letters, text, options.CaseSensitive, options.WholeWord, pageNum,
                _hyphenCandidates, _wordWrapCandidates, options.Separators);
            if (UnreadTextAudit.SplitTerm(page.Letters, pageNum, _unreadText) is { } split)
                _carrierResults.Add(split);

            var remaining = CountOccurrences(page, text, options, kept);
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
                _carrierResults.AddRange(NestedTextCarrierResults(_nestedTextCarriers, text, options.CaseSensitive,
                    document.ComputeReachableObjects(),
                    rewrite: (carrier, pageNum) =>
                    {
                        if (AppearanceStreamRedactor.RewrittenContent(document.GetPage(pageNum), carrier.Stream,
                                carrier.Resources, text, options.CaseSensitive, options.WholeWord, options.Separators) is not { } content)
                            return false;
                        carrier.Stream.DecodedData = content;
                        rewroteNested = true;
                        return true;
                    },
                    options.Separators));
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
                var anyRemoveWhole = Excise.Core.Redaction.CarrierScrubPolicy.AllCarriers.Any(
                    c => (options.Carriers & c) != 0
                         && options.CarrierPolicy.ModeFor(c) == Excise.Core.Redaction.CarrierScrubMode.RemoveWhole);
                if (text.Length < minTermLength && !anyRemoveWhole)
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
                document, new[] { text }, options.CaseSensitive, options.Carriers, policy, options.WholeWord, options.Separators);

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
            // #1493: an image region-redacted (or dropped) on one page is replaced on
            // THAT page only. Every page that still references the same image
            // object keeps the original pixels, including the redacted area's, and
            // the writer saves them. Reported per the carrier policy rather than
            // silently redacted on pages the caller did not ask about. Runs after
            // every page, so a page this call also redacted is not named.
            _carrierResults.AddRange(RetainedOriginals.Report(document, _xfaPackets.Concat(_imageCounts.TouchedOriginals ?? [])));
            _carrierResults.AddRange(UndecodableFormResults(_undecodableForms));
            _carrierResults.AddRange(UnreadTextAudit.Inspect(document, _unreadText));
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
            if (_keptAttachments == null)
                return _removedAttachments.ToList();
            var kept = AttachmentCarrierScrubber.Reconcile(document, _keptAttachments);
            document.RedactionLedger.RecordKeptAttachments(kept);
            return kept;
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
                $"its /Filter {string.Join(" ", g.Key.Filters.Select(f => "/" + f))} could not be decoded" +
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
    /// <param name="term">A term redaction's term: only carriers whose text contains it
    /// (or could not be read) are reported. Null for an area redaction, which
    /// has no term and does not map the carrier's text to page space, so every
    /// carrier with text on the page is reported.</param>
    /// <param name="caseSensitive">The term redaction's case rule.</param>
    /// <param name="reachable">Objects the saved file still holds; a carrier
    /// the redaction removed is not reported. Null keeps every row.</param>
    internal static IEnumerable<CarrierResult> NestedTextCarrierResults(
        IEnumerable<(Excise.Core.Text.NestedTextCarrier Carrier, int Page)> drawn,
        string? term, bool caseSensitive, ISet<int>? reachable,
        Func<Excise.Core.Text.NestedTextCarrier, int, bool>? rewrite = null,
        Excise.Core.Text.SeparatorMatching separators = default)
    {
        bool Holds(Excise.Core.Text.NestedTextCarrier c)
        {
            if (c.Text == null || term == null) return true;
            var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            // Over-report rather than miss: the carrier's spacing is not the page's.
            return c.Text.Contains(term, comparison) ||
                   RemoveWhitespace(c.Text).Contains(RemoveWhitespace(term), comparison) ||
                   TermMatch.Holds(c.Text, [term], caseSensitive, wholeWord: false, separators);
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
                    : term == null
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

    /// <summary>
    /// Occurrences of <paramref name="text"/> still findable on the page AFTER
    /// redaction -- the verification half of #1089.
    ///
    /// <para>⚠️ This is excise reading its own output, which the no-self-oracle
    /// rule says cannot PROVE removal. It does not claim to: it catches removal
    /// that DID NOT LAND, a different and very common failure. Text excise
    /// could never see is bounded by extraction coverage (Limitations #1) and
    /// needs an independent extractor -- #1094.</para>
    /// </summary>
    private static int CountOccurrences(
        PdfPage page, string text, RedactionOptions options, ReviewedRedaction.Tracker? kept)
    {
        try
        {
            var letters = page.Letters;
            var searchLetters = options.IncludeHiddenLayers
                ? letters
                : letters.Where(l => !l.IsInHiddenOptionalContent).ToList();
            // #1052: the verification pass MUST use the same match rule as the
            // removal pass. A stricter re-read would report "gone" for a match
            // the removal never made.
            var matches = FindTextMatches(searchLetters, text, options.CaseSensitive, options.WholeWord, options.Separators);
            if (kept == null) return matches.Count;
            // #2567: a match the reviewer kept is not a failed removal.
            var owners = new InteractiveOwners(page, text, options);
            return matches.Count(m => !kept.Keeps(page.PageNumber, m, owners));
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // A page that will not re-extract cannot be verified. Report it as
            // survived rather than as success: assuming the term is still there
            // is the safe direction.
            return 1;
        }
    }

    /// <summary>
    /// Bounding box that encloses all <paramref name="letters"/>.
    /// </summary>
    internal static PdfRectangle BoundingBoxOf(IReadOnlyList<Letter> letters)
    {
        return new PdfRectangle(
            letters.Min(l => l.GlyphRectangle.Left),
            letters.Min(l => l.GlyphRectangle.Bottom),
            letters.Max(l => l.GlyphRectangle.Right),
            letters.Max(l => l.GlyphRectangle.Top));
    }

    /// <summary>
    /// A narrow rectangle through every matched glyph's center. Search already
    /// identified the exact glyphs, so using their full union with AnyOverlap
    /// can wrongly catch the next line when producer glyph boxes overlap due to
    /// tight leading. The small padding keeps single-glyph and axis-aligned
    /// horizontal/vertical matches non-degenerate (#942).
    /// </summary>
    /// <summary>
    /// #2055: the area one line of a match removes glyphs from. Upright text,
    /// and text a quarter turn turns, is the page-space box as before: the
    /// centreline (#942), or under <see cref="GlyphRemovalStrategy.FullyContained"/>
    /// the line's box. A line turned by any other angle keeps that box for the
    /// carrier passes, and carries the same centreline (or box) in its own line
    /// frame for the glyph decision: around a diagonal run the page-space box
    /// is a square, and it took glyphs of the lines above and below.
    /// </summary>
    private static GlyphArea GlyphAreaOf(IReadOnlyList<Letter> line, PdfRectangle lineBox, GlyphRemovalStrategy strategy)
    {
        var contained = strategy == GlyphRemovalStrategy.FullyContained;
        var box = contained ? lineBox : CenterlineBoxOf(line);
        if (ObliqueDirectionOf(line) is not double angle)
            return box;

        var cells = line.Select(l => TextSelectionEngine.LineFrame(l).Box.Normalize()).ToList();
        var frame = contained
            ? new PdfRectangle(cells.Min(c => c.Left), cells.Min(c => c.Bottom), cells.Max(c => c.Right), cells.Max(c => c.Top))
            : CenterlineBoxOf(cells);
        return new GlyphArea(box, angle, frame);
    }

    /// <summary>
    /// The direction a line of a match advances along, when every glyph of it
    /// shares one direction that is not a multiple of 90 degrees; null
    /// otherwise, and the line is removed through its page-space box.
    /// </summary>
    private static double? ObliqueDirectionOf(IReadOnlyList<Letter> line)
    {
        // Below this |sin 2θ| the turn is a quarter turn (or none), whose glyph
        // cells are their own page-space boxes.
        const double quarterTurnTolerance = 1e-3;
        if (line.Count == 0 || !line.All(TextSelectionEngine.IsTurned)
            || line.Any(l => TextSelectionEngine.DirectionChanges(line[0], l)))
            return null;
        var angle = line[0].BaselineAngle;
        return Math.Abs(Math.Sin(2 * angle)) > quarterTurnTolerance ? angle : null;
    }

    private static PdfRectangle CenterlineBoxOf(IReadOnlyList<Letter> letters) =>
        CenterlineBoxOf(letters.Select(l => l.GlyphRectangle));

    private static PdfRectangle CenterlineBoxOf(IEnumerable<PdfRectangle> glyphs)
    {
        const double padding = 0.01;
        var centers = glyphs.Select(g =>
        {
            var r = g.Normalize();
            return (X: (r.Left + r.Right) * 0.5, Y: (r.Bottom + r.Top) * 0.5);
        }).ToList();

        return new PdfRectangle(
            centers.Min(p => p.X) - padding,
            centers.Min(p => p.Y) - padding,
            centers.Max(p => p.X) + padding,
            centers.Max(p => p.Y) + padding);
    }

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
    {
        if (rects.Count == 0) return;
        var (r, g, b) = boxColor ?? (0.0, 0.0, 0.0);
        (r, g, b) = PdfAEdit.AllowedColor(page.Document, r, g, b);
        PdfAEdit.AfterRedactionBox(page.Document, r, g, b);
        // Tracked spans: this appends five operators, so re-serializing the
        // whole page to do it is exactly the round-trip risk #1093 removes.
        var content = page.GetContentStream(trackSourceSpans: true);
        // The rectangles are in the page's own coordinates, not in ones its content leaves behind.
        var ops = PageContentIsolation.Isolate(content.Operators).ToList();
        // #1586: marked as an ARTIFACT (§14.8.2.2). In a TAGGED document every
        // piece of content must be either tagged as real content or marked as
        // an artifact, and an untagged filled rectangle fails PDF/UA-1 clause
        // 7.1 — measured with veraPDF, which rejected an otherwise conformant
        // document purely because of this box ("Content shall be marked as
        // Artifact or tagged as real content"). A covering box is the textbook
        // artifact: it carries no meaning, and a screen reader that announced
        // it would be reading the redaction rather than the document.
        //
        // Emitted unconditionally, not only for tagged documents: marked
        // content in an untagged page is inert, and a conditional would mean
        // the box is accessible only where somebody remembered to check.
        foreach (var rect in rects)
        {
            ops.Add(new ContentOperator("BMC", new Excise.Core.Primitives.PdfObject[]
            {
                new Excise.Core.Primitives.PdfName("Artifact"),
            }));
            ops.Add(ContentOperator.SaveState());
            if (page.Document.TargetsPdfA && !PdfAEdit.HasOutputIntent(page.Document))
                ops.Add(new ContentOperator("g", new Excise.Core.Primitives.PdfObject[] { new Excise.Core.Primitives.PdfReal(r) }));
            else
                ops.Add(ContentOperator.SetFillRgb(r, g, b));
            ops.Add(ContentOperator.Rectangle(
                rect.Left, rect.Bottom, rect.Right - rect.Left, rect.Top - rect.Bottom));
            ops.Add(ContentOperator.Fill());
            ops.Add(ContentOperator.RestoreState());
            ops.Add(new ContentOperator("EMC"));
        }
        page.SetContentStream(new ContentStream(ops) { SourceBytes = content.SourceBytes, SourceArrayBoundaries = content.SourceArrayBoundaries });
    }

    /// <summary>
    /// Report every occurrence of <paramref name="searchText"/> still on the
    /// page that a line break splits where <see cref="FindTextMatches"/> does
    /// not join it, so redaction cannot remove it: a line-end HYPHEN (#1372),
    /// or a continuation that is not the next line of the same block — the
    /// next column's first line, text to the right (#1750, #1791).
    /// </summary>
    /// <remarks>
    /// <para>The same search over the same text as <see cref="FindTextMatches"/>,
    /// with EVERY line change joined: an ordinary one by a space, a line-end
    /// hyphen by nothing. An occurrence that crosses a break the matcher does
    /// not bridge is a candidate; one whose every break it bridges was a match,
    /// removed or counted as surviving. So a phrase of any length, kerned or
    /// not, is seen here exactly as the matcher would see it.</para>
    ///
    /// <para>A hyphen is reported, never joined: it splits a word, not a phrase,
    /// and <c>well-</c> / <c>known</c> may be one hyphenated word. A hyphen
    /// INSIDE a line is content and never a break.</para>
    /// </remarks>
    internal static void FindWrappedCandidates(
        IReadOnlyList<Letter> letters, string searchText, bool caseSensitive, bool wholeWord, int pageNumber,
        List<HyphenatedTermCandidate> hyphenated, List<WordWrapTermCandidate> wordWrapped,
        Excise.Core.Text.SeparatorMatching separators = default)
    {
        FindWrappedCandidatesIn(letters, searchText, caseSensitive, wholeWord, pageNumber, hyphenated, wordWrapped, separators);
        // #2607: and those only the page's /ActualText reading spells.
        if (ActualTextReading.Of(letters) is not { } reading) return;
        var readHyphenated = new List<HyphenatedTermCandidate>();
        var readWrapped = new List<WordWrapTermCandidate>();
        FindWrappedCandidatesIn(reading.Letters, searchText, caseSensitive, wholeWord, pageNumber, readHyphenated, readWrapped, separators);
        hyphenated.AddRange(readHyphenated.Where(c => !hyphenated.Contains(c)).ToList());
        wordWrapped.AddRange(readWrapped.Where(c => !wordWrapped.Contains(c)).ToList());
    }

    private static void FindWrappedCandidatesIn(
        IReadOnlyList<Letter> letters, string searchText, bool caseSensitive, bool wholeWord, int pageNumber,
        List<HyphenatedTermCandidate> hyphenated, List<WordWrapTermCandidate> wordWrapped,
        Excise.Core.Text.SeparatorMatching separators)
    {
        var lines = new PageLines(letters);
        var text = BuildSearchText(lines, lines.StreamOrder, joinEveryLineChange: true);
        foreach (var (_, from, to) in Locate(letters, text, searchText, caseSensitive, wholeWord, accept: _ => true, separators, formsCrossLines: true))
        {
            // #1884: a break is judged between the glyphs either side of it. A
            // blank glyph left at the end of the line does not bridge it, for
            // the matcher or here.
            Letter? last = null;
            for (var v = text.CharToLetter[from]; v <= text.CharToLetter[to]; v++)
            {
                var next = text.View[v];
                if (string.IsNullOrWhiteSpace(next.Value)) continue;
                var previous = last;
                last = next;
                if (previous == null || lines.SameLine(previous, next)) continue;
                var hyphen = IsHyphen(previous.Value);
                if (!hyphen && lines.IsWrap(previous, next)) continue;

                var at = text.CharToLetter.IndexOf(v, from);
                if (at < 0 || at > to) break;
                var before = text.Text[from..at].TrimEnd();
                var after = text.Text[at..(to + 1)];
                if (hyphen) hyphenated.Add(new HyphenatedTermCandidate(pageNumber, before, after));
                else wordWrapped.Add(new WordWrapTermCandidate(pageNumber, before, after));
                break;
            }
        }

        // A term with a separator in it ('open source', 'open-source') reads a
        // compound split by a line-end hyphen as 'open-' + 'source', not the
        // 'opensource' the pass above joins. Where the matcher bridges the break
        // (a wrap, which keeps the hyphen) it was matched; anywhere else (the next
        // column's first line) search still finds it, so it is reported here
        // rather than left neither removed nor reported.
        if (TermMatch.IsFlexible(MatchingNormalization.Fold(searchText).Trim(), separators))
        {
            var kept = BuildSearchText(lines, lines.StreamOrder, joinEveryLineChange: true, keepLineEndHyphen: true);
            foreach (var (_, from, to) in Locate(letters, kept, searchText, caseSensitive, wholeWord, accept: _ => true, separators, formsCrossLines: true))
            {
                Letter? last = null;
                for (var v = kept.CharToLetter[from]; v <= kept.CharToLetter[to]; v++)
                {
                    var next = kept.View[v];
                    if (string.IsNullOrWhiteSpace(next.Value)) continue;
                    var previous = last;
                    last = next;
                    if (previous == null || lines.SameLine(previous, next) || lines.IsWrap(previous, next)) continue;
                    // Any other break was joined by a space above, and reported there.
                    if (!IsHyphen(previous.Value)) break;

                    var at = kept.CharToLetter.IndexOf(v, from);
                    if (at < 0 || at > to) break;
                    var before = kept.Text[from..at].TrimEnd();
                    if (before.EndsWith(previous.Value, StringComparison.Ordinal))
                        before = before[..^previous.Value.Length];
                    var candidate = new HyphenatedTermCandidate(pageNumber, before, kept.Text[at..(to + 1)]);
                    if (!hyphenated.Contains(candidate)) hyphenated.Add(candidate);
                    break;
                }
            }
        }

        // #1883: a line with a wide gap inside it may end before the gap (a
        // column of one line beside the block). Not a wrap excise can confirm,
        // and not one to call clean.
        foreach (var gap in lines.GapWraps)
        {
            if (GapTextToSearch(lines, gap, searchText, caseSensitive, wholeWord, separators) is not var (gapText, wrap)) continue;
            foreach (var (_, from, to) in Locate(letters, gapText, searchText, caseSensitive, wholeWord, accept: _ => true, separators, formsCrossLines: true))
            {
                var at = gapText.CharToLetter.IndexOf(wrap, from);
                if (at <= from || at > to) continue;
                wordWrapped.Add(new WordWrapTermCandidate(pageNumber, gapText.Text[from..at].TrimEnd(), gapText.Text[at..(to + 1)]));
            }
        }
    }

    /// <summary>
    /// The text a match across <paramref name="gap"/> is searched in, and the
    /// view letter the wrap starts at; null when no match can cross it (#2576).
    /// </summary>
    /// <remarks>
    /// A page can have thousands of gaps in one long block, and only the text
    /// around a gap can hold a match that crosses it. So a window around the gap
    /// is read first: as much as one match can span on either side
    /// (<see cref="TermMatch.LongestSpan"/>), and the whole of the words there.
    /// Only when some match in it crosses the gap is the line searched from its
    /// start, because matches do not overlap and an earlier one can take the
    /// letters of a later one. What follows the window never changes the answer.
    /// </remarks>
    private static (SearchText Text, int Wrap)? GapTextToSearch(
        PageLines lines, PageLines.GapWrap gap, string searchText, bool caseSensitive, bool wholeWord,
        Excise.Core.Text.SeparatorMatching separators)
    {
        var needle = TermMatch.Needle(searchText, caseSensitive, separators);
        if (needle.Length == 0) return null;
        var reach = TermMatch.LongestSpan(needle) + 2;
        var lineLength = gap.End - gap.Start + 1;
        for (int before = reach, after = reach + gap.Lead; ;)
        {
            before = Math.Min(before, lineLength);
            var rest = lines.LettersAfter(gap).Take(after).ToList();
            var text = BuildSearchText(lines, Enumerable.Range(gap.End - before + 1, before).Concat(rest).ToList(), joinEveryLineChange: true);
            var at = text.CharToLetter.IndexOf(before + gap.Lead);

            var word = at;
            while (word > 0 && TermMatch.IsWordChar(text.Text[word - 1])) word--;
            var wholeBefore = before == lineLength || word >= reach;
            // The last letter's own characters may still change: a line-end hyphen
            // is dropped once the next line is read.
            var wholeAfter = rest.Count < after;
            for (var c = at + reach; !wholeAfter && c < text.Text.Length && text.CharToLetter[c] < text.View.Count - 1; c++)
                wholeAfter = !TermMatch.IsWordChar(text.Text[c]);
            if (!wholeBefore) before *= 2;
            if (!wholeAfter) after *= 2;
            if (!wholeBefore || !wholeAfter) continue;

            var matchEnd = MatchEndIn(text, searchText, caseSensitive, wholeWord, separators, formsCrossLines: true);
            if (!Enumerable.Range(0, at).Any(i => matchEnd(i) >= at)) return null;
            return before == lineLength
                ? (text, before + gap.Lead)
                : (BuildSearchText(lines, Enumerable.Range(gap.Start, lineLength).Concat(rest).ToList(), joinEveryLineChange: true), lineLength + gap.Lead);
        }
    }

    private static bool IsHyphen(string value) =>
        value == "-" || value == "‐" || value == "­";

    /// <summary>
    /// Find every occurrence of <paramref name="searchText"/> in the
    /// concatenated letter sequence of a page and return the letter-slices
    /// that spell each match.
    /// </summary>
    /// <remarks>
    /// The letter sequence is already in reading order (rotation-aware via
    /// <c>TextExtractor</c>). Text is normalized (curly→straight quotes,
    /// en/em dash→hyphen, whitespace collapse) before comparison so
    /// typographic variation doesn't block a match. Matches are
    /// non-overlapping — greedy left-to-right. A match may wrap onto the next
    /// line of its block (#1791); <see cref="LinesOf"/> splits it for removal.
    /// A block whose lines the stream does not draw one after the other (two
    /// columns drawn row by row) is searched line after line as well (#1883);
    /// only a match across such a wrap is taken from that search.
    /// </remarks>
    internal static List<List<Letter>> FindTextMatches(
        IReadOnlyList<Letter> letters, string searchText, bool caseSensitive,
        bool wholeWord = false,   // #1052
        Excise.Core.Text.SeparatorMatching separators = default) =>
        FindTextMatchLines(letters, searchText, caseSensitive, wholeWord, separators).Select(m => m.Letters).ToList();

    /// <summary>
    /// <see cref="FindTextMatches"/>, each match with its lines
    /// (<see cref="LinesOf"/>) for removal, split by the same line model that
    /// matched it.
    /// </summary>
    internal static List<(List<Letter> Letters, List<List<Letter>> Lines)> FindTextMatchLines(
        IReadOnlyList<Letter> letters, string searchText, bool caseSensitive, bool wholeWord = false,
        Excise.Core.Text.SeparatorMatching separators = default)
    {
        if (string.IsNullOrEmpty(searchText) || letters.Count == 0)
            return new List<(List<Letter>, List<List<Letter>>)>();
        var lines = new PageLines(letters);
        var matches = MatchesOn(lines, letters, searchText, caseSensitive, wholeWord, separators)
            .Select(m => (Letters: m, Lines: LinesOf(m, lines))).ToList();
        if (ActualTextReading.Of(letters) is { } reading)
            AddActualTextMatches(matches, reading, searchText, caseSensitive, wholeWord, separators);
        return matches;
    }

    /// <summary>
    /// #2607: the matches only the page's <c>/ActualText</c> reading spells, as the glyphs that
    /// stand for them. The glyphs' own reading is searched first and all of it is kept, so an
    /// <c>/ActualText</c> can add a match and never hide one (#1191).
    /// </summary>
    /// <remarks>
    /// A match on text whose glyphs are not known (<see cref="ActualTextReading.Located"/>: one
    /// <c>/ActualText</c> of several words over glyphs that read otherwise) is not taken. Removing
    /// a guess would take glyphs nobody asked to remove; the term still leaves the
    /// <c>/ActualText</c> itself with the marked-content carrier (#1854).
    /// </remarks>
    private static void AddActualTextMatches(
        List<(List<Letter> Letters, List<List<Letter>> Lines)> matches, ActualTextReading reading,
        string searchText, bool caseSensitive, bool wholeWord, Excise.Core.Text.SeparatorMatching separators)
    {
        var lines = new PageLines(reading.Letters);
        var found = MatchesOn(lines, reading.Letters, searchText, caseSensitive, wholeWord, separators);
        if (found.Count == 0) return;

        var indexOf = new Dictionary<Letter, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < reading.Letters.Count; i++) indexOf[reading.Letters[i]] = i;
        List<Letter> Glyphs(List<Letter> read) => read.SelectMany(l => reading.Sources(indexOf[l])).ToList();

        var taken = new HashSet<Letter>(matches.SelectMany(m => m.Letters), ReferenceEqualityComparer.Instance);
        foreach (var match in found)
        {
            if (match.Exists(l => !reading.Located(indexOf[l]))) continue;
            var glyphs = Glyphs(match);
            if (glyphs.TrueForAll(taken.Contains)) continue;
            // The same occurrence, read short by the glyphs alone, is one match.
            var whole = new HashSet<Letter>(glyphs, ReferenceEqualityComparer.Instance);
            matches.RemoveAll(m => m.Letters.TrueForAll(whole.Contains));
            matches.Add((glyphs, LinesOf(match, lines).Select(Glyphs).ToList()));
            taken.UnionWith(glyphs);
        }
    }

    private static List<List<Letter>> MatchesOn(
        PageLines lines, IReadOnlyList<Letter> letters, string searchText, bool caseSensitive, bool wholeWord,
        Excise.Core.Text.SeparatorMatching separators)
    {
        var matches = Locate(letters, BuildSearchText(lines, lines.StreamOrder, joinEveryLineChange: false),
                searchText, caseSensitive, wholeWord, slice => IsSpatiallyCoherent(lines, slice), separators)
            .Select(m => m.Letters).ToList();
        // #2067: a form is a whole word, so a word glued to its neighbour by a kerned
        // gap (#2242) would hide it; under word forms the loose pass runs for every term.
        var looseGaps = searchText.Any(char.IsWhiteSpace) || separators.WordForms;
        if (lines.OffStreamBlocks.Count == 0 && !looseGaps) return matches;

        var taken = new HashSet<Letter>(matches.SelectMany(m => m), ReferenceEqualityComparer.Instance);
        void Add(SearchText text, Func<List<Letter>, bool> accept)
        {
            foreach (var (slice, _, _) in Locate(letters, text, searchText, caseSensitive, wholeWord, accept, separators))
            {
                if (slice.Exists(taken.Contains)) continue;
                matches.Add(slice);
                taken.UnionWith(slice);
            }
        }

        foreach (var block in lines.OffStreamBlocks)
            Add(BuildSearchText(lines, block, joinEveryLineChange: false),
                m => IsSpatiallyCoherent(lines, m) && lines.CrossesOffStreamWrap(m));

        // #2242: a term with a space in it is searched again with a space at every
        // gap the independent extractors read as a word break (pdfTeX sets word
        // space as TJ kerning of about 0.2-0.3 em, below the strict bar). The pass
        // only adds: a term without a space never reaches it, and every match
        // above is kept.
        if (looseGaps)
        {
            Add(BuildSearchText(lines, lines.StreamOrder, joinEveryLineChange: false, looseWordGaps: true),
                m => IsSpatiallyCoherent(lines, m));
            foreach (var block in lines.OffStreamBlocks)
                Add(BuildSearchText(lines, block, joinEveryLineChange: false, looseWordGaps: true),
                    m => IsSpatiallyCoherent(lines, m) && lines.CrossesOffStreamWrap(m));
        }
        return matches;
    }

    /// <summary>A page's letters as one searchable string (<see cref="BuildSearchText"/>).</summary>
    /// <param name="View">The letters searched, in order, with overprinted copies collapsed (#1047).</param>
    /// <param name="SpanStart">Per view letter, the first original letter it stands for.</param>
    /// <param name="SpanEnd">Per view letter, the last original letter it stands for.</param>
    /// <param name="Text">The string searched.</param>
    /// <param name="CharToLetter">Per character of <paramref name="Text"/>, its view letter.</param>
    /// <param name="Lines">The page's line model.</param>
    private sealed record SearchText(
        List<Letter> View, List<int> SpanStart, List<int> SpanEnd, string Text, List<int> CharToLetter, PageLines Lines);

    /// <summary>
    /// The page's letters as the one string both the matcher and the wrap net
    /// search, each character mapped back to its letter.
    /// </summary>
    /// <remarks>
    /// <para>#1047: overprinted duplicates are collapsed. Faux-bold is drawn by
    /// stamping the same run several times at sub-point offsets; excise's letter
    /// model faithfully records every copy, so a 4x-stamped "Test test" reads as
    /// "TTTTeeeesssstttt" and a search for "test" matches NOTHING. The term then
    /// survives and RedactText reports success — Limitations #1, exactly.</para>
    ///
    /// <para>#1177: a space is INFERRED where a horizontal gap separates two
    /// same-line glyphs, exactly as JoinText does. Without it the search runs over
    /// the SPACELESS glyph concatenation, so "your software" reads as
    /// "yoursoftware" and a search for "yours" matches across the word boundary —
    /// foss-primer reported 29 "yours" (your+software/server/self) where the page
    /// shows 7.</para>
    ///
    /// <para>#1791: a space is also inferred at a line WRAP
    /// (<see cref="PageLines.IsWrap"/>), which stands in for the space a producer does
    /// not draw at the end of a line, so a phrase of any length matches across
    /// it. A line-end hyphen joins nothing there: it stays, as it reads. Any
    /// other line change joins nothing either: text continuing anywhere but the
    /// next line of its block is not read as the same phrase. With
    /// <paramref name="joinEveryLineChange"/> (the net,
    /// <see cref="FindWrappedCandidates"/>) every line change is joined, a
    /// line-end hyphen by dropping it.</para>
    ///
    /// <para>An inferred space maps to the PREVIOUS letter (it adds no real
    /// letter), so a match's removed slice is unchanged; a needle without that
    /// space simply cannot span the gap.</para>
    /// </remarks>
    /// <param name="lines">The page's line model.</param>
    /// <param name="order">The view letters to read, in order: the stream, or one block line after line (#1883).</param>
    /// <param name="joinEveryLineChange">Join every line change (the net) rather than only a wrap.</param>
    /// <param name="keepLineEndHyphen">With <paramref name="joinEveryLineChange"/>, keep a line-end hyphen
    /// as the matcher reads it instead of dropping it.</param>
    /// <param name="looseWordGaps">Infer a space at every gap <see cref="PageLines.IsLooseWordGapAt"/>
    /// takes, not only at <see cref="PageLines.IsInferredWordGapAt"/>'s (#2242).</param>
    private static SearchText BuildSearchText(
        PageLines lines, IReadOnlyList<int> order, bool joinEveryLineChange, bool keepLineEndHyphen = false,
        bool looseWordGaps = false)
    {
        var view = new List<Letter>(order.Count);
        var spanStart = new List<int>(order.Count);
        var spanEnd = new List<int>(order.Count);
        foreach (var v in order)
        {
            view.Add(lines.View[v]);
            spanStart.Add(lines.SpanStart[v]);
            spanEnd.Add(lines.SpanEnd[v]);
        }

        var sb = new StringBuilder(view.Count);
        var characterToLetter = new List<int>(view.Count);
        for (var letterIndex = 0; letterIndex < view.Count; letterIndex++)
        {
            if (letterIndex > 0)
            {
                var previous = view[letterIndex - 1];
                var current = view[letterIndex];
                var lineChange = !string.IsNullOrWhiteSpace(previous.Value)
                    && !string.IsNullOrWhiteSpace(current.Value)
                    && (joinEveryLineChange
                        ? !lines.SameLineAt(order[letterIndex - 1], order[letterIndex])
                        : lines.IsWrap(previous, current));
                if (lineChange && IsHyphen(previous.Value))
                {
                    if (joinEveryLineChange && !keepLineEndHyphen)
                    {
                        sb.Length -= previous.Value.Length;
                        characterToLetter.RemoveRange(characterToLetter.Count - previous.Value.Length, previous.Value.Length);
                    }
                }
                else if (lineChange
                         || (looseWordGaps
                             ? lines.IsLooseWordGapAt(order[letterIndex - 1], order[letterIndex])
                               || lines.IsRightToLeftWordGap(view, letterIndex)
                             : lines.IsInferredWordGapAt(order[letterIndex - 1], order[letterIndex])))
                {
                    sb.Append(' ');
                    characterToLetter.Add(letterIndex - 1);
                }
            }
            var value = view[letterIndex].Value;
            sb.Append(value);
            for (var charIndex = 0; charIndex < value.Length; charIndex++)
                characterToLetter.Add(letterIndex);
        }

        return new SearchText(view, spanStart, spanEnd, sb.ToString(), characterToLetter, lines);
    }

    /// <summary>
    /// Every occurrence of <paramref name="searchText"/> in <paramref name="text"/>
    /// that <paramref name="accept"/> takes, as the original letters it covers
    /// and its character span. Non-overlapping, greedy left-to-right.
    /// </summary>
    private static List<(List<Letter> Letters, int From, int To)> Locate(
        IReadOnlyList<Letter> letters, SearchText text, string searchText, bool caseSensitive, bool wholeWord,
        Func<List<Letter>, bool> accept, Excise.Core.Text.SeparatorMatching separators = default,
        bool formsCrossLines = false)
    {
        var matches = new List<(List<Letter> Letters, int From, int To)>();
        var (_, spanStart, spanEnd, fullText, characterToLetter, _) = text;
        var matchEnd = MatchEndIn(text, searchText, caseSensitive, wholeWord, separators, formsCrossLines);
        int i = 0;
        while (i < fullText.Length)
        {
            var endIndex = matchEnd(i);
            if (endIndex >= i && endIndex < characterToLetter.Count)
            {
                var firstLetter = characterToLetter[i];
                var lastLetter = characterToLetter[endIndex];

                // Expand back to EVERY original letter the matched view
                // covers, so all overprinted copies are removed. Removing
                // only the representative would leave the other stamps
                // drawn and extractable — a redaction that looks done.
                // Letter by letter, never a range of the stream: a block
                // read line after line (#1883) is not contiguous in it, and
                // the range would sweep in the other column (#942).
                var slice = new List<Letter>();
                for (var position = firstLetter; position <= lastLetter; position++)
                    for (var letterIndex = spanStart[position]; letterIndex <= spanEnd[position]; letterIndex++)
                        slice.Add(letters[letterIndex]);
                if (accept(slice))
                {
                    matches.Add((slice, i, endIndex));
                    i = endIndex + 1;
                    continue;
                }
            }

            i++;
        }

        return matches;
    }

    /// <summary>
    /// For each position of <paramref name="text"/>, the last index of the match
    /// of <paramref name="searchText"/> that starts there, or -1.
    /// </summary>
    private static Func<int, int> MatchEndIn(
        SearchText text, string searchText, bool caseSensitive, bool wholeWord,
        Excise.Core.Text.SeparatorMatching separators, bool formsCrossLines)
    {
        var (view, _, _, fullText, characterToLetter, lines) = text;

        // Trim only the caller's needle. Trimming each candidate source window
        // lets matching start on an unrelated whitespace glyph, whose geometry
        // may be on another line or column. The resulting bounding box can span
        // most of a page and destroy remote text (#942).
        // #1871 and the case and accent rules: the needle in the one matching
        // space search uses (TermMatch.MatchSpace), so a ß reads as ss here too.
        var needle = TermMatch.Needle(searchText, caseSensitive, separators);
        if (needle.Length == 0) return _ => -1;
        // #2067: under word forms, a whole word that is a form of a one-word term matches
        // too. A word ends at a line change, as whole-word's boundary does (#1834), except
        // in the wrap net's text (formsCrossLines), which puts a space at every line change
        // and joins a line-end hyphen, so a form split by one is found there and reported.
        var formKeys = separators.WordForms ? TermMatch.FormKeys(searchText, separators) : null;
        bool JoinedWithNext(int at) =>
            formsCrossLines
            || (at + 1 < characterToLetter.Count
                && lines.SameLine(view[characterToLetter[at]], view[characterToLetter[at + 1]]));

        // #1052: whole-word matching, when the user asked for it. #1000
        // decided substring stays the DEFAULT — it is right for a case
        // number inside a longer citation — precisely because the
        // alternative would be an explicit choice rather than a silent
        // global rule. This is that choice: a match must be bounded by a
        // non-word character (or the start/end of the run) on BOTH sides,
        // so redacting "Lee" no longer guts "Sleeman". #1834: a
        // neighbour on another line bounds it too. fullText has no
        // separator at a line change that is not a wrap (#1791), so
        // without this "Lee" ending one line reads as "Leetop".
        bool BoundedBy(int neighbour, int inside) =>
            neighbour < 0 || neighbour >= fullText.Length
            || !TermMatch.IsWordChar(fullText[neighbour])
            || !lines.SameLine(view[characterToLetter[neighbour]], view[characterToLetter[inside]]);

        // NOTE: every position is tried, not `i <= fullText.Length - needle.Length` —
        // normalization can EXPAND raw text (a lam-alef ligature is one raw char but
        // two needle chars), so a raw window shorter than the needle can still match.
        return i =>
        {
            var endIndex = TermMatch.MatchEnd(fullText, i, needle, caseSensitive, separators);
            if (endIndex >= 0 && wholeWord && !(BoundedBy(i - 1, i) && BoundedBy(endIndex + 1, endIndex)))
                endIndex = -1;
            if (formKeys != null)
            {
                var formEnd = TermMatch.FormEnd(fullText, i, formKeys, separators, JoinedWithNext);
                if (formEnd > endIndex) endIndex = formEnd;
            }
            return endIndex;
        };
    }

    /// <summary>#1904, #2062: <paramref name="box"/> moved by (<paramref name="dx"/>, <paramref name="dy"/>), its marker following its re-anchored run.</summary>
    internal static PdfRectangle Shifted(PdfRectangle box, double dx, double dy)
    {
        var b = box.Normalize();
        return new PdfRectangle(b.Left + dx, b.Bottom + dy, b.Right + dx, b.Top + dy);
    }

    /// <summary>
    /// #1755 — the covering box for one match under <see cref="WidthPolicy.FixedMarker"/>:
    /// a FIXED number of ems of the match's own font size, anchored at the
    /// removed run's left edge, with NO dependence on the removed run's actual
    /// width at all.
    /// </summary>
    /// <remarks>
    /// <para>This is the property <see cref="OvershootBoxFor"/> does not have:
    /// overshoot still ROUNDS UP from the removed width, so it merely coarsens
    /// the measurement into buckets — two candidates in the same bucket become
    /// indistinguishable, but the bucket itself still correlates with length.
    /// A fixed multiple of the font size carries no information about the
    /// removed string at all: every redaction on the same font size draws the
    /// identical mark.</para>
    /// <para><b>Anchored left, matching how <see cref="WidthPolicy.CloseGap"/>
    /// reflows the line</b> (FixedMarker closes the gap the same way — see
    /// <see cref="RedactionOptions.CloseWidth"/>): the surviving text that
    /// followed the removed run shifts left to sit exactly at
    /// <c>bbox.Left</c>, so anchoring the marker there places it right where
    /// the removed text was, with the reflowed continuation immediately after
    /// it. A line the ledger re-anchors (centred, right-aligned, justified)
    /// moves the marker with its run after the glyph pass (#1904).</para>
    /// <para>The glyph pass keeps exactly the marker's length in the line, so
    /// the box covers none of the text after it. On a quarter-turned line the
    /// marker lies along the baseline from where the removed run began, and
    /// spans the line across it (#2062).</para>
    /// </remarks>
    internal static PdfRectangle FixedMarkerBoxFor(
        PdfRectangle bbox,
        IReadOnlyList<Letter> matchLetters)
    {
        var box = bbox.Normalize();
        var height = box.Top - box.Bottom;
        if (height <= 0) return bbox;

        // Same "one em of the match's own font size" reference OvershootBoxFor
        // uses for its bucket — but here it IS the width, not a rounding unit,
        // so no removed-width measurement ever enters the computation at all.
        var em = matchLetters.Count > 0 ? RenderedEm(matchLetters) : height;
        if (!(em > 0)) return bbox;

        var width = FixedMarkerEms * em;
        // #2062: on a quarter-turned line the marker lies along the baseline,
        // from where the removed run starts, and across it spans the line.
        if (QuarterTurn(matchLetters) is var (dx, dy) && (dx, dy) != (1, 0))
        {
            var start = RunStart(matchLetters, dx, dy);
            return dy != 0
                ? new PdfRectangle(box.Left, Math.Min(start, start + dy * width), box.Right, Math.Max(start, start + dy * width))
                : new PdfRectangle(start - width, box.Bottom, start, box.Top);
        }
        return new PdfRectangle(box.Left, box.Bottom, box.Left + width, box.Top);
    }

    /// <summary>#2062: the length a FixedMarker keeps along a line, two rendered ems of its glyphs.</summary>
    internal static double FixedMarkerLength(IReadOnlyList<Letter> letters) =>
        letters.Count == 0 ? 0 : FixedMarkerEms * RenderedEm(letters);

    /// <summary>
    /// #2062: how far <paramref name="area"/> reaches along a quarter-turned
    /// line from where <paramref name="letters"/> start: an area redaction's
    /// marker is the area itself, and the line keeps room up to its far edge.
    /// </summary>
    internal static double ExtentAlongLine(PdfRectangle area, IReadOnlyList<Letter> letters)
    {
        if (letters.Count == 0 || QuarterTurn(letters) is not var (dx, dy)) return 0;
        var a = area.Normalize();
        var start = RunStart(letters, dx, dy);
        return dx == 1 ? a.Right - start : dx == -1 ? start - a.Left : dy == 1 ? a.Top - start : start - a.Bottom;
    }

    /// <summary>
    /// #2062: the page-space direction (one of (1,0), (0,1), (−1,0), (0,−1))
    /// every glyph of <paramref name="letters"/> advances along, or null when
    /// they do not share one quarter turn.
    /// </summary>
    private static (int Dx, int Dy)? QuarterTurn(IReadOnlyList<Letter> letters)
    {
        if (letters.Count == 0) return null;
        (int, int)? Of(Letter l)
        {
            var (c, s) = (Math.Cos(l.BaselineAngle), Math.Sin(l.BaselineAngle));
            if (Math.Abs(c) > 1 - 1e-6) return ((int)Math.Round(c), 0);
            if (Math.Abs(s) > 1 - 1e-6) return (0, (int)Math.Round(s));
            return null;
        }
        var first = Of(letters[0]);
        return first != null && letters.All(l => Of(l) == first) ? first : null;
    }

    /// <summary>Where a run of quarter-turned glyphs begins along its baseline: its first pen position.</summary>
    private static double RunStart(IReadOnlyList<Letter> letters, int dx, int dy) =>
        dx == 1 ? letters.Min(l => l.StartX)
        : dx == -1 ? letters.Max(l => l.StartX)
        : dy == 1 ? letters.Min(l => l.StartY)
        : letters.Max(l => l.StartY);

    /// <summary>
    /// A glyph cell's extent across its baseline: its page-space height, or
    /// for text turned by a quarter turn its width (#2062). One rendered em of
    /// the glyph's size.
    /// </summary>
    internal static double CellHeight(Letter letter)
    {
        var r = letter.GlyphRectangle.Normalize();
        return Math.Abs(Math.Sin(letter.BaselineAngle)) > Math.Abs(Math.Cos(letter.BaselineAngle)) ? r.Width : r.Height;
    }

    /// <summary>
    /// Marker width for <see cref="FixedMarkerBoxFor"/>, in ems of the match's
    /// font size. A constant, not a <see cref="RedactionOptions"/> knob: making
    /// it caller-choosable would let a caller pick a size that happens to fit
    /// one particular candidate, which is the same shape of leak #1754's
    /// width-quantise option was found to have (a bucket is still a
    /// measurement). Two ems comfortably covers a short redacted run's own
    /// width without depending on what it was.
    /// </summary>
    private const double FixedMarkerEms = 2.0;

    /// <summary>
    /// One em of <paramref name="letters"/> as RENDERED: the larger of the
    /// <c>Tf</c> size and the median glyph-cell height, which carries the text
    /// matrix's scale. A form that sets <c>/F1 1 Tf</c> and scales by
    /// <c>12 0 0 12 x y Tm</c> (the W-9 idiom) has a <c>Tf</c> size of 1; an em
    /// of 1 pt made the overshoot box the removed run's exact width to within a
    /// point and the fixed marker 2 pt wide. Never smaller than the <c>Tf</c>
    /// size, so unscaled text is unchanged.
    /// </summary>
    internal static double RenderedEm(IReadOnlyList<Letter> letters)
    {
        var tf = letters.Max(l => l.FontSize);
        var heights = letters.Select(CellHeight)
            .Where(h => h > 0).OrderBy(h => h).ToList();
        return heights.Count == 0 ? tf : Math.Max(tf, heights[heights.Count / 2]);
    }

    /// <summary>
    /// #1189 — the covering box for one match, WIDENED so its width no longer
    /// measures the removed string.
    /// </summary>
    /// <remarks>
    /// <para>A box drawn to the exact extent of the removed run is a ruler
    /// (#1140): given a candidate list, the reader measures the box and discards
    /// every candidate whose rendered width differs. Rounding the box width UP
    /// to a whole em blurs that measurement — candidates whose widths fall in
    /// the same bucket become indistinguishable, which is exactly the case an
    /// attacker separating similar names is in.</para>
    /// <para><b>Measured, not assumed:</b> the first design here grew the box to
    /// fill the gap between the surviving neighbours. That does almost nothing
    /// in running text — the following words SHIFT with the secret's length, so
    /// the gap scales with the very quantity being hidden. The oracle test
    /// caught it (223 px apart on two secrets that should have matched).</para>
    /// <para>The bound is the surviving text itself: the box grows only into the
    /// gap between the nearest kept glyph on each side, minus a margin, and
    /// never past the page window. Eating a neighbour would destroy content the
    /// user did not ask to redact — the collateral this project has repeatedly
    /// been bitten by (#942, #1038). <b>Where that slack is smaller than the
    /// rounding needs, the box grows as far as it can and the bucket is NOT
    /// reached</b>; the residue is then only partly blurred. That limit is real
    /// and is pinned by a test rather than papered over.</para>
    /// <para>⚠️ It does NOT close the width channel in the FILE. Preserving
    /// layout means one TJ adjustment equal to the removed advance survives in
    /// the content stream. See <see cref="WidthPolicy.OvershootPreserveLayout"/>.
    /// </para>
    /// </remarks>
    internal static PdfRectangle OvershootBoxFor(
        PdfRectangle bbox,
        IReadOnlyList<Letter> matchLetters,
        IReadOnlyList<Letter> allLetters,
        PdfRectangle window)
    {
        var box = bbox.Normalize();
        var height = box.Top - box.Bottom;
        var width = box.Right - box.Left;
        if (height <= 0 || width <= 0) return bbox;

        // The bucket size. One em of the removed text: coarse enough that names
        // of similar length collapse together, small enough to fit in the slack
        // an ordinary word gap provides.
        var em = matchLetters.Count > 0 ? RenderedEm(matchLetters) : height;
        if (!(em > 0)) return bbox;

        var midY = (box.Bottom + box.Top) / 2.0;
        var win = window.Normalize();

        // Reference identity: the match letters are the same objects as in the
        // page's letter list, and two glyphs can legitimately compare equal.
        var removed = new HashSet<Letter>(matchLetters, ReferenceEqualityComparer.Instance);

        // How far can the box grow before it touches surviving text on this
        // line? Start at the page window and pull in for every kept neighbour.
        // Whitespace glyphs are not neighbours — their space IS the slack.
        var leftLimit = win.Left;
        var rightLimit = win.Right;
        foreach (var letter in allLetters)
        {
            if (removed.Contains(letter)) continue;
            if (string.IsNullOrWhiteSpace(letter.Value)) continue;

            var r = letter.GlyphRectangle.Normalize();
            if (Math.Abs((r.Bottom + r.Top) / 2.0 - midY) > height / 2.0) continue;   // same line only

            if (r.Right <= box.Left) leftLimit = Math.Max(leftLimit, r.Right);
            else if (r.Left >= box.Right) rightLimit = Math.Min(rightLimit, r.Left);
        }

        // Leave a hairline so the box abuts rather than overlaps its neighbour.
        var margin = height * 0.05;
        var leftSlack = Math.Max(0, box.Left - (leftLimit + margin));
        var rightSlack = Math.Max(0, (rightLimit - margin) - box.Right);
        var slack = leftSlack + rightSlack;
        if (slack <= 0) return bbox;

        // Round the width UP to the next whole em, as far as the slack allows.
        var target = Math.Ceiling(width / em) * em;
        var grow = Math.Min(target - width, slack);
        if (grow <= 0) return bbox;

        // Grow right first, then left — an asymmetric box is fine; only its
        // WIDTH is the measurement being blurred.
        var growRight = Math.Min(grow, rightSlack);
        var growLeft = Math.Min(grow - growRight, leftSlack);
        return new PdfRectangle(box.Left - growLeft, box.Bottom, box.Right + growRight, box.Top);
    }

    /// <summary>
    /// The page's line model, which the matcher and the wrap net share: the
    /// letters with overprinted copies collapsed (#1047), the way each glyph's
    /// line runs (#1882), and the line each line wraps onto (#1791, #1883).
    /// </summary>
    /// <remarks>
    /// <para>#1882: every predicate is read in the glyph's own writing
    /// direction, so text rotated by its matrix (landscape content drawn on a
    /// portrait page with <c>0 1 -1 0 612 0 cm</c>) has lines, word gaps and
    /// wraps exactly as upright text does. #2011: the direction is the one the
    /// content-stream walker computed from Tm × CTM and the sign of Th
    /// (<see cref="Letter.BaselineAngle"/>), at its exact angle, and each box is
    /// read in <see cref="TextSelectionEngine.Frame"/>, the line frame page
    /// text, Find and selection read. Glyphs share a line only when
    /// <see cref="TextSelectionEngine.WritingModeChanges"/> says they share a
    /// direction. Inferring the direction from glyph origins snapped to a
    /// quarter turn left a wrap in text turned 30 or 45 degrees unremoved
    /// (#1891). An upright glyph's box is its <see cref="Letter.GlyphRectangle"/>
    /// unchanged, so an ordinary page reads exactly as it did.</para>
    ///
    /// <para>#1883: wraps are found by geometry, not by stream order. A page
    /// that draws two columns row by row puts the other column's line between
    /// two lines of a block, and a stream-order rule joined a line to the other
    /// column's next line while never joining it to its own.</para>
    /// </remarks>
    private sealed class PageLines
    {
        /// <summary>The letters with overprinted copies collapsed, in stream order.</summary>
        public List<Letter> View { get; }

        /// <summary>Per view letter, the first original letter it stands for.</summary>
        public List<int> SpanStart { get; }

        /// <summary>Per view letter, the last original letter it stands for.</summary>
        public List<int> SpanEnd { get; }

        /// <summary>Every view letter, in stream order.</summary>
        public List<int> StreamOrder { get; }

        /// <summary>#1883: the view letters of each block, line after line, that
        /// wraps between lines the stream does not draw one after the other.</summary>
        public List<List<int>> OffStreamBlocks { get; } = new();

        /// <summary>#1883: a line with a wide gap inside it, read as if it ended
        /// before the gap and wrapped there: view letters <c>Start</c> to
        /// <c>End</c>, then the lines it wraps onto (<see cref="LettersAfter"/>).
        /// The text after the gap may be a column of one line beside the block, or
        /// the rest of a justified line; which is not knowable, so a match across
        /// this break is reported, never removed.</summary>
        public List<GapWrap> GapWraps { get; } = new();

        /// <summary>One of <see cref="GapWraps"/>; <c>Lead</c> counts the blanks before the
        /// first glyph of the line it wraps onto, where the wrap starts.</summary>
        public readonly record struct GapWrap(int Line, int Start, int End, int Lead);

        private List<Line> _lines = new();

        // Per line, the line it wraps onto, or -1.
        private int[] _successor = Array.Empty<int>();

        /// <summary>The view letters of the lines <paramref name="gap"/>'s line wraps onto, from the first glyph on.</summary>
        public IEnumerable<int> LettersAfter(GapWrap gap)
        {
            for (var l = _successor[gap.Line]; l >= 0; l = _successor[l])
                for (var v = _lines[l].Start; v <= _lines[l].End; v++)
                    yield return v;
        }

        // Per view letter, its direction (DirectionsOf) and its box in its line's frame.
        private readonly int[] _dirAt;
        private readonly PdfRectangle[] _rectAt;

        // Every copy of a wrapping line's last glyph, and of the first glyph of
        // the line it wraps onto, keyed to that wrap.
        private readonly Dictionary<Letter, int> _wrapFrom = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Letter, int> _wrapTo = new(ReferenceEqualityComparer.Instance);
        private readonly List<bool> _wrapOffStream = new();

        // #1177: median left-to-right advance over SAME-LINE adjacent glyphs, so a
        // word gap is judged RELATIVE to the document's own spacing (JoinText's
        // WordGapAdvanceFactor rule). An absolute font-size fraction misfires on
        // uniformly loose spacing (a per-glyph-Tm fixture at 7pt pitch reads every
        // narrow glyph's trailing gap as a space); the relative rule does not.
        private readonly double _medianAdvance;

        public PageLines(IReadOnlyList<Letter> letters)
        {
            // #1047: the one overprint rule page text and words read too. A view
            // only: every original stamp of a matched letter is removed.
            (View, SpanStart, SpanEnd) = OverprintedGlyphs.Collapse(letters);
            StreamOrder = Enumerable.Range(0, View.Count).ToList();
            _dirAt = DirectionsOf(View);
            _rectAt = new PdfRectangle[View.Count];
            for (var v = 0; v < View.Count; v++)
                _rectAt[v] = FrameOf(View[v]);

            var advances = new List<double>();
            for (var k = 1; k < View.Count; k++)
            {
                if (string.IsNullOrWhiteSpace(View[k - 1].Value) || string.IsNullOrWhiteSpace(View[k].Value))
                    continue;
                if (!SameLineAt(k - 1, k)) continue;
                var adv = _rectAt[k].Left - _rectAt[k - 1].Left;
                if (adv > 0) advances.Add(adv);
            }
            _medianAdvance = MedianAdvance(advances);

            LinkWraps(letters);
        }

        /// <summary>
        /// #2011: per letter, a number shared by the letters written in one
        /// direction: 0 upright, 1 vertical writing, and from 2 one per direction
        /// a matrix turns text to, as <see cref="TextSelectionEngine.DirectionChanges"/>
        /// tells directions apart. Bucketed by angle, so a page of text on a
        /// curve (a direction per glyph) costs one lookup per glyph, not one per
        /// direction seen.
        /// </summary>
        private static int[] DirectionsOf(List<Letter> view)
        {
            const double tolerance = TextSelectionEngine.SameDirectionTolerance;
            var buckets = (long)Math.Ceiling(2 * Math.PI / tolerance);
            var first = new List<Letter>();
            var byBucket = new Dictionary<long, List<int>>();
            var directions = new int[view.Count];
            for (var v = 0; v < view.Count; v++)
            {
                var letter = view[v];
                if (letter.IsVerticalWriting) { directions[v] = 1; continue; }
                if (!TextSelectionEngine.IsTurned(letter)) continue;

                var angle = letter.BaselineAngle % (2 * Math.PI);
                if (angle < 0) angle += 2 * Math.PI;
                var bucket = (long)Math.Floor(angle / tolerance) % buckets;
                var found = -1;
                // Two directions within the tolerance are at most one bucket apart.
                for (var d = -1; d <= 1 && found < 0; d++)
                    if (byBucket.TryGetValue((bucket + d + buckets) % buckets, out var near))
                        foreach (var g in near)
                            if (!TextSelectionEngine.DirectionChanges(first[g], letter)) { found = g; break; }
                if (found < 0)
                {
                    found = first.Count;
                    first.Add(letter);
                    if (!byBucket.TryGetValue(bucket, out var list)) byBucket[bucket] = list = new List<int>();
                    list.Add(found);
                }
                directions[v] = 2 + found;
            }
            return directions;
        }

        /// <summary>The glyph box in its line's frame, x along the line and y up
        /// the glyph: the frame Find and selection read (#2011).</summary>
        private static PdfRectangle FrameOf(Letter letter) => TextSelectionEngine.Frame(letter).Normalize();

        /// <summary>A line of the stream: view letters <see cref="Start"/> to
        /// <see cref="End"/> (trailing blanks included), <see cref="First"/> and
        /// <see cref="Last"/> its first and last glyph that is not blank, and its
        /// extent along the line. <see cref="Rtl"/>: it runs from right to left.</summary>
        private readonly record struct Line(int Start, int End, int First, int Last, double Left, double Right, bool Rtl)
        {
            /// <summary>The edge the line starts at.</summary>
            public double Head => Rtl ? Right : Left;

            /// <summary>Whether this line ends farther along the way both run.</summary>
            public bool EndsBeyond(Line other) => Rtl && other.Rtl ? Left < other.Left : Right > other.Right;
        }

        /// <summary>
        /// Link each line to the line it wraps onto (#1791, #1883).
        /// </summary>
        /// <remarks>
        /// <para>A line is a stream run of glyphs next to each other on one line.
        /// A run that jumps along its line is a line of its own only where it heads
        /// a column: a line start aligned with it one line above or below. So a
        /// column drawn row by row splits off its neighbour, and a wide justified
        /// gap does not split a line.</para>
        /// <para>A line wraps onto a line below that starts wholly left of where it
        /// ends (<see cref="IsLineWrapAt"/>) and shares its extent: the nearest such,
        /// and of those the best aligned with its start, the stream's next line
        /// on a tie. A line in the other column never shares the extent, so it is
        /// never the wrap. At most one line wraps onto each: the nearest, then the
        /// one ending farther along its row, so the text after a superscript
        /// footnote mark wraps, not the text before it.</para>
        /// <para>#2608: a line of Hebrew or Arabic ends at its left and goes on at
        /// the right of the line below, so between two such lines left and right
        /// change places.</para>
        /// </remarks>
        private void LinkWraps(IReadOnlyList<Letter> letters)
        {
            var runs = new List<Line>();
            var jumped = new List<bool>();
            int start = 0, first = -1, last = -1;
            var jump = false;
            for (var v = 0; v < View.Count; v++)
            {
                if (string.IsNullOrWhiteSpace(View[v].Value)) continue;
                if (last < 0) first = v;
                else if (!SameLineAt(last, v) || !Adjacent(View[last], View[v]))
                {
                    runs.Add(LineOf(start, v - 1, first, last));
                    jumped.Add(jump);
                    jump = SameLineAt(last, v);
                    start = first = v;
                }
                last = v;
            }
            if (last < 0) return;
            runs.Add(LineOf(start, View.Count - 1, first, last));
            jumped.Add(jump);

            var runHeads = new Heads(this, runs);
            bool HeadsAColumn(int r)
            {
                var head = runs[r].First;
                return runHeads.Near(head, above: true).Concat(runHeads.Near(head, above: false)).Any(q =>
                {
                    var other = runs[q].First;
                    var size = Math.Max(SizeAt(head), SizeAt(other));
                    return Math.Abs(CentreAt(other) - CentreAt(head)) > 0.5 * size
                        && Math.Abs(runs[q].Head - runs[r].Head) <= size;
                });
            }
            var lines = new List<Line>(runs.Count);
            var gaps = new List<(int Line, int End)>();
            for (var r = 0; r < runs.Count; r++)
            {
                if (jumped[r] && lines.Count > 0 && !HeadsAColumn(r))
                {
                    gaps.Add((lines.Count - 1, runs[r].Start - 1));
                    lines[^1] = LineOf(lines[^1].Start, runs[r].End, lines[^1].First, runs[r].Last);
                }
                else
                    lines.Add(runs[r]);
            }

            var heads = new Heads(this, lines);
            var wrapsOnto = new Dictionary<int, (int From, double Drop)>();
            for (var s = 0; s < lines.Count; s++)
            {
                var end = lines[s].Last;
                var candidates = new List<(int To, double Drop, double Shift)>();
                foreach (var t in heads.Near(end, above: false))
                {
                    var next = lines[t].First;
                    if (t == s || !IsLineWrapAt(end, next, lines[s].Rtl && lines[t].Rtl)
                        || lines[t].Right <= lines[s].Left || lines[t].Left >= lines[s].Right)
                        continue;
                    candidates.Add((t, CentreAt(end) - CentreAt(next), Math.Abs(lines[t].Head - lines[s].Head)));
                }
                if (candidates.Count == 0) continue;

                var tolerance = 0.5 * SizeAt(end);
                var nearest = candidates.Min(c => c.Drop);
                var row = candidates.Where(c => c.Drop <= nearest + tolerance).OrderBy(c => c.Shift).ToList();
                var streamNext = row.FindIndex(c => c.To == s + 1 && c.Shift <= row[0].Shift + tolerance);
                var best = row[Math.Max(streamNext, 0)];
                // Two lines above one: the nearer, and on one row the one that
                // ends farther along it (text after a superscript, not before).
                if (!wrapsOnto.TryGetValue(best.To, out var held)
                    || best.Drop < held.Drop - tolerance
                    || (best.Drop <= held.Drop + tolerance && lines[s].EndsBeyond(lines[held.From])))
                    wrapsOnto[best.To] = (s, best.Drop);
            }

            var successor = Enumerable.Repeat(-1, lines.Count).ToArray();
            foreach (var (to, (from, _)) in wrapsOnto)
            {
                var id = _wrapOffStream.Count;
                _wrapOffStream.Add(to != from + 1);
                for (var i = SpanStart[lines[from].Last]; i <= SpanEnd[lines[from].Last]; i++) _wrapFrom[letters[i]] = id;
                for (var i = SpanStart[lines[to].First]; i <= SpanEnd[lines[to].First]; i++) _wrapTo[letters[i]] = id;
                successor[from] = to;
            }

            _lines = lines;
            _successor = successor;

            // Each block, line after line, from its first line (one nothing
            // wraps onto). A wrap always goes down its line, so this ends.
            for (var s = 0; s < lines.Count; s++)
            {
                if (successor[s] < 0 || wrapsOnto.ContainsKey(s)) continue;
                var block = new List<int>();
                var offStream = false;
                for (var l = s; l >= 0; l = successor[l])
                {
                    for (var v = lines[l].Start; v <= lines[l].End; v++) block.Add(v);
                    offStream |= successor[l] >= 0 && successor[l] != l + 1;
                }
                if (offStream) OffStreamBlocks.Add(block);
            }
            foreach (var (line, end) in gaps)
                if (successor[line] >= 0) GapWraps.Add(new GapWrap(
                    line, lines[line].Start, end, lines[successor[line]].First - lines[successor[line]].Start));
        }

        private Line LineOf(int start, int end, int first, int last)
        {
            var (left, right, hasRtl) = (double.MaxValue, double.MinValue, false);
            for (var v = first; v <= last; v++)
            {
                if (string.IsNullOrWhiteSpace(View[v].Value)) continue;
                left = Math.Min(left, _rectAt[v].Left);
                right = Math.Max(right, _rectAt[v].Right);
                hasRtl = hasRtl || BidiReorderer.ContainsStrongRtl(View[v].Value);
            }
            var rtl = hasRtl && _rectAt[first].Left >= _rectAt[last].Left;
            return new Line(start, end, first, last, rtl ? left : _rectAt[first].Left, right, rtl);
        }

        /// <summary>The first glyphs of a page's lines, by direction and height, to find
        /// the lines within wrapping distance of a glyph.</summary>
        private sealed class Heads
        {
            private readonly PageLines _page;
            private readonly Dictionary<int, List<(double Centre, int Line)>> _byDirection = new();
            private readonly double _reach;

            public Heads(PageLines page, List<Line> lines)
            {
                _page = page;
                for (var l = 0; l < lines.Count; l++)
                {
                    var head = lines[l].First;
                    if (!_byDirection.TryGetValue(page._dirAt[head], out var list))
                        _byDirection[page._dirAt[head]] = list = new List<(double, int)>();
                    list.Add((page.CentreAt(head), l));
                    _reach = Math.Max(_reach, 2.5 * page.SizeAt(head));
                }
                foreach (var list in _byDirection.Values) list.Sort();
            }

            /// <summary>Lines whose first glyph lies above (or below) view letter
            /// <paramref name="glyph"/>, within the farthest a line can wrap.</summary>
            public IEnumerable<int> Near(int glyph, bool above)
            {
                if (!_byDirection.TryGetValue(_page._dirAt[glyph], out var list)) yield break;
                var centre = _page.CentreAt(glyph);
                var (lo, hi) = above ? (centre, centre + _reach) : (centre - _reach, centre);
                var i = list.BinarySearch((lo, int.MinValue));
                for (i = i < 0 ? ~i : i; i < list.Count && list[i].Centre <= hi; i++)
                    yield return list[i].Line;
            }
        }

        /// <summary>Whether <paramref name="next"/> is the first glyph of the line the
        /// line ending in <paramref name="last"/> wraps onto.</summary>
        public bool IsWrap(Letter last, Letter next) =>
            _wrapFrom.TryGetValue(last, out var from) && _wrapTo.TryGetValue(next, out var to) && from == to;

        /// <summary>Whether <paramref name="blank"/>, read after a line that wraps, is not on that line.</summary>
        public bool IsBlankOfNextLine(Letter last, Letter blank) => _wrapFrom.ContainsKey(last) && !SameLine(last, blank);

        /// <summary>Whether a match crosses a wrap between lines the stream does not draw one after the other.</summary>
        public bool CrossesOffStreamWrap(IReadOnlyList<Letter> match)
        {
            Letter? last = null;
            foreach (var letter in match)
            {
                if (string.IsNullOrWhiteSpace(letter.Value)) continue;
                if (last != null && _wrapFrom.TryGetValue(last, out var from)
                    && _wrapTo.TryGetValue(letter, out var to) && from == to && _wrapOffStream[from])
                    return true;
                last = letter;
            }
            return false;
        }

        private double CentreAt(int v) => (_rectAt[v].Bottom + _rectAt[v].Top) / 2;

        /// <summary>The size a wrap is measured in: the larger of the font size and the glyph
        /// height, because a unit font scaled by <c>Tm</c> reports a size of 1.</summary>
        private double SizeAt(int v) => Math.Max(View[v].FontSize, _rectAt[v].Height);

        /// <summary>Do the two glyphs sit on one line: one direction, centres within half a font size.</summary>
#pragma warning disable CA1822 // #2363: called through an instance of this private type
        public bool SameLine(Letter a, Letter b) =>
#pragma warning restore CA1822
            !TextSelectionEngine.WritingModeChanges(a, b)
            && OneLine(FrameOf(a), FrameOf(b), Math.Max(a.FontSize, b.FontSize));

        /// <summary><see cref="SameLine"/> for two view letters.</summary>
        public bool SameLineAt(int a, int b) =>
            _dirAt[a] == _dirAt[b] && OneLine(_rectAt[a], _rectAt[b], Math.Max(View[a].FontSize, View[b].FontSize));

        private static bool OneLine(PdfRectangle a, PdfRectangle b, double fontSize) =>
            !(Math.Abs((a.Bottom + a.Top) / 2 - (b.Bottom + b.Top) / 2) > 0.5 * fontSize);

        /// <summary>
        /// #1791: whether view letter <paramref name="next"/> could start the line
        /// after the one view letter <paramref name="last"/> ends, in the same block.
        /// </summary>
        /// <remarks>
        /// The next line of a block starts back at its left edge, one line pitch
        /// down: its first glyph lies wholly left of the previous line's last glyph,
        /// and no more than 2.5 sizes lower (double spacing). A continuation that
        /// jumps up (the next column), to the right (another column or cell) or
        /// straight down (a glyph stacked under the last in upright text) is not a
        /// wrap. Left and down are the line's own (#1882). Between two lines that run
        /// from right to left it is the right edge the next one starts back at (#2608).
        /// </remarks>
        private bool IsLineWrapAt(int last, int next, bool rtl)
        {
            if (_dirAt[last] != _dirAt[next]) return false;
            var size = Math.Max(SizeAt(last), SizeAt(next));
            var drop = CentreAt(last) - CentreAt(next);
            return drop > 0.5 * size && drop <= 2.5 * size
                && (rtl ? _rectAt[next].Left >= _rectAt[last].Right : _rectAt[next].Right <= _rectAt[last].Left);
        }

        /// <summary>
        /// #1177: a word gap between two SAME-LINE glyphs, along their line (#1882)
        /// — the boundary JoinText inserts a space at (§ ~0.25em, matching poppler).
        /// Neither glyph is already whitespace (a real space glyph separates on its
        /// own). A line change is NOT a word gap: a wrap is <see cref="IsWrap"/>'s (#1791).
        /// Both are view letters.
        /// </summary>
        public bool IsInferredWordGapAt(int previous, int current)
        {
            var (prev, cur) = (View[previous], View[current]);
            var medianAdvance = _medianAdvance;
            if (string.IsNullOrWhiteSpace(prev.Value) || string.IsNullOrWhiteSpace(cur.Value))
                return false;
            var fontSize = Math.Max(prev.FontSize, cur.FontSize);
            if (fontSize <= 0) return false;
            // Same line only — a line change is not a word gap.
            if (!SameLineAt(previous, current)) return false;
            var a = _rectAt[previous];
            var b = _rectAt[current];
            // Must be a real forward gap (overlapping/overprinted stamps are never a gap).
            if (b.Left <= a.Right) return false;
            // A font's glyph bounds do not tile perfectly: normal adjacent glyphs
            // can have a sub-point gap (canvas.pdf's "e" → "s" is 0.1pt).  The
            // left-to-left advance is naturally wider after a wide glyph, so it
            // cannot by itself prove a word boundary.  Require meaningful blank
            // space between the painted bounds before applying the relative
            // advance rule (#1198).
            // FontSize is not a dependable scale here: a text matrix can make it
            // report 1 while the painted glyph is several points wide. Require a
            // gap that is material relative to the preceding painted glyph too.
            // This preserves a word split across text operators with a small
            // positioning adjustment (freeculture.pdf's visible "th" + "at")
            // without allowing a genuine word-sized gap to concatenate words.
            var minimumBlank = Math.Max(0.25 * fontSize, 0.5 * Math.Abs(a.Width));
            if (b.Left - a.Right <= minimumBlank) return false;
            // Relative to the line's own advance. Keep this aligned with
            // JoinText's WordGapAdvanceFactor (1.5): the source can split one
            // visible word across text-showing operators and apply a modest
            // positioning adjustment at that split (freeculture.pdf's "th" +
            // "at"). A lower threshold invents a space there, so a term that
            // mutool correctly reads as "that" becomes unmatchable (#1198).
            // fall back to a font-size fraction only when no median is available.
            var advance = b.Left - a.Left;
            return medianAdvance > 0
                ? advance > medianAdvance * 1.5
                : b.Left - a.Right > 0.25 * fontSize;
        }

        /// <summary>
        /// #2607: the same bar in a line that runs right to left, where the next letter lies
        /// to the left. The other two rules look to the right and never see such a gap.
        /// </summary>
#pragma warning disable CA1822 // called through an instance of this private type, like its siblings
        public bool IsRightToLeftWordGap(IReadOnlyList<Letter> letters, int k)
#pragma warning restore CA1822
        {
            var (prev, cur) = (letters[k - 1], letters[k]);
            if (string.IsNullOrWhiteSpace(prev.Value) || string.IsNullOrWhiteSpace(cur.Value)) return false;
            var size = Math.Max(Math.Max(prev.FontSize, FrameOf(prev).Height), Math.Max(cur.FontSize, FrameOf(cur).Height));
            return TextSelectionEngine.RightToLeftGap(letters, k) > TextSelectionEngine.LooseWordGapEm * size;
        }

        /// <summary>
        /// #2242: <see cref="TextSelectionEngine.IsLooseWordGap"/> between two same-line,
        /// non-blank view letters. pdfTeX's kerned word space falls under
        /// <see cref="IsInferredWordGapAt"/>'s bar, which also rises to half the
        /// previous glyph's width after a capital. Only the term-with-a-space pass
        /// (<see cref="MatchesOn"/>) reads it, so it can add a match and never take one.
        /// </summary>
        public bool IsLooseWordGapAt(int previous, int current)
        {
            if (string.IsNullOrWhiteSpace(View[previous].Value) || string.IsNullOrWhiteSpace(View[current].Value))
                return false;
            if (!SameLineAt(previous, current)) return false;
            return TextSelectionEngine.IsLooseWordGap(
                _rectAt[previous], _rectAt[current], Math.Max(SizeAt(previous), SizeAt(current)));
        }
    }

    private static double MedianAdvance(List<double> advances)
    {
        if (advances.Count == 0) return 0;
        advances.Sort();
        return advances[advances.Count / 2];
    }

    /// <summary>
    /// Reject text created only by concatenating distant reading-order runs.
    /// Reconstruction can reorder runs in the extracted sequence, and an
    /// iterative redaction pass must not combine "You" in one column with an
    /// unrelated "r" on another line into a synthetic "your" (#942).
    /// Consecutive glyphs must be adjacent, or a line wrap
    /// (<see cref="PageLines.IsWrap"/>, #1791): a phrase continues on the next line.
    /// Whitespace between them may also jump along the line (a justified gap),
    /// but not onto another line: a space glyph left at the foot of a column
    /// does not join the next column's head, exactly as when there is none (#1884).
    /// </summary>
    private static bool IsSpatiallyCoherent(PageLines lines, IReadOnlyList<Letter> letters)
    {
        Letter? last = null;
        var blank = false;
        foreach (var letter in letters)
        {
            if (string.IsNullOrWhiteSpace(letter.Value))
            {
                blank = last != null;
                continue;
            }
            if (last != null && !Adjacent(last, letter) && !lines.IsWrap(last, letter)
                && !(blank && lines.SameLine(last, letter)))
                return false;
            last = letter;
            blank = false;
        }

        return true;
    }

    /// <summary>Whether two glyphs lie within two glyph sizes of each other.</summary>
    private static bool Adjacent(Letter first, Letter second)
    {
        var a = first.GlyphRectangle.Normalize();
        var b = second.GlyphRectangle.Normalize();
        var dx = Math.Max(0, Math.Max(a.Left - b.Right, b.Left - a.Right));
        var dy = Math.Max(0, Math.Max(a.Bottom - b.Top, b.Bottom - a.Top));
        var scale = Math.Max(1, Math.Max(
            Math.Max(a.Width, a.Height),
            Math.Max(b.Width, b.Height)));
        return Math.Sqrt(dx * dx + dy * dy) <= scale * 2;
    }

    /// <summary>
    /// #1791: a match split into its lines, so each gets its own removal box.
    /// One box around a match on two lines covers everything between them,
    /// which is #942. A line ends where the line model says the match wraps
    /// (#2011), or where the next glyph is not adjacent: two vertical columns
    /// a column pitch apart are adjacent glyph to glyph, and one box across
    /// both took the glyph after the term. #2608: a blank of the next line can
    /// lie right under the last glyph of this one, at the far end of a
    /// right-to-left line, and one box around both took the words beside it. A run of whitespace alone is
    /// dropped: there is nothing in it to remove.
    /// </summary>
    private static List<List<Letter>> LinesOf(IReadOnlyList<Letter> match, PageLines lines)
    {
        var result = new List<List<Letter>>();
        var run = new List<Letter>();
        Letter? ink = null;
        foreach (var letter in match)
        {
            var blank = string.IsNullOrWhiteSpace(letter.Value);
            if (run.Count > 0 && (!Adjacent(run[^1], letter) || (ink != null && (blank ? lines.IsBlankOfNextLine(ink, letter) : lines.IsWrap(ink, letter)))))
            {
                if (run.Exists(l => !string.IsNullOrWhiteSpace(l.Value))) result.Add(run);
                run = new List<Letter>();
            }
            run.Add(letter);
            if (!blank) ink = letter;
        }
        if (run.Exists(l => !string.IsNullOrWhiteSpace(l.Value))) result.Add(run);
        return result;
    }
}
