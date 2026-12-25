using System.Collections.Generic;
using System.Linq;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>
/// Public entry point for glyph-level redaction on a <see cref="PdfPage"/>.
/// Removes the characters whose glyph bounding boxes fall inside the given
/// area from the page's content stream — text-extraction tools reading the
/// resulting PDF will see no trace of the removed glyphs.
/// </summary>
/// <summary>How many images a redaction pass region-edited vs dropped wholesale
/// (#1187 surfacing of #1195). A wholesale drop on a term redaction is
/// destructive collateral the report must not hide.</summary>
/// <param name="TouchedOriginals">Every image stream the pass region-edited or
/// dropped (#1493), so <c>RedactText</c> can report the pages that still draw
/// the unredacted original. Null when there were none.</param>
/// <param name="UnscrubbedSharedMarkedContentCarriers">
/// #1599: every NAMED marked-content property list (<c>/Span /P1 BDC</c>) this
/// pass could not scrub because a span that SURVIVES this redaction still
/// references it — the over-removal hazard the shared-dictionary check exists
/// to avoid. Null when there were none. Reported rather than silently left
/// behind (CLAUDE.md rule 6: a carrier the engine refuses to touch is
/// reported, never silently skipped).
/// </param>
/// <param name="DecorationsRemoved">#1753: underlines, boxes and highlights
/// (drawn or annotated) removed because they were sized to a redacted word.</param>
internal readonly record struct ImageRedactionCounts(
    int RegionEdited,
    int RemovedWhole,
    IReadOnlyList<Excise.Core.Primitives.PdfStream>? TouchedOriginals = null,
    IReadOnlyList<string>? UnscrubbedSharedMarkedContentCarriers = null,
    int DecorationsRemoved = 0)
{
    public static ImageRedactionCounts operator +(ImageRedactionCounts a, ImageRedactionCounts b)
        => new(a.RegionEdited + b.RegionEdited, a.RemovedWhole + b.RemovedWhole,
            Concat(a.TouchedOriginals, b.TouchedOriginals),
            ConcatNames(a.UnscrubbedSharedMarkedContentCarriers, b.UnscrubbedSharedMarkedContentCarriers),
            a.DecorationsRemoved + b.DecorationsRemoved);

    private static IReadOnlyList<Excise.Core.Primitives.PdfStream>? Concat(
        IReadOnlyList<Excise.Core.Primitives.PdfStream>? a,
        IReadOnlyList<Excise.Core.Primitives.PdfStream>? b)
    {
        if (a is not { Count: > 0 }) return b;
        if (b is not { Count: > 0 }) return a;
        var all = new List<Excise.Core.Primitives.PdfStream>(a.Count + b.Count);
        all.AddRange(a);
        all.AddRange(b);
        return all;
    }

    private static IReadOnlyList<string>? ConcatNames(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
    {
        if (a is not { Count: > 0 }) return b;
        if (b is not { Count: > 0 }) return a;
        var all = new HashSet<string>(a, System.StringComparer.Ordinal);
        all.UnionWith(b);
        return all.ToList();
    }
}

public static class PdfPageRedactionExtensions
{
    /// <param name="page">The page to mutate.</param>
    /// <param name="area">Area in content-stream coordinates. For rotated
    /// pages, callers should pre-transform visual coordinates into
    /// content-stream space before invoking.</param>
    /// <param name="options">How glyphs count as inside the area
    /// (<see cref="RedactionOptions.Strategy"/>, default the most conservative
    /// any-overlap, appropriate for privacy work where a partial hit still leaks
    /// information) and whether the positionless document-level text carriers —
    /// <c>/Info</c> and the XMP <c>/Metadata</c> packet — are stripped
    /// (<see cref="RedactionOptions.ScrubDocumentCarriers"/>, on by default, #897).
    /// See the remarks for why this is a WHOLESALE strip and not the term-based
    /// scrub <see cref="PdfDocumentRedactionExtensions.RedactText"/> uses, and for
    /// the one thing the strip puts back (a PDF/A file's <c>pdfaid</c>
    /// identification, #1507).</param>
    /// <remarks>
    /// Side-effect: the page's <c>/Contents</c> stream is rewritten.
    /// Subsequent calls to <see cref="PdfPage.Letters"/> will re-extract
    /// against the new content. Call <see cref="PdfDocument.Save(string)"/>
    /// on the owning document to persist.
    ///
    /// <para>
    /// Second side-effect, deliberate and on by default: the owning DOCUMENT's
    /// <c>/Info</c> keys and XMP packet are removed. A page-scoped call with a
    /// document-scoped effect deserves the explanation:
    /// </para>
    /// <para>
    /// <b>Why the asymmetry with RedactText.</b> <c>RedactText</c> scrubs
    /// carriers BY TERM because it has one — the caller typed it. An area
    /// redaction has only a rectangle. Deriving terms from the glyphs inside it
    /// and substring-deleting those from every metadata value actively damages
    /// the document: a box over one ordinary sentence yields terms like
    /// <c>you got time file</c>, which turn <c>Younger</c> into <c>Ynger</c> and
    /// <c>profile</c> into <c>pro</c>. So: <b>RedactText scrubs by term because
    /// it has one; RedactArea strips wholesale because it does not.</b> You
    /// cannot name what was in the box, so remove the carriers rather than
    /// guess at their contents (#897).
    /// </para>
    /// <para>
    /// <b>The one exception, and why it is not a hole (#1507).</b> If the
    /// document identifies itself as PDF/A, the XMP packet is still removed —
    /// every schema in it, including the ones excise has never heard of — and an
    /// identification-only packet is written in its place, carrying at most
    /// <c>pdfaid:part</c>, <c>pdfaid:conformance</c> and <c>pdfaid:rev</c>. Those
    /// three are validated against a closed set of tokens before they are
    /// re-emitted, so no text from the old packet can ride back into the
    /// document. Without this, area redaction could never produce a PDF/A file:
    /// PDF/A requires the <c>/Metadata</c> stream to be there and to carry the
    /// identification, so every archival document came out of a click-to-redact
    /// no longer conforming — silently, with nothing in the file to say so.
    /// The asymmetry worth stating plainly: with no term, the strip buys
    /// security against a carrier whose contents excise cannot name, while the
    /// identification it also deleted is not a carrier at all — a part number
    /// and a letter cannot hold a redacted name.
    /// See <c>PdfDocument.ScrubMetadataPreservingPdfAIdentity</c>.
    /// </para>
    /// <para>
    /// <b>Not covered here.</b> Outline (bookmark) titles are left alone —
    /// wholesale-destroying a document's navigation because one box was drawn
    /// on one page is disproportionate, and no positional rule is honest (a
    /// bookmark naming the redacted text can point at any page). Stated as a
    /// known gap in #897 rather than half-solved. Annotations ARE handled, but
    /// positionally, by <c>InteractiveRedactionScrubber</c> — which reaches
    /// only annotations on THIS page overlapping THIS box.
    /// </para>
    /// <para>
    /// <b>Embedded files are removed too</b>, every one of them (#1572, the
    /// 2026-09-17 decision that redacted output carries no attachments). An
    /// area has no term to test an attachment against, so removal is the only
    /// safe default. <see cref="RedactionOptions.KeepAttachments"/> keeps them;
    /// the caller's safety report (<see cref="RedactedCopySafetyPolicy"/>)
    /// then lists each kept file as not checked unless it has a term to check
    /// it with. A PDF portfolio is refused rather than stripped
    /// (<see cref="PdfPortfolioRedactionException"/>), before anything is
    /// changed.
    /// </para>
    /// <para>
    /// <b>XFA.</b> A document with an XFA form loses the whole XFA packet
    /// (#1547, #1574): its datasets restate the field values and a viewer
    /// merges them back. The AcroForm fields stay.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Redact <paramref name="area"/> under a unified <see cref="RedactionOptions"/>
    /// surface (#1187). Area redaction has no term, case or hidden-layer concept,
    /// so those fields are RedactText-only. The covering box is the area itself,
    /// drawn under RedactText's rule (#1834): <see cref="RedactionOptions.DrawBox"/>
    /// in <see cref="RedactionOptions.BoxColor"/>, and none when
    /// <see cref="RedactionOptions.Width"/> closes the gap, except FixedMarker.
    /// </summary>
    public static void RedactArea(this PdfPage page, PdfRectangle area, RedactionOptions options)
        => page.RedactAreaWithReport(area, options);

    /// <summary>
    /// <see cref="RedactArea(PdfPage, PdfRectangle, RedactionOptions)"/>, and
    /// tell the caller what the output profile removed (#1586).
    /// </summary>
    /// <remarks>
    /// <para><b>Why this exists.</b> The area path had no return channel at
    /// all, so the profile removals — every script, the metadata packet, a
    /// hidden layer — happened with nothing able to say so. A front end that
    /// cannot report a removal it made on the user's behalf is the same shape
    /// as a carrier that silently keeps a term.</para>
    /// <para>⚠️ <b>The report is not a match report.</b> Area redaction has no
    /// term, so <see cref="RedactionReport.Term"/> is empty and
    /// <see cref="RedactionReport.Pages"/>, <see cref="RedactionReport.MatchesLocated"/>
    /// and <see cref="RedactionReport.VerifiedRemovals"/> are all zero. Those
    /// zeros mean "not applicable", not "nothing was redacted" — the geometry
    /// the caller asked for was rewritten regardless. Read
    /// <see cref="RedactionReport.Removals"/> and
    /// <see cref="RedactionReport.Carriers"/>.</para>
    /// <para><b>Fonts (#2066).</b> The characters this call stopped drawing
    /// everywhere in the document leave the embedded fonts, as with
    /// <c>RedactText</c> (#1920); a font that cannot be edited is a refused
    /// carrier. Each call walks the document twice for that: a caller applying
    /// many areas at once uses <see cref="AreaRedactionBatch"/>, which walks
    /// it twice in all.</para>
    /// </remarks>
    public static RedactionReport RedactAreaWithReport(
        this PdfPage page, PdfRectangle area, RedactionOptions options)
        => page.RedactAreasWithReport(new[] { area }, options);

    internal static RedactionReport RedactAreaWithReport(
        this PdfPage page, PdfRectangle area, RedactionOptions options, bool listUnexamined)
        => page.RedactAreasWithReport(new[] { area }, options, listUnexamined);

    /// <summary>
    /// Core single-area redaction. <paramref name="area"/> drives the text /
    /// carrier / glyph passes; <paramref name="imageArea"/> drives the image
    /// pass (#1195). They differ only when the caller has a thin glyph-match
    /// centreline for text but the full glyph bbox for images — see
    /// <c>RedactText</c>. Public <see cref="RedactArea"/> passes the same rect
    /// for both.
    /// </summary>
    internal static ImageRedactionCounts RedactAreaInternal(
        this PdfPage page,
        GlyphArea glyphArea,
        PdfRectangle imageArea,
        GlyphRemovalStrategy strategy,
        bool scrubDocumentCarriers,
        WidthPolicy width,
        bool removeAttachments,
        bool markerIsArea = false,
        bool removeWordDecorations = false,
        System.Collections.Generic.IReadOnlyList<PdfRectangle>? textRunAreas = null,
        System.Collections.Generic.IDictionary<int, (double Dx, double Dy)>? markerShifts = null)
    {
        ArgumentNullException.ThrowIfNull(page);

        var area = glyphArea.Box.Normalize();
        imageArea = imageArea.Normalize();

        // #1572: refuse a portfolio BEFORE anything changes.
        if (removeAttachments)
            Excise.Core.Document.PdfAttachmentGraph.ThrowIfPortfolio(page.Document);

        // #1547/#1574: an XFA packet restates the form's values — every page
        // of a form excise laid out, and every field of a static form — and
        // XFA viewers put them back on the page. Redacting the page while that
        // packet survives would be undone by the next viewer, so it goes
        // whatever the carrier scope. #2037 (decision 17): first, the AcroForm
        // widgets excise generated for the form are stamped into their pages
        // (every page, not only this one) and removed. That must precede every
        // read of this page's content below: the stamped value is then
        // ordinary page content the glyph pass removes, and no hidden or
        // duplicate widget elsewhere keeps a copy of it. The rows go on the
        // redaction ledger; RedactAreasWithReport reports them.
        var originals = RetainedOriginals.XfaPackets(page.Document);   // #2656
        Excise.Core.Xfa.PdfXfaLayout.RemoveXfaFormForRedaction(page.Document);

        // #1572: an area has no term to test an attachment with, so every
        // attachment goes (idempotent across the areas of one redaction).
        if (removeAttachments)
            RemoveAttachmentsForRedaction(page.Document);

        // Positionless document-level carriers (#897). Idempotent — RedactAreas
        // applies it once per rectangle — because the underlying operations are
        // removals of keys that may already be absent, and the #1507 PDF/A
        // identification is re-read from the packet this call itself wrote.
        //
        // Runs BEFORE the scrubbers below on purpose: #1499's per-widget
        // appearance decision reads PdfDocument.TargetsPdfA, which is answered
        // from the XMP this strip rewrites.
        if (scrubDocumentCarriers)
            page.Document.ScrubMetadataPreservingPdfAIdentity(scrubAttachments: false);
        InteractiveRedactionScrubber.ScrubArea(page, area);

        // Structure-tree carriers (#636). Must run BEFORE the content stream is
        // rewritten: it reads the page's original operators and letters to learn
        // which /MCID spans the area covers and which words are about to vanish.
        // A tagged PDF restates the same text in /ActualText, /Alt and /E, and
        // those survive glyph removal untouched — leaving a document whose
        // glyphs are gone, whose text extraction reports clean, and whose
        // structure tree still spells out the redacted name to Acrobat and to
        // every screen reader.
        StructureTreeRedactionScrubber.ScrubArea(page, area);

        // Tracked spans: untouched operators keep their original bytes when the
        // rewritten stream is written back (#1093).
        var content = page.GetContentStream(trackSourceSpans: true);

        // Short-circuit on empty pages — no ops means no work, and building
        // an empty content stream would overwrite any (legal-but-empty)
        // stream that was there.
        if (content.Operators.Count == 0) return new ImageRedactionCounts(0, 0, originals);

        // Pass 0: flatten Form XObjects overlapping the area (#355). Form
        // content streams are invisible to the text/image passes below, so a
        // form drawing over the redaction area would only be covered, not
        // removed. Inlining the form into the page stream — and re-extracting
        // letters from it — is what lets the glyph pass find and delete that
        // text. Idempotent: a second RedactArea call sees no forms left.
        if (FormXObjectFlattener.FlattenOverlapping(
                page, content.Operators, area, out var flattened, out var inlinedForms, originals))
        {
            page.SetContentStream(new ContentStream(flattened) { SourceBytes = content.SourceBytes, SourceArrayBoundaries = content.SourceArrayBoundaries });
            content = page.GetContentStream(trackSourceSpans: true); // re-parse: bounds + letters now in page space
            // Drop the now-orphaned form objects so the writer can't re-emit
            // their content — flattening alone would leak the redacted text,
            // since the writer serializes every in-use object (no GC).
            FormXObjectFlattener.PruneInlinedForms(page, content.Operators, inlinedForms);
            if (content.Operators.Count == 0) return new ImageRedactionCounts(0, 0, originals);
        }

        // Pass 0.5: inline marked-content carriers (#1182/#1185). /ActualText,
        // /Alt, /E in a content-stream BDC/DP property list survive glyph removal —
        // the structure-tree scrubber reaches only StructElem carriers, not the
        // inline form. Runs BEFORE the glyph pass, on the SAME operator list that
        // still carries the glyph bounding boxes, so a carrier span is matched by
        // the glyphs it ENCLOSES (/ActualText substitutes text that differs from
        // the painted glyphs, so content-matching alone misses it). The dicts are
        // mutated in place and flow through the glyph pass into the written stream.
        MarkedContentCarrierScrubber.Scrub(content.Operators, page, area, out var unscrubbedSharedCarriers);

        IReadOnlyList<ContentOperator> working = content.Operators;

        // Pass 1: text glyph removal (if there's any text on the page).
        var letters = page.Letters;
        // #1905: read before the glyph pass removes them.
        var runs = textRunAreas is { Count: > 0 } ? TextRunsIn(letters, GlyphArea.Of(textRunAreas), strategy) : null;
        GlyphRemover? remover = null;
        if (letters.Count > 0)
        {
            remover = NewGlyphRemover(page, width, markerIsArea);
            working = remover.ProcessOperations(working, letters, new[] { glyphArea with { Box = area } }, strategy);
            RecordWidthNotes(page, remover);
            CopyMarkerShifts(remover, markerShifts);
        }

        // Pass 1.5 (#1753): imageArea is the matched word's full extent; a
        // selection's are the runs it covered (#1905).
        var decorations = runs != null ? RemoveWordDecorations(page, ref working, runs)
            : removeWordDecorations ? RemoveWordDecorations(page, ref working, new[] { imageArea }) : 0;
        // #1906: what is left of the decorations follows the text it was drawn for.
        if (remover?.Ledger is { } ledger)
            working = MovedTextDecorations.Shift(page, working, ledger);

        // Pass 2: image XObject redaction (#279, region-level #1195). Uses
        // imageArea (the full glyph bbox), NOT the possibly-thin glyph-match
        // area, so region blackout covers the term's visible extent.
        var touchedImages = new List<Excise.Core.Primitives.PdfStream>();
        working = ImageRedactor.ProcessOperations(
            working, page, imageArea, strategy, out var imgRemoved, out var imgRegionEdited, touchedImages);
        ImageRedactor.PruneUnusedImageXObjects(page, working);

        page.SetContentStream(new ContentStream(working) { SourceBytes = content.SourceBytes, SourceArrayBoundaries = content.SourceArrayBoundaries });
        if (markerIsArea && remover?.Ledger != null)
            RecordMarkedLettersLeft(page, letters, new[] { glyphArea with { Box = area } }, strategy);
        originals.AddRange(touchedImages);
        return new ImageRedactionCounts(imgRegionEdited, imgRemoved, originals, unscrubbedSharedCarriers, decorations);
    }

    /// <summary>
    /// Redact multiple areas in one glyph-reconstruction pass.
    /// </summary>
    /// <summary>
    /// Redact multiple areas under a unified <see cref="RedactionOptions"/>
    /// surface (#1187). As with <see cref="RedactArea(PdfPage, PdfRectangle, RedactionOptions)"/>,
    /// the term fields do not apply and each area gets its own box.
    /// </summary>
    public static void RedactAreas(
        this PdfPage page,
        System.Collections.Generic.IEnumerable<PdfRectangle> areas,
        RedactionOptions options)
        => page.RedactAreasWithReport(areas, options);

    /// <summary>
    /// <see cref="RedactAreas(PdfPage, System.Collections.Generic.IEnumerable{PdfRectangle}, RedactionOptions)"/>,
    /// and tell the caller what the output profile removed (#1586). See
    /// <see cref="RedactAreaWithReport"/> for what the report's zero counts
    /// mean.
    /// </summary>
    public static RedactionReport RedactAreasWithReport(
        this PdfPage page,
        System.Collections.Generic.IEnumerable<PdfRectangle> areas,
        RedactionOptions options)
        => page.RedactAreasWithReport(areas, options, listUnexamined: true);

    /// <param name="listUnexamined">Whether the report lists what was not searched. The walk reads every content
    /// stream, so a batch, whose safety report lists it once at the end, leaves it out of each mark's.</param>
    internal static RedactionReport RedactAreasWithReport(
        this PdfPage page,
        System.Collections.Generic.IEnumerable<PdfRectangle> areas,
        RedactionOptions options,
        bool listUnexamined)
    {
        ArgumentNullException.ThrowIfNull(areas);
        return page.RedactMarksWithReport(areas.ToList(), [], options, listUnexamined);
    }

    /// <summary>
    /// #1905: <see cref="RedactAreasWithReport"/> for areas that are a text
    /// selection (the GUI's right-click Redact, #1659), not a dragged rectangle.
    /// The selected run on each line is a word span, so the underline, box,
    /// strike-through or highlight sized to it goes, exactly as
    /// <c>RedactText</c> removes one sized to a matched term (#1753). Only that
    /// run: other occurrences of the same text are not touched. Everything else,
    /// the covering box and the width policy included, is the area redaction.
    /// </summary>
    internal static RedactionReport RedactTextRunsWithReport(
        this PdfPage page,
        System.Collections.Generic.IEnumerable<PdfRectangle> areas,
        RedactionOptions options,
        bool listUnexamined = true)
    {
        ArgumentNullException.ThrowIfNull(areas);
        var list = areas.ToList();
        return page.RedactMarksWithReport(list, list, options, listUnexamined);
    }

    /// <summary>
    /// Redact <paramref name="areas"/> in one pass, so what goes is decided from the page as it was marked.
    /// </summary>
    /// <param name="textRuns">Those of the areas that are text selections, see <see cref="RedactTextRunsWithReport"/>.</param>
    internal static RedactionReport RedactMarksWithReport(
        this PdfPage page,
        System.Collections.Generic.IReadOnlyList<PdfRectangle> areas,
        System.Collections.Generic.IReadOnlyList<PdfRectangle> textRuns,
        RedactionOptions options,
        bool listUnexamined)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(options);
        // #2066: what every font draws before anything below removes text (the
        // XFA flatten, the profile, the glyph pass), as RedactText takes it.
        var fontUsageBefore = options.ScrubFontGlyphs ? FontGlyphUsage.Collect(page.Document) : null;
        // #1586: the profile removals go first, for the same reasons as on the
        // RedactText path — hidden optional content the profile deletes is not
        // then walked for glyph removal, and the #1507 metadata strip runs
        // before #1499's per-widget appearance decision reads TargetsPdfA.
        var metadataRow = RedactionFeatureStripper.ApplyMetadataStrip(page.Document, options);
        var list = areas.Select(a => a.Normalize()).ToList();
        var xfaRowsBefore = page.Document.RedactionLedger.XfaRemovals.Count;
        var annotationCutBefore = page.Document.RedactionLedger.AnnotationStructureItemsCut;
        var annotationRefusalsBefore = page.Document.RedactionLedger.AnnotationCutRefusals.Count;
        // Pattern cells, soft-mask groups and Type3 glyph procedures the page
        // draws BEFORE the area is removed: removing a Type3 glyph stops the
        // page drawing its procedure while the font, and the text the
        // procedure draws, stay in the saved file.
        _ = page.Letters;
        var nestedTextCarriers = page.NestedTextCarriers;
        var lettersLeftBefore = page.Document.RedactionLedger.MarkedLettersLeft.Count;
        var markerShifts = new Dictionary<int, (double Dx, double Dy)>();
        var imageCounts = page.RedactAreasInternal(GlyphArea.Of(list), list, options.Strategy,
            options.ScrubDocumentCarriers, options.Width,
            removeAttachments: !options.KeepAttachments,
            markerIsArea: true,
            textRunAreas: textRuns.Select(a => a.Normalize()).ToList(),
            markerShifts: markerShifts);
        var carriers = new System.Collections.Generic.List<CarrierResult>();
        carriers.AddRange(page.Document.RedactionLedger.MarkedLettersLeft.Skip(lettersLeftBefore)
            .Select(left => new CarrierResult("marked text", false, left)));
        // #2037: what this call's XFA pass did (decision 17's flatten, decision 5's removal), as
        // RedactText reports it; a library caller has no other way to learn of it.
        foreach (var xfaRow in page.Document.RedactionLedger.XfaRemovals.Skip(xfaRowsBefore))
            carriers.Add(new CarrierResult(xfaRow, true, null));
        var removals = RedactionFeatureStripper.Apply(page.Document, options, carriers).ToList();
        if (RedactionFeatureStripper.RemoveVoidedSignatures(page.Document, options, carriers) is { } signatures)
            removals.Add(signatures);
        // #2045: the area's own annotation removal cut the structure tree's /OBJR too.
        PdfDocumentRedactionExtensions.AddAnnotationCutRows(
            page.Document, annotationCutBefore, annotationRefusalsBefore, removals, carriers);
        // #1834: RedactText's box rule. A closed gap reflows the rest of the
        // line into the area, so only FixedMarker still draws there.
        // With several areas on a line, a box follows the room kept for it.
        if (options.DrawBox && (options.FixedMarker || !options.CloseWidth))
            PdfDocumentRedactionExtensions.AppendBlackRectangles(page,
                list.Select((area, i) => markerShifts.TryGetValue(i, out var shift)
                    ? PdfDocumentRedactionExtensions.Shifted(area, shift.Dx, shift.Dy) : area).ToList(),
                options.BoxColor);
        // #1863, from the walk before the profile pass: not a form that pass freed (#1868).
        var reachable = page.UndecodableForms.Count == 0 ? null : page.Document.ComputeReachableObjects();
        carriers.AddRange(PdfDocumentRedactionExtensions.UndecodableFormResults(page.UndecodableForms
            .Where(form => form.ObjectNumber is not { } n || reachable!.Contains(n))
            .Select(form => (form, page.PageNumber))));
        if (nestedTextCarriers.Count > 0)
            carriers.AddRange(PdfDocumentRedactionExtensions.NestedTextCarrierResults(
                CarriersTheAreasReach(nestedTextCarriers, page.NestedTextCarriers, list)
                    .Select(c => (c, page.PageNumber)),
                term: null, caseSensitive: false, page.Document.ComputeReachableObjects()));
        if (fontUsageBefore != null)
            carriers.AddRange(ScrubFontGlyphs(page.Document, fontUsageBefore));
        page.Document.ReplaceFileId();   // #2662
        return AreaReport(page.Document, options, metadataRow, removals, carriers, imageCounts, listUnexamined);
    }

    /// <summary>
    /// #2065: the nested text carriers an area redaction must report: those
    /// whose text may lie in one of <paramref name="areas"/>. Where a carrier
    /// can put its text is read from the page as it was BEFORE the redaction
    /// (<paramref name="before"/>), since the redaction may stop the page using
    /// it there. A carrier with no bound (<see cref="Excise.Core.Text.NestedTextCarrier.Reach"/>
    /// null), or one only the page after the redaction draws, is reported for
    /// any area: the area cannot be shown not to reach it.
    /// </summary>
    internal static IEnumerable<Excise.Core.Text.NestedTextCarrier> CarriersTheAreasReach(
        IReadOnlyList<Excise.Core.Text.NestedTextCarrier> before,
        IReadOnlyList<Excise.Core.Text.NestedTextCarrier> after,
        IReadOnlyList<PdfRectangle> areas)
    {
        var drawnBefore = new Dictionary<Excise.Core.Primitives.PdfStream, Excise.Core.Text.NestedTextCarrier>(
            ReferenceEqualityComparer.Instance);
        foreach (var carrier in before)
            drawnBefore.TryAdd(carrier.Stream, carrier);
        return before.Concat(after).Where(c =>
            (drawnBefore.TryGetValue(c.Stream, out var b) ? b : c).Reach is not { } reach ||
            areas.Any(area => Touches(reach, area)));

        // Edges included: a carrier that only meets the area's edge is not shown clear of it.
        static bool Touches(PdfRectangle a, PdfRectangle b)
        {
            a = a.Normalize();
            b = b.Normalize();
            return a.Left <= b.Right && a.Right >= b.Left && a.Bottom <= b.Top && a.Top >= b.Bottom;
        }
    }

    /// <summary>
    /// #2066: remove from every font the codes drawn when <paramref name="before"/>
    /// was taken and drawn nowhere now (<see cref="FontGlyphScrubber"/>), and
    /// return the fonts that lost codes and could not be edited. Those are also
    /// recorded on the ledger: the GUI drops the area report and its
    /// redacted-copy dialog reads the ledger.
    /// </summary>
    internal static IReadOnlyList<CarrierResult> ScrubFontGlyphs(PdfDocument document, FontGlyphUsage before)
    {
        var refused = FontGlyphScrubber.Scrub(document, before, FontGlyphUsage.Collect(document));
        document.RedactionLedger.RecordFontScrubRefusals(refused);
        return refused;
    }

    /// <summary>
    /// The report an area redaction returns: no term, no per-page match
    /// counts, and the profile removals plus whatever the XFA/attachment
    /// passes recorded on the document's redaction ledger.
    /// </summary>
    private static RedactionReport AreaReport(
        Excise.Core.Document.PdfDocument document,
        RedactionOptions options,
        RedactedFeatureRemoval? metadataRow,
        System.Collections.Generic.IReadOnlyList<RedactedFeatureRemoval> removals,
        System.Collections.Generic.List<CarrierResult> carriers,
        ImageRedactionCounts imageCounts,
        bool listUnexamined)
    {
        var all = metadataRow == null
            ? removals.ToList()
            : new[] { metadataRow }.Concat(removals).ToList();

        // #1905: a text selection's word-sized decorations (RedactTextRunsWithReport).
        // On the ledger too: the GUI's dialog reads it, not this report.
        if (imageCounts.DecorationsRemoved > 0)
        {
            all.Add(PdfDocumentRedactionExtensions.DecorationRemovalRow(imageCounts.DecorationsRemoved));
            document.RedactionLedger.RecordDecorationsRemoved(imageCounts.DecorationsRemoved);
        }

        // #2142: an image the area cut is counted, and one dropped whole (a
        // filter excise cannot re-encode) is destruction beyond the area the
        // user must be told of: on the report and its summary line, and on the
        // ledger, since the GUI's redacted-copy dialog reads that, not this report.
        if (imageCounts.RemovedWhole > 0)
            document.RedactionLedger.RecordImagesDroppedWhole(imageCounts.RemovedWhole);

        // #1586 trap: an image was blacked out, and the structure tree
        // describes an image in an /Alt with NO content link. Neither
        // StructureTreeRedactionScrubber pass can reach it — pass 1 needs the
        // structural link, pass 2 matches against removed TEXT and an image
        // redaction removes none. So it is reported (Standard) or removed
        // whole (Maximum), never silently left behind while IsCleanSuccess
        // says the redaction was clean.
        // #2659: any area, not only one over an image: the words it removed find only text that restates them.
        {
            var (refused, removed) =
                RedactionFeatureStripper.ResolveUnlinkedAlternateText(document, options);
            if (removed > 0)
                all.Add(new RedactedFeatureRemoval("unlinked alternate-text value(s)", removed,
                    "described content with no structural link, so it could not be checked"));
            // Recorded, not just returned: the GUI calls the void RedactArea
            // overload and drops this report, and RedactedCopySafetyPolicy
            // reads the ledger to build the dialog's carrier rows.
            if (refused > 0) document.RedactionLedger.RecordUncheckableAlternateText(refused);
            if (refused > 0)
                carriers.Add(new CarrierResult("structure-tree /Alt", false,
                    $"{refused} alternate-text element(s) have no content link, so they could "
                    + "not be checked against the redacted content — review them by hand, or "
                    + "use the maximum profile to drop them"));
        }

        // #2656: after the profile pass, which frees what nothing draws any more. The ledger holds the
        // originals, not these rows, because a later mark of the batch may cut the other use too.
        document.RedactionLedger.RecordOriginals(imageCounts.TouchedOriginals);
        carriers.AddRange(RetainedOriginals.Report(document, imageCounts.TouchedOriginals));

        // #2661: an area has no term to search the rest of the file for, so what was not searched is listed.
        if (listUnexamined)
            carriers.AddRange(RedactionCarrierAudit.Inspect(document).Findings()
                .Select(f => new CarrierResult(f.Carrier, false, f.Text)));

        // #1599: same reporting as RedactText — a shared NAMED marked-content
        // property list this area redaction could not scrub, because a span
        // outside the redacted area still references it, is surfaced rather
        // than silently left behind.
        if (imageCounts.UnscrubbedSharedMarkedContentCarriers is { Count: > 0 } sharedNames)
        {
            foreach (var name in sharedNames)
            {
                carriers.Add(new CarrierResult(
                    $"marked-content /Properties /{name}",
                    false,
                    "a shared named property list (#1599): another span outside this redaction " +
                    "area still references it, so its /ActualText/Alt/E was left in place to " +
                    "avoid corrupting that span"));
            }
        }

        return new()
        {
            Term = "",
            Pages = System.Array.Empty<PageRedactionResult>(),
            Carriers = carriers,
            Attachments = document.RedactionLedger.RemovedAttachments,
            Profile = options.Profile,
            ImageRegionsRedacted = imageCounts.RegionEdited,
            ImagesDroppedWhole = imageCounts.RemovedWhole,
            // The metadata strip ran first and is reported first.
            Removals = all,
            AccessibilityAndInteractivityRemoved =
                RedactionFeatureStripper.DestroysAccessibility(options),
        };
    }

    /// <summary>
    /// Core multi-area redaction. <paramref name="glyphAreas"/> drive the text /
    /// carrier / glyph passes; <paramref name="imageAreas"/> (index-aligned)
    /// drive the image pass (#1195). Public <see cref="RedactAreas"/> passes the
    /// same list for both; <c>RedactText</c> passes thin glyph centrelines and
    /// full glyph bboxes respectively.
    /// </summary>
    internal static ImageRedactionCounts RedactAreasInternal(
        this PdfPage page,
        System.Collections.Generic.IReadOnlyList<GlyphArea> glyphAreas,
        System.Collections.Generic.IReadOnlyList<PdfRectangle> imageAreas,
        GlyphRemovalStrategy strategy,
        bool scrubDocumentCarriers,
        WidthPolicy width,
        bool removeAttachments,
        bool markerIsArea = false,
        bool removeWordDecorations = false,
        System.Collections.Generic.IReadOnlyList<PdfRectangle>? textRunAreas = null,
        System.Collections.Generic.IDictionary<int, (double Dx, double Dy)>? markerShifts = null)
    {
        ArgumentNullException.ThrowIfNull(page);

        var glyphList = glyphAreas.Select(a => a with { Box = a.Box.Normalize() }).ToList();
        var list = glyphList.Select(a => a.Box).ToList();
        var imageList = imageAreas.Select(a => a.Normalize()).ToList();
        if (list.Count == 0) return default;
        if (list.Count == 1)
        {
            return page.RedactAreaInternal(
                glyphList[0], imageList.Count > 0 ? imageList[0] : list[0],
                strategy, scrubDocumentCarriers, width, removeAttachments, markerIsArea, removeWordDecorations,
                textRunAreas, markerShifts);
        }

        // #1572/#1547/#1574/#2037 — see RedactAreaInternal.
        if (removeAttachments)
            Excise.Core.Document.PdfAttachmentGraph.ThrowIfPortfolio(page.Document);
        var originals = RetainedOriginals.XfaPackets(page.Document);   // #2656
        Excise.Core.Xfa.PdfXfaLayout.RemoveXfaFormForRedaction(page.Document);
        if (removeAttachments)
            RemoveAttachmentsForRedaction(page.Document);
        if (scrubDocumentCarriers)
            page.Document.ScrubMetadataPreservingPdfAIdentity(scrubAttachments: false);   // #1507
        foreach (var area in list)
            InteractiveRedactionScrubber.ScrubArea(page, area);
        StructureTreeRedactionScrubber.ScrubAreas(page, list);

        var content = page.GetContentStream(trackSourceSpans: true);
        if (content.Operators.Count == 0) return new ImageRedactionCounts(0, 0, originals);

        foreach (var area in list)
        {
            if (!FormXObjectFlattener.FlattenOverlapping(
                    page, content.Operators, area, out var flattened, out var inlinedForms, originals))
                continue;

            page.SetContentStream(new ContentStream(flattened) { SourceBytes = content.SourceBytes, SourceArrayBoundaries = content.SourceArrayBoundaries });
            content = page.GetContentStream(trackSourceSpans: true);
            FormXObjectFlattener.PruneInlinedForms(page, content.Operators, inlinedForms);
            if (content.Operators.Count == 0) return new ImageRedactionCounts(0, 0, originals);
        }

        // Pass 0.5: inline marked-content carriers (#1182/#1185), per area, BEFORE
        // the glyph pass — see the single-area path for why enclosure not content.
        var unscrubbedSharedCarriers = new List<string>();
        foreach (var area in list)
        {
            MarkedContentCarrierScrubber.Scrub(content.Operators, page, area, out var skipped);
            unscrubbedSharedCarriers.AddRange(skipped);
        }

        IReadOnlyList<ContentOperator> working = content.Operators;
        var letters = page.Letters;
        var runs = textRunAreas is { Count: > 0 } ? TextRunsIn(letters, GlyphArea.Of(textRunAreas), strategy) : null;   // #1905
        GlyphRemover? remover = null;
        if (letters.Count > 0)
        {
            remover = NewGlyphRemover(page, width, markerIsArea);
            working = remover.ProcessOperations(working, letters, glyphList, strategy);
            RecordWidthNotes(page, remover);
            CopyMarkerShifts(remover, markerShifts);
        }

        var decorations = runs != null ? RemoveWordDecorations(page, ref working, runs)
            : removeWordDecorations ? RemoveWordDecorations(page, ref working, imageList) : 0;
        if (remover?.Ledger is { } ledger)
            working = MovedTextDecorations.Shift(page, working, ledger);   // #1906

        // Image pass uses imageList (full glyph bboxes), not the glyph-match
        // areas — see RedactAreaInternal (#1195).
        var imageCounts = default(ImageRedactionCounts);
        foreach (var imageArea in imageList)
        {
            var touchedImages = new List<Excise.Core.Primitives.PdfStream>();
            working = ImageRedactor.ProcessOperations(
                working, page, imageArea, strategy, out var removed, out var regionEdited, touchedImages);
            imageCounts += new ImageRedactionCounts(regionEdited, removed, touchedImages);
        }
        imageCounts += new ImageRedactionCounts(0, 0, originals,
            unscrubbedSharedCarriers.Count > 0 ? unscrubbedSharedCarriers.Distinct().ToList() : null,
            decorations);

        ImageRedactor.PruneUnusedImageXObjects(page, working);
        page.SetContentStream(new ContentStream(working) { SourceBytes = content.SourceBytes, SourceArrayBoundaries = content.SourceArrayBoundaries });
        if (markerIsArea && remover?.Ledger != null)
            RecordMarkedLettersLeft(page, letters, glyphList, strategy);
        return imageCounts;
    }

    /// <summary>
    /// Count the page again after a pass that moved text: every letter the areas covered must be gone. Only the
    /// letters are counted, not where they are, because closing a gap moves them. What is left goes on the ledger.
    /// </summary>
    private static void RecordMarkedLettersLeft(
        PdfPage page, IReadOnlyList<Letter> before, IReadOnlyList<GlyphArea> areas, GlyphRemovalStrategy strategy)
    {
        var allowed = new Dictionary<char, int>();
        foreach (var letter in before.Where(l => !PdfDocumentRedactionExtensions.IsInteractive(l)
                     && !areas.Any(area => strategy.Selects(l, area))))
            foreach (var c in Characters(letter)) allowed[c] = allowed.GetValueOrDefault(c) + 1;
        var left = 0;
        foreach (var letter in page.Letters.Where(l => !PdfDocumentRedactionExtensions.IsInteractive(l)))
            foreach (var c in Characters(letter))
            {
                var count = allowed.GetValueOrDefault(c);
                if (count > 0) allowed[c] = count - 1;
                else left++;
            }
        if (left > 0) page.Document.RedactionLedger.RecordMarkedLettersLeft(page.PageNumber, left);

        // Decomposed, so a ligature counts as the letters it stands for.
        static IEnumerable<char> Characters(Letter letter) =>
            (letter.Value.All(char.IsAscii) ? letter.Value : Decomposed(letter.Value)).Where(c => !char.IsWhiteSpace(c));

        static string Decomposed(string value)
        {
            try { return value.Normalize(System.Text.NormalizationForm.FormKD); }
            catch (ArgumentException) { return value; }   // an unpaired surrogate from a damaged font
        }
    }

    /// <summary>
    /// The glyph pass under <paramref name="width"/>. #1725: an area redaction's
    /// FixedMarker is the area itself, so the line keeps room up to its right
    /// edge; RedactText's is the fixed-size marker the remover defaults to.
    /// </summary>
    private static GlyphRemover NewGlyphRemover(PdfPage page, WidthPolicy width, bool markerIsArea) => new()
    {
        Width = width,
        PageBox = page.CropBox,
        MarkerRight = markerIsArea ? static (area, _) => area.Normalize().Right : null,
        MarkerFollowsText = !markerIsArea,   // #1904
    };

    /// <summary>#1904: hand the caller how far each area's marker moves with its re-anchored line.</summary>
    private static void CopyMarkerShifts(
        GlyphRemover remover, System.Collections.Generic.IDictionary<int, (double Dx, double Dy)>? markerShifts)
    {
        if (markerShifts == null) return;
        foreach (var (area, shift) in remover.MarkerShifts) markerShifts[area] = shift;
    }

    /// <summary>
    /// #1905: the extent of the text each area covers, one rectangle per line:
    /// the letters the glyph pass removes from it (<paramref name="strategy"/>),
    /// spaces aside, as <c>RedactText</c> boxes one line of a match.
    /// </summary>
    private static List<PdfRectangle> TextRunsIn(
        IReadOnlyList<Letter> letters, IReadOnlyList<GlyphArea> areas, GlyphRemovalStrategy strategy)
        => areas
            .SelectMany(area => TextSelectionEngine.GroupIntoLines(letters.Where(l =>
                !string.IsNullOrWhiteSpace(l.Value) && strategy.Selects(l, area))))
            .Where(line => line.Count > 0)
            .Select(PdfDocumentRedactionExtensions.BoundingBoxOf)
            .ToList();

    /// <summary>
    /// #1753: the drawn and annotated decorations sized to one of
    /// <paramref name="words"/>, removed; returns how many. <c>RedactText</c>
    /// asks, under every width policy, and so does an area that is a text
    /// selection (#1905): a dragged area is not a word.
    /// </summary>
    private static int RemoveWordDecorations(
        PdfPage page, ref IReadOnlyList<ContentOperator> working, IReadOnlyList<PdfRectangle> words)
    {
        working = WordDecorationRemover.Remove(working, words, out var drawn);
        return drawn + InteractiveRedactionScrubber.RemoveWordSizedAnnotations(page, words);
    }

    /// <summary>#1751: what the width policy could not do, on the ledger the safety report reads.</summary>
    private static void RecordWidthNotes(PdfPage page, GlyphRemover remover)
    {
        foreach (var note in remover.WidthNotes)
            page.Document.RedactionLedger.RecordWidthNote($"page {page.PageNumber}, {note}");
    }

    /// <summary>
    /// Remove every attachment and record what went on the document's
    /// redaction ledger, for the safety report that runs after the areas.
    /// </summary>
    internal static void RemoveAttachmentsForRedaction(PdfDocument document)
    {
        var removed = Excise.Core.Document.PdfAttachmentGraph.RemoveAll(document);
        if (removed.Count > 0)
            document.RedactionLedger.RecordRemovedAttachments(removed);
    }
}

