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
/// <param name="DrawingsRemoved">Lines, shapes and shadings removed from an area or cut at its edge.</param>
/// <param name="DrawingRefusals">Those under an area that could not be cut (<see cref="AreaDrawingRemover"/>).</param>
internal readonly record struct ImageRedactionCounts(
    int RegionEdited,
    int RemovedWhole,
    IReadOnlyList<Excise.Core.Primitives.PdfStream>? TouchedOriginals = null,
    IReadOnlyList<string>? UnscrubbedSharedMarkedContentCarriers = null,
    int DecorationsRemoved = 0,
    int DrawingsRemoved = 0,
    IReadOnlyList<CarrierResult>? DrawingRefusals = null)
{
    public static ImageRedactionCounts operator +(ImageRedactionCounts a, ImageRedactionCounts b)
        => new(a.RegionEdited + b.RegionEdited, a.RemovedWhole + b.RemovedWhole,
            Concat(a.TouchedOriginals, b.TouchedOriginals),
            ConcatNames(a.UnscrubbedSharedMarkedContentCarriers, b.UnscrubbedSharedMarkedContentCarriers),
            a.DecorationsRemoved + b.DecorationsRemoved,
            a.DrawingsRemoved + b.DrawingsRemoved,
            [.. a.DrawingRefusals ?? [], .. b.DrawingRefusals ?? []]);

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
    /// run: other occurrences of the same text are not touched. Under
    /// <see cref="WidthPolicy.FixedMarker"/> each line gets <c>RedactText</c>'s
    /// fixed-size marker, because the selection's own box is as wide as the
    /// text was. Everything else is the area redaction.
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
        var letters = page.Letters;
        var nestedTextCarriers = page.NestedTextCarriers;
        var lettersLeftBefore = page.Document.RedactionLedger.MarkedLettersLeft.Count;
        var uncertainScansBefore = page.Document.RedactionLedger.UncertainScanPages.Count;
        var redaction = new PageAreaRedaction(page, GlyphArea.Of(list), list)
        {
            Strategy = options.Strategy,
            Width = options.Width,
            EvenOutLetterShifts = options.EvenOutLetterShifts,
            ScrubDocumentCarriers = options.ScrubDocumentCarriers,
            RemoveAttachments = !options.KeepAttachments,
            MarkerIsArea = true,
            TextRunAreas = textRuns.Select(a => a.Normalize()).ToList(),
        };
        var imageCounts = redaction.Run();
        var carriers = new System.Collections.Generic.List<CarrierResult>();
        carriers.AddRange(page.Document.RedactionLedger.MarkedLettersLeft.Skip(lettersLeftBefore)
            .Select(left => new CarrierResult("marked text", false, left)));
        carriers.AddRange(page.Document.RedactionLedger.UncertainScanRows(uncertainScansBefore));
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
            RedactionMarkOverlay.AppendBlackRectangles(page, list.SelectMany((area, i) => BoxesFor(i, area)).ToList(), options.BoxColor);

        IReadOnlyList<PdfRectangle> BoxesFor(int index, PdfRectangle area)
        {
            // A selection is exactly as wide as its text, which FixedMarker promises not to show.
            if (options.FixedMarker && redaction.TextRunAreas.Contains(area)
                && redaction.FixedMarkersOf(index, letters) is { Count: > 0 } markers)
                return markers;
            return [redaction.MarkerShifts.TryGetValue(index, out var shift) ? RedactionBoxes.Shifted(area, shift.Dx, shift.Dy) : area];
        }
        // #1863, from the walk before the profile pass: not a form that pass freed (#1868).
        var reachable = page.UndecodableForms.Count == 0 ? null : page.Document.ComputeReachableObjects();
        carriers.AddRange(PdfDocumentRedactionExtensions.UndecodableFormResults(page.UndecodableForms
            .Where(form => form.ObjectNumber is not { } n || reachable!.Contains(n))
            .Select(form => (form, page.PageNumber))));
        // Before the text carriers are listed: it takes a Type 3 letter's drawing out, with the text in it (#2944).
        var fontRows = fontUsageBefore == null ? [] : ScrubFontGlyphs(page.Document, fontUsageBefore).ToList();
        if (nestedTextCarriers.Count > 0)
            carriers.AddRange(PdfDocumentRedactionExtensions.NestedTextCarrierResults(
                CarriersTheAreasReach(nestedTextCarriers, page.NestedTextCarriers, list)
                    .Select(c => (c, page.PageNumber)),
                query: null, page.Document.ComputeReachableObjects()));
        carriers.AddRange(fontRows);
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

    /// <summary>The report row for the drawings an area redaction took out.</summary>
    internal static RedactedFeatureRemoval DrawingRemovalRow(int count) => new(
        "line, shape or shading under a redaction", count,
        "removed, or cut at the edge of the area where it reached beyond it");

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

        // On the ledger for the same reason.
        if (imageCounts.DrawingsRemoved > 0)
        {
            all.Add(DrawingRemovalRow(imageCounts.DrawingsRemoved));
            document.RedactionLedger.RecordDrawingsRemoved(imageCounts.DrawingsRemoved);
        }
        carriers.AddRange(imageCounts.DrawingRefusals ?? []);
        document.RedactionLedger.RecordDrawingRefusals(imageCounts.DrawingRefusals ?? []);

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