/// <summary>
/// One mark of an area-redaction batch: an area of <paramref name="Page"/> in
/// content-stream coordinates. <paramref name="IsTextSelection"/> says it came
/// from a text selection, so its runs are words (#1905).
/// </summary>
internal readonly record struct AreaRedactionMark(PdfPage Page, PdfRectangle Area, bool IsTextSelection);

/// <summary>What a batch of area marks did: each pass's report (one mark, or a page's marks where the width policy closes gaps), and the fonts the one font edit could not touch.</summary>
internal sealed record AreaRedactionBatchReport(
    IReadOnlyList<RedactionReport> Marks, IReadOnlyList<CarrierResult> FontRefusals);

/// <summary>
/// #2066: a batch of area marks applied as one redaction, the GUI's Apply.
/// </summary>
internal static class AreaRedactionBatch
{
    /// <summary>
    /// Apply <paramref name="marks"/> in order, then take the removed characters
    /// out of the fonts once. The font edit compares what the document drew
    /// before the first mark with what it draws after the last, which is the
    /// same set N per-mark comparisons would remove, for two document walks
    /// instead of 2N. A later batch takes its own snapshot.
    /// </summary>
    /// <remarks>
    /// Where the width policy closes gaps, removing one mark moves other text on its line: to the right of it, and
    /// on both sides of it on a centred or right-aligned line (#2569). So a page's marks then go in one pass.
    /// </remarks>
    internal static AreaRedactionBatchReport Apply(
        PdfDocument document, IReadOnlyList<AreaRedactionMark> marks, RedactionOptions options)
    {
        System.ArgumentNullException.ThrowIfNull(document);
        System.ArgumentNullException.ThrowIfNull(marks);
        System.ArgumentNullException.ThrowIfNull(options);
        foreach (var mark in marks)
            if (!ReferenceEquals(mark.Page.Document, document))
                throw new System.ArgumentException("every mark must be on a page of the document", nameof(marks));
        if (marks.Count == 0)
            return new AreaRedactionBatchReport(System.Array.Empty<RedactionReport>(), System.Array.Empty<CarrierResult>());

        var fontUsageBefore = options.ScrubFontGlyphs ? FontGlyphUsage.Collect(document) : null;
        var perMark = options with { ScrubFontGlyphs = false };
        var reports = new List<RedactionReport>(marks.Count);
        // The safety report of the finished copy lists what was not searched, once (#2661).
        if (options.CloseWidth)
        {
            foreach (var onPage in marks.GroupBy(m => m.Page.PageNumber))
                reports.Add(onPage.First().Page.RedactMarksWithReport(
                    onPage.Select(m => m.Area).ToList(),
                    onPage.Where(m => m.IsTextSelection).Select(m => m.Area).ToList(),
                    perMark, listUnexamined: false));
        }
        else
        {
            foreach (var mark in marks)
                reports.Add(mark.IsTextSelection
                    ? mark.Page.RedactTextRunsWithReport(new[] { mark.Area }, perMark, listUnexamined: false)
                    : mark.Page.RedactAreaWithReport(mark.Area, perMark, listUnexamined: false));
        }
        var fontRefusals = fontUsageBefore != null
            ? PdfPageRedactionExtensions.ScrubFontGlyphs(document, fontUsageBefore)
            : System.Array.Empty<CarrierResult>();
        return new AreaRedactionBatchReport(reports, fontRefusals);
    }
}
