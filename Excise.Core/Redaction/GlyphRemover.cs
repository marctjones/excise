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
/// Orchestrates glyph-level redaction over a content-stream's operator list.
/// Walks BT…ET text blocks and, for each text-showing operator inside a block
/// that overlaps the redaction area, uses <see cref="LetterFinder"/> +
/// <see cref="TextSegmenter"/> + <see cref="OperationReconstructor"/> to emit
/// a new BT…ET block containing only the kept runs. Operators outside any
/// affected block pass through untouched.
/// </summary>
/// <remarks>
/// <para>
/// This is the third piece of the glyph-redaction pipeline being ported from
/// Excise.App.Redaction.GlyphLevel.GlyphRemover. The original used byte-offset
/// <c>StreamPosition</c> values to locate operators; Excise.Core operates on a
/// flat <c>IReadOnlyList&lt;ContentOperator&gt;</c> so we use list indices
/// directly, which simplifies the bookkeeping.
/// </para>
/// <para>
/// Processing rule for each BT/ET block:
/// <list type="bullet">
///   <item>No text-op has letters intersecting the area → block is copied
///     verbatim.</item>
///   <item>Every text-op intersects → block is replaced wholesale by the
///     reconstructed sequence (no surviving original state ops).</item>
///   <item>Mixed (some text-ops intersect, some don't) → original block
///     structure is preserved with intersecting text-ops stripped out,
///     and the reconstructed runs are appended as a new BT…ET block
///     immediately after the original ET. This matches the behavior of
///     the Excise.App.Redaction original and avoids nested BT/ET.</item>
/// </list>
/// </para>
/// <para>
/// Malformed text objects (#2166): a <c>BT</c> while one is open closes the
/// previous object implicitly, and a text-showing operator outside every
/// <c>BT…ET</c> is judged on its own and only split in place. A <c>'</c> or
/// <c>"</c> splits as <c>T*</c> (after <c>"</c>'s <c>Tw</c>/<c>Tc</c>) plus a
/// split <c>Tj</c>, which §9.4.3 defines it to be (#2249).
/// </para>
/// <para>
/// Partial glyph rasterization (#278) is DECLINED, not pending. It asks that a
/// glyph the redaction rectangle only partly covers be rasterized so the
/// uncovered sliver survives. That is the exact property
/// <see cref="GlyphRemovalStrategy.AnyOverlap"/> — the default — exists to
/// prevent: its own summary says it "prevents partial glyph exposure". Callers
/// who want the other trade-off already have
/// <see cref="GlyphRemovalStrategy.FullyContained"/> and
/// <see cref="GlyphRemovalStrategy.CenterPoint"/>, which reach it by removing
/// less rather than by re-drawing pixels of redacted text. Separately,
/// rasterizing needs a renderer, and Excise.Core has no project references by
/// design (Excise.Rendering depends on Core, never the reverse).
/// </para>
/// <para>
/// No longer deferred — do not re-add these: Form-XObject traversal
/// (FormXObjectFlattener) and page rotation (/Rotate is honoured end-to-end via
/// PdfPage.ToContentStreamCoordinates, covered by RotatedPageRedactionTests).
/// The old wording also pointed at #313/#281 as the tracking issues; both are
/// closed and were about CJK/CID font support, not this list.
/// </para>
/// </remarks>
internal class GlyphRemover
{
    /// <summary>
    /// #1044 SPIKE FLAG. Off by default: this changes how redaction removes
    /// text, and it is being MEASURED before it is trusted. Tests turn it on to
    /// compare collateral against the restructuring path.
    ///
    /// <para>Not an env var deliberately — a redaction tool whose removal
    /// mechanism depends on ambient configuration is a tool whose output you
    /// cannot reason about from the file alone.</para>
    /// </summary>
    internal static bool BlankInPlace
    {
        get => _blankInPlace.Value;
        set => _blankInPlace.Value = value;
    }

    // Per async context, not process-wide: the #1044 spike tests switch this on, and a process-wide
    // flag leaked into every redaction test that happened to run in parallel with them (t1 chunk 21).
    // AsyncLocal still reaches the worker tasks a redaction spawns.
    private static readonly AsyncLocal<bool> _blankInPlace = new();

    /// <summary>
    /// #1145 — the width policy, per-instance. The layout-preserving default
    /// replays each removed run's advance; <see cref="WidthPolicy.CloseGap"/> and
    /// <see cref="WidthPolicy.FixedMarker"/> take it out and close the line up
    /// through a <see cref="WidthClosureLedger"/>, destroying the advance-width
    /// residue channel (#1116).
    /// </summary>
    public WidthPolicy Width { get; set; } = WidthPolicy.CollapsePreserveLayout;

    /// <summary>
    /// #1725 — under <see cref="WidthPolicy.FixedMarker"/>, the page-space x at
    /// which the marker drawn for one redaction area ends, given that area and
    /// the glyphs removed in it. The line keeps exactly that much room so the
    /// marker covers nothing that follows. Null: the RedactText marker,
    /// <see cref="PdfDocumentRedactionExtensions.FixedMarkerBoxFor"/>.
    /// </summary>
    internal Func<PdfRectangle, IReadOnlyList<Letter>, double>? MarkerRight { get; set; }

    /// <summary>
    /// #1904 — under <see cref="WidthPolicy.FixedMarker"/>, true when the caller
    /// moves each marker by <see cref="MarkerShifts"/> after the pass (RedactText's
    /// fixed-size marker), so a centred, right-aligned or justified line is
    /// re-anchored like under <see cref="WidthPolicy.CloseGap"/>. False for an area
    /// redaction, whose marker is the caller's rectangle and stays where it was drawn.
    /// </summary>
    internal bool MarkerFollowsText { get; set; } = true;

    /// <summary>
    /// #1904 — after <see cref="ProcessOperations(IReadOnlyList{ContentOperator}, IReadOnlyList{Letter}, IReadOnlyList{GlyphArea}, GlyphRemovalStrategy)"/>
    /// under a policy that keeps a marker's room: redaction-area index → how far
    /// (page-space x) that area's marker must move to stay beside its re-anchored
    /// line. Areas that do not move are absent.
    /// </summary>
    internal IReadOnlyDictionary<int, (double Dx, double Dy)> MarkerShifts { get; private set; } = new Dictionary<int, (double Dx, double Dy)>();

    /// <summary>
    /// #1906 — the width ledger of the last pass, when it closed width: where the
    /// text of each affected line moved, for the decorations drawn for it.
    /// </summary>
    internal WidthClosureLedger? Ledger { get; private set; }

    /// <summary>The page box: how far a line that keeps a wider gap may grow (#1754).</summary>
    internal PdfRectangle? PageBox { get; set; }

    private bool ClosesWidth =>
        Width is WidthPolicy.CloseGap or WidthPolicy.FixedMarker or WidthPolicy.QuantizeGap;

    private readonly LetterFinder _letterFinder;
    private readonly TextSegmenter _textSegmenter;
    private readonly OperationReconstructor _reconstructor;

    public GlyphRemover()
        : this(new LetterFinder(), new TextSegmenter(), new OperationReconstructor()) { }

    public GlyphRemover(
        LetterFinder letterFinder,
        TextSegmenter textSegmenter,
        OperationReconstructor reconstructor)
    {
        _letterFinder = letterFinder;
        _textSegmenter = textSegmenter;
        _reconstructor = reconstructor;
    }

    /// <summary>
    /// Rewrite <paramref name="operations"/> so that any glyph whose bounding
    /// box overlaps <paramref name="redactionArea"/> is removed from the
    /// content stream.
    /// </summary>
    /// <param name="operations">Parsed operators from a content stream.</param>
    /// <param name="letters">Page-level letters from <c>PdfPage.Letters</c>.</param>
    /// <param name="redactionArea">Target area in content-stream coordinates.</param>
    /// <param name="strategy">Which overlap rule decides glyph removal.</param>
    public List<ContentOperator> ProcessOperations(
        IReadOnlyList<ContentOperator> operations,
        IReadOnlyList<Letter> letters,
        PdfRectangle redactionArea,
        GlyphRemovalStrategy strategy = GlyphRemovalStrategy.AnyOverlap)
        => ProcessOperations(operations, letters, new[] { redactionArea }, strategy);

    internal List<ContentOperator> ProcessOperations(
        IReadOnlyList<ContentOperator> operations,
        IReadOnlyList<Letter> letters,
        IReadOnlyList<PdfRectangle> redactionAreas,
        GlyphRemovalStrategy strategy = GlyphRemovalStrategy.AnyOverlap)
        => ProcessOperations(operations, letters, GlyphArea.Of(redactionAreas), strategy);

    /// <summary>As above, over areas that may carry a turned line's frame (#2055).</summary>
    internal List<ContentOperator> ProcessOperations(
        IReadOnlyList<ContentOperator> operations,
        IReadOnlyList<Letter> letters,
        IReadOnlyList<GlyphArea> redactionAreas,
        GlyphRemovalStrategy strategy = GlyphRemovalStrategy.AnyOverlap)
    {
        var blocks = IdentifyTextBlocks(operations);

        // Every text-showing operator with glyphs to remove, found before any
        // is rewritten: a width-closing policy needs the whole page's removals
        // to know how far each line's remaining runs move (#1751).
        var removals = new Dictionary<int, WidthClosureLedger.Removal>();
        var pageText = new LetterFinder.PageText(letters);
        foreach (var block in blocks)
            FindRemovals(operations, block, pageText, redactionAreas, strategy, removals);

        WidthClosureLedger? ledger = null;
        if (ClosesWidth && removals.Count > 0)
        {
            var markerRight = MarkerRight ?? FixedMarkerRight;
            Func<PdfRectangle, IReadOnlyList<Letter>, double, double, double>? keep = Width switch
            {
                WidthPolicy.FixedMarker => (area, removed, startX, _) => markerRight(area, removed) - startX,
                WidthPolicy.QuantizeGap => (_, removed, _, width) => QuantizedGap(removed, width),
                _ => null,
            };
            // #2062: along a quarter-turned line, the marker's length (2 rendered
            // ems, or an area's own extent along the line) or the bucket.
            Func<PdfRectangle, IReadOnlyList<Letter>, double, double>? keepTurned = Width switch
            {
                WidthPolicy.FixedMarker => (area, removed, _) => MarkerRight == null
                    ? PdfDocumentRedactionExtensions.FixedMarkerLength(removed)
                    : PdfDocumentRedactionExtensions.ExtentAlongLine(area, removed),
                WidthPolicy.QuantizeGap => (_, removed, width) => QuantizedGap(removed, width),
                _ => null,
            };
            ledger = WidthClosureLedger.Build(
                operations, letters, removals.Values.ToList(), redactionAreas, strategy,
                keep, Width, PageBox,
                op => _letterFinder.FindOperationLetters(
                    op.TextContent ?? op.RawTextOperand ?? "", pageText, op.BoundingBox).Select(m => m.Letter),
                MarkerFollowsText, keepTurned);
            WidthNotes.AddRange(ledger.Notes);
            MarkerShifts = ledger.MarkerShifts();
            Ledger = ledger;
        }

        var result = new List<ContentOperator>(operations.Count);

        int i = 0;
        while (i < operations.Count)
        {
            var block = FindBlockStartingAt(blocks, i);
            if (block == null)
            {
                // Not the start of a BT — copy through and advance. Operators
                // inside a BT we've already processed are skipped via the
                // jump at the end of the block branch.
                result.Add(RewriteWordSpacing(ledger, i, operations[i]));
                i++;
                continue;
            }

            ProcessBlock(operations, block, removals, ledger, redactionAreas, strategy, result);
            i = block.EtIndex + 1;
        }

        return result;
    }

    /// <summary>
    /// What the width policy could not do on this page (#1751), one row per
    /// line. Reported by the caller, never dropped.
    /// </summary>
    internal List<string> WidthNotes { get; } = new();

    /// <summary>
    /// #1754 — the removed advance rounded UP to a whole em of the removed text's
    /// rendered size (its glyph cell height), so the gap states a bucket, never
    /// the width. Deterministic: the same removed width gives the same bucket
    /// every time, so repeated redactions cannot average a jitter away.
    /// </summary>
    private static double QuantizedGap(IReadOnlyList<Letter> removed, double width)
    {
        var heights = removed.Select(PdfDocumentRedactionExtensions.CellHeight).Where(h => h > 0).OrderBy(h => h).ToList();
        if (heights.Count == 0 || !(width > 0)) return 0;
        var em = heights[heights.Count / 2];
        return Math.Ceiling(width / em - 1e-9) * em;
    }

    private static double FixedMarkerRight(PdfRectangle area, IReadOnlyList<Letter> removed) =>
        PdfDocumentRedactionExtensions.FixedMarkerBoxFor(
            ComputeBoundsFromLetters(removed), removed).Normalize().Right;

    /// <summary>#1752: a Tw operator the ledger rewrote to re-justify its line.</summary>
    private static ContentOperator RewriteWordSpacing(WidthClosureLedger? ledger, int index, ContentOperator op) =>
        ledger?.RewrittenWordSpacing(index) is double value
            ? new ContentOperator("Tw", new PdfObject[] { new PdfReal(value) })
            : op;

    private static BlockInfo? FindBlockStartingAt(List<BlockInfo> blocks, int index)
    {
        foreach (var b in blocks)
            if (b.BtIndex == index) return b;
        return null;
    }

    /// <summary>
    /// Classify each text-showing operator in the block: its letters intersect
    /// a redaction area (→ a <see cref="WidthClosureLedger.Removal"/>) or they
    /// don't (→ kept as-is).
    /// </summary>
    private void FindRemovals(
        IReadOnlyList<ContentOperator> operations,
        BlockInfo block,
        LetterFinder.PageText pageText,
        IReadOnlyList<GlyphArea> redactionAreas,
        GlyphRemovalStrategy strategy,
        Dictionary<int, WidthClosureLedger.Removal> removals)
    {
        for (int idx = block.BtIndex; idx <= block.EtIndex; idx++)
        {
            var op = operations[idx];
            if (op.Category != OperatorCategory.TextShowing)
                continue;

            var text = op.TextContent ?? op.RawTextOperand;
            if (string.IsNullOrEmpty(text)) continue;

            var matches = _letterFinder.FindOperationLetters(text, pageText, op.BoundingBox);
            if (matches.Count == 0) continue;

            var matchesToRemove = matches
                .Where(m => redactionAreas.Any(area => strategy.Selects(m.Letter, area)))
                .ToList();
            if (matchesToRemove.Count == 0) continue;

            removals[idx] = new WidthClosureLedger.Removal(idx, op, text, matches, matchesToRemove);
        }
    }

    private void ProcessBlock(
        IReadOnlyList<ContentOperator> operations,
        BlockInfo block,
        Dictionary<int, WidthClosureLedger.Removal> removals,
        WidthClosureLedger? ledger,
        IReadOnlyList<GlyphArea> redactionAreas,
        GlyphRemovalStrategy strategy,
        List<ContentOperator> output)
    {
        // State operators (Tf/Tc/Tm/etc.) always pass through; the
        // reconstructed block, if one gets emitted, is parameterized by the
        // text state the parser stamped on the op.
        if (block.Orphan)
        {
            var orphan = operations[block.BtIndex];
            if (!removals.TryGetValue(block.BtIndex, out var orphanRemoval))
                output.Add(orphan);
            else if (orphan.Name is "'" or "\"")
                // #2249: written out as T* (Tw Tc) + split Tj, which is exact (§9.4.3).
                output.AddRange(OperandGlyphSplitter.TrySplitQuote(
                    orphan, orphanRemoval.ToRemove, ledger?.RunAdjustment(block.BtIndex)) ?? new[] { orphan });
            else
                output.Add(OperandGlyphSplitter.TrySplit(
                    orphan, orphanRemoval.ToRemove, ledger?.RunAdjustment(block.BtIndex)) ?? orphan);
            return;
        }

        var intersectingTextOpIndices = new HashSet<int>();
        var blankedOperators = new Dictionary<int, ContentOperator>();
        // #2249: ' and " split in place, as their §9.4.3 equivalent sequence.
        var splitQuotes = new Dictionary<int, IReadOnlyList<ContentOperator>>();
        var reconstructionJobs = new List<ReconstructionJob>();

        for (int idx = block.BtIndex; idx <= block.EtIndex; idx++)
        {
            if (!removals.TryGetValue(idx, out var removal)) continue;
            var op = removal.Op;

            // #1091: operand-level TJ-split — the PRIMARY removal path. It
            // byte-splices the matched glyphs out of the operator's own operand
            // and replaces each removed run with ONE advance adjustment (#1045),
            // WITHOUT touching the operator's place in the stream, its BT/ET, or
            // its Tf state. Restructuring — where every known collateral defect
            // lives (#1038's 5-36% loss, #1039, Pitfall 2) — is confined to the
            // reported fallback below. Correct for Type0/CID via the #1092 byte
            // offset. Returns null (falls back) where it can't safely split.
            // A malformed (implicitly-ended, no ET) block goes to reconstruction,
            // which REPAIRS it (§9.4 forbids an unterminated BT); the split keeps
            // operators in place and would leave the input's invalidity intact.
            var splitOp = block.ImplicitEnd
                ? null
                : OperandGlyphSplitter.TrySplit(op, removal.ToRemove,
                    ledger?.RunAdjustment(idx));
            if (splitOp != null)
            {
                blankedOperators[idx] = splitOp;
                continue;
            }

            // #2249: a ' or " splits as T* (with " its Tw/Tc first) plus a split
            // Tj. Not under a width-closing ledger: its pen bookkeeping (EmitShifted)
            // positions a quote from its source operand, so there the
            // reconstruction below, with its compensation, keeps doing it.
            if (!block.ImplicitEnd && ledger == null
                && OperandGlyphSplitter.TrySplitQuote(op, removal.ToRemove) is { } quoteSplit)
            {
                splitQuotes[idx] = quoteSplit;
                continue;
            }

            // #1044 SPIKE (now secondary to the split): blank the matched codes
            // in place. Refused (null) for anything where a decoded index is not
            // a byte offset; see GlyphBlanker. Blanking keeps the advance, so it
            // never runs under a width-closing ledger.
            if (BlankInPlace && ledger == null)
            {
                var blankedOp = GlyphBlanker.TryBlank(op, removal.ToRemove);
                if (blankedOp != null)
                {
                    blankedOperators[idx] = blankedOp;
                    continue;
                }
            }

            intersectingTextOpIndices.Add(idx);

            // #942: the EFFECTIVE size, not the Tf operand. Producers routinely
            // write `/F1 1 Tf` and carry the real scale in Tm (the W-9's fonts
            // are all size 1 by Tf, 7-12 by matrix). The stamped FontSize is the
            // Tf operand, so reconstructing with it drew kept text at 1pt — the
            // matched letters' transformed glyph heights are the ground truth
            // for what size this run actually renders at; 0 means none, and the
            // reconstructor falls back to the stamped size.
            var effectiveSize = MedianGlyphHeight(removal.Matches);
            reconstructionJobs.Add(new ReconstructionJob
            {
                Index = idx,
                Source = op,
                Text = removal.Text,
                Matches = removal.Matches,
                EffectiveFontSize = effectiveSize > 0.01 ? effectiveSize : 0,
            });
        }

        if (reconstructionJobs.Count == 0 && ledger == null)
        {
            // No RESTRUCTURING needed. Copy the block through, substituting any
            // operator whose codes were blanked in place (#1044).
            for (int idx = block.BtIndex; idx <= block.EtIndex; idx++)
            {
                if (splitQuotes.TryGetValue(idx, out var q)) output.AddRange(q);
                else output.Add(blankedOperators.TryGetValue(idx, out var b) ? b : operations[idx]);
            }
            return;
        }

        // Build the reconstructed BT…ET block(s) that will go AFTER the
        // (possibly trimmed) original block.
        var reconstructed = BuildReconstructedOps(reconstructionJobs, redactionAreas, strategy, ledger);

        // Keep the original block minus intersecting text. Even when every text
        // op was removed, its Tf/Tc/Tw/Tz state operators must survive: text
        // state persists across BT/ET and later blocks may inherit it (#942).
        // Empty BT/ET plus positioning operators draw nothing and retain no
        // secret bytes, while preserving those downstream semantics.
        //
        // #1751: under a width-closing ledger the pen tracks the page-space
        // shift the line matrix and the current pen chain carry, and where the
        // next show can be moved from (see Pen).
        var pen = new Pen();
        for (int idx = block.BtIndex; idx <= block.EtIndex; idx++)
        {
            var op = operations[idx];
            if (ledger != null && op.Name is "BT" or "Td" or "TD" or "Tm" or "T*")
            {
                output.Add(op);
                pen.Positioned(output.Count - 1, op);
                continue;
            }

            if (intersectingTextOpIndices.Contains(idx))
            {
                // #758: a removed text-op's pen advance (and, for '/",
                // its line-move/spacing side effects) must still be
                // consumed, or every later run in this block that relies
                // on the accumulated §9.4.4 pen position collapses back
                // to the last explicit positioning operator. Emits ONLY
                // geometry/state operators — never text.
                EmitRemovedOperatorCompensation(operations, block, idx, output, ledger, pen);
                continue;
            }

            if (splitQuotes.TryGetValue(idx, out var splitQuote))
            {
                output.AddRange(splitQuote);   // only without a ledger; see above
                continue;
            }

            var emitted = blankedOperators.TryGetValue(idx, out var blanked) ? blanked : RewriteWordSpacing(ledger, idx, op);
            if (ledger != null && op.Category == OperatorCategory.TextShowing)
            {
                EmitShifted(idx, op, emitted, ledger, pen, output);
                continue;
            }
            output.Add(emitted);
        }

        if (reconstructionJobs.Count == 0) return;

        // #1039: the source block ran to end-of-content with no ET. Close it
        // before appending the reconstruction — text objects cannot nest
        // (§9.4), so emitting BT with one still open would make the output
        // less valid than the input we were handed.
        if (block.ImplicitEnd)
            output.Add(ContentOperator.EndText());

        output.AddRange(reconstructed);
    }

    /// <summary>
    /// #1751 — where a block's pen stands under a width-closing ledger: the
    /// page-space shift the line matrix carries (<see cref="LineShift"/>), the
    /// shift the pen chain carries (<see cref="Chain"/>), and the positioning
    /// operator in the output that the next show starts from, if no show has
    /// run since it.
    /// </summary>
    /// <remarks>
    /// A shift is realised by REWRITING that positioning operator into an
    /// absolute <c>Tm</c> at the shifted place, never by a correction after
    /// it: a <c>[W] TJ</c> behind an untouched <c>Td</c> would leave the file
    /// stating the removed width twice over, once in each operand. An
    /// absolute <c>Tm</c> states only where the text now is. A relative
    /// <c>Td</c> later in the block inherits the line shift, so the first show
    /// after it is rewritten back to its original place the same way.
    /// </remarks>
    private sealed class Pen
    {
        public double LineShift;
        public double Chain;
        // Positioning operators (and the BT) in the output since the last show,
        // with their original operators.
        private readonly List<(int At, ContentOperator Op)> _pending = new();

        /// <summary>BT (identity) or a positioning operator at output[<paramref name="at"/>].</summary>
        public void Positioned(int at, ContentOperator op)
        {
            if (op.Name is "BT" or "Tm") LineShift = 0;
            if (op.Name == "BT") _pending.Clear();
            Chain = LineShift;
            _pending.Add((at, op));
        }

        public void Shown() => _pending.Clear();

        /// <summary>
        /// Replace the positioning operators since the last show with one
        /// absolute Tm, so the show whose original text matrix is
        /// <paramref name="source"/>'s starts shifted by <paramref name="target"/>.
        /// None of them survives to state the place the text was moved from; a
        /// TD keeps its leading as a TL. False when there is nothing to rewrite
        /// or the shift cannot be expressed in the Tm's space.
        /// </summary>
        public bool MoveTo(ContentOperator source, double target, List<ContentOperator> output)
        {
            if (_pending.Count == 0 || source.TextTransform is not { } tm || source.GraphicsTransform is not { } ctm)
                return false;
            var dx = 0.0;
            if (Math.Abs(target) > 1e-9)
            {
                if (!(ctm.A > 0) || Math.Abs(ctm.B) > 1e-6 * ctm.A) return false;
                dx = target / ctm.A;
            }

            var tmOp = ContentOperator.TextMatrix(tm.A, tm.B, tm.C, tm.D, tm.E + dx, tm.F);
            for (var i = _pending.Count - 1; i >= 0; i--)
            {
                var (at, op) = _pending[i];
                var leading = op.Name == "TD" && op.Operands.Count == 2 && op.Operands[1].TryGetNumber(out var ty)
                    ? new ContentOperator("TL", new PdfObject[] { new PdfReal(-ty) })
                    : null;
                var replacement = new List<ContentOperator>();
                if (op.Name == "BT") replacement.Add(op);
                if (leading != null) replacement.Add(leading);
                if (i == 0) replacement.Add(tmOp);
                output.RemoveAt(at);
                output.InsertRange(at, replacement);
            }
            _pending.Clear();
            LineShift = Chain = target;
            return true;
        }
    }

    /// <summary>
    /// #1751 — emit a kept (or split) text-showing operator so its glyphs land
    /// at the ledger's target. <c>'</c> and <c>"</c> position themselves
    /// (their implicit T* restarts from the line matrix), so a shifted one is
    /// written out as its §9.4.3 equivalent with an absolute Tm in place of
    /// the T*.
    /// </summary>
    private void EmitShifted(
        int index, ContentOperator source, ContentOperator emitted,
        WidthClosureLedger ledger, Pen pen, List<ContentOperator> output)
    {
        if (source.Name is "'" or "\"")
        {
            pen.Chain = pen.LineShift;   // its implicit T*
            if (TargetShift(source, ledger, pen) is not double target)
                output.Add(emitted);
            else
            {
                var operands = source.ExecutedOperands;   // #2252: not a stray before them
                if (source.Name == "\"" && operands.Count >= 3)
                {
                    output.Add(new ContentOperator("Tw", new[] { operands[0] }));
                    output.Add(new ContentOperator("Tc", new[] { operands[1] }));
                }
                output.Add(new ContentOperator("T*"));
                pen.Positioned(output.Count - 1, output[^1]);
                Move(source, target, pen, output);
                output.Add(new ContentOperator("Tj", new[] { operands[^1] }));
            }
        }
        else
        {
            if (TargetShift(source, ledger, pen) is double target)
                Move(source, target, pen, output);
            output.Add(emitted);
        }
        pen.Shown();
        pen.Chain += ledger.InternalShift(index);
    }

    /// <summary>
    /// The page-space shift <paramref name="source"/> must start at, when the
    /// pen does not already carry it. Text the ledger cannot place goes back
    /// to where it was.
    /// </summary>
    private static double? TargetShift(ContentOperator source, WidthClosureLedger ledger, Pen pen)
    {
        if (ledger.TargetOf(source) is not double target) return null;
        if (double.IsNaN(target)) target = 0;
        return Math.Abs(target - pen.Chain) < 1e-3 ? null : target;
    }

    /// <summary>
    /// Bring the pen to <paramref name="target"/> by rewriting the positioning
    /// operator the show starts from. Where there is none, a numeric-only TJ
    /// does it — which states the shift in the file, so that line is reported.
    /// </summary>
    private void Move(ContentOperator source, double target, Pen pen, List<ContentOperator> output)
    {
        if (pen.MoveTo(source, target, output)) return;
        if (WidthClosureLedger.UnitOf(source) is null) return;

        output.Add(WidthClosureLedger.ShiftOperator(source, target - pen.Chain));
        WidthNotes.Add($"line at y={source.TextTransform!.Value.Multiply(source.GraphicsTransform!.Value).F:F1}: " +
                       "a run with no positioning operator of its own was moved by a TJ number, " +
                       "which states the shift in the file");
        pen.Chain = target;
    }

    /// <summary>
    /// Replace a removed text-showing operator with the non-text side effects
    /// it had on the block (#758): the pen advance of the glyphs it drew, and
    /// for <c>'</c>/<c>"</c> the implicit next-line move (and <c>"</c>'s
    /// Tw/Tc settings) that later operators in the block depend on. The
    /// advance is replayed as a numeric-only TJ adjustment — under the same
    /// ambient Tf/Tz state (which the keep-as-is branch preserves) a TJ
    /// number of −advance reproduces the removed op's §9.4.4 displacement
    /// exactly, moves only the text matrix (not the line matrix), and draws
    /// nothing. The removed text itself is NEVER re-emitted in any form.
    /// </summary>
    /// <remarks>
    /// #1751: under a width-closing ledger the replayed advance leaves out the
    /// removed runs' own advance, as the operand split does. Replaying all of
    /// it kept every later run of the block where it was, so the gap the
    /// reconstructed runs had just closed reopened in front of them.
    /// </remarks>
    private void EmitRemovedOperatorCompensation(
        IReadOnlyList<ContentOperator> operations,
        BlockInfo block,
        int removedIndex,
        List<ContentOperator> output,
        WidthClosureLedger? ledger,
        Pen pen)
    {
        var removed = operations[removedIndex];

        // " sets word spacing and character spacing before showing text
        // (§9.4.3) — text state that persists past the operator.
        // The executed operands, as the walker read them (#2252).
        var removedOperands = removed.ExecutedOperands;
        if (removed.Name == "\"" && removedOperands.Count >= 3)
        {
            output.Add(new ContentOperator("Tw", new[] { removedOperands[0] }));
            output.Add(new ContentOperator("Tc", new[] { removedOperands[1] }));
        }

        // ' and " both move to the next line (equivalent to T*) before
        // showing text — a line-matrix move every subsequent operator in the
        // block builds on.
        if (removed.Name == "'" || removed.Name == "\"")
        {
            output.Add(new ContentOperator("T*"));
            pen.Positioned(output.Count - 1, output[^1]);
        }

        // #1751: the pen goes where the ledger puts this operator's start, and
        // the replayed advance leaves out the removed runs' own advance, as
        // the operand split does.
        if (ledger != null && TargetShift(removed, ledger, pen) is double target)
            Move(removed, target, pen, output);
        pen.Shown();

        // Pen-advance compensation. Null means the parser couldn't express
        // the advance (metadata pass off, synthetic op, degenerate state) —
        // in that case fall back to today's behavior rather than guessing.
        if (removed.TextAdvanceThousandths is not double advance) return;
        var number = -advance;
        if (ledger != null && WidthClosureLedger.UnitOf(removed) is double unit)
        {
            number -= ledger.InternalShift(removedIndex) / unit;
            pen.Chain += ledger.InternalShift(removedIndex);
        }
        if (Math.Abs(number) < 1e-6) return;
        if (!PenPositionMattersAfter(operations, block, removedIndex)) return;

        output.Add(new ContentOperator("TJ", new PdfObject[]
        {
            new PdfArray(new PdfObject[] { new PdfReal(number) }),
        }));
    }

    /// <summary>
    /// True when some Tj/TJ after <paramref name="removedIndex"/> in the
    /// block still depends on the accumulated pen position — i.e. appears
    /// before any operator that resets the pen from the line matrix
    /// (Td/TD/Tm/T*, or the implicit T* of '/").
    /// </summary>
    private static bool PenPositionMattersAfter(
        IReadOnlyList<ContentOperator> operations, BlockInfo block, int removedIndex)
    {
        for (int i = removedIndex + 1; i <= block.EtIndex; i++)
        {
            var op = operations[i];
            if (op.Name == "Tj" || op.Name == "TJ") return true;
            if (op.Category == OperatorCategory.TextPositioning) return false;
            if (op.Name == "'" || op.Name == "\"") return false;
        }
        return false;
    }

    private List<ContentOperator> BuildReconstructedOps(
        List<ReconstructionJob> jobs,
        IReadOnlyList<GlyphArea> redactionAreas,
        GlyphRemovalStrategy strategy,
        WidthClosureLedger? ledger)
    {
        var result = new List<ContentOperator>();
        foreach (var job in jobs)
        {
            var bounds = ComputeBoundsFromMatches(job.Matches);
            var segments = _textSegmenter.BuildSegments(
                job.Text, bounds, job.Matches, redactionAreas, strategy);

            if (segments.Count == 0) continue; // entire op fully redacted

            var reconstructed = _reconstructor.ReconstructWithPositioning(
                segments, ReconstructionContext(job.Source.TextState, ledger, job.Index),
                job.Source.GraphicsTransform, job.Source.TextTransform, job.EffectiveFontSize);
            if (reconstructed.Count == 0) continue;
            result.AddRange(reconstructed);
        }
        return result;
    }

    /// <summary>
    /// The text state the parser stamped on the source operator (#1830). A
    /// synthetic operator carries none, so no text-state operator is emitted and
    /// the rebuilt run draws under the ambient state.
    /// </summary>
    private static OperationReconstructor.Context ReconstructionContext(
        ContentStreamWalker.TextStateSnapshot? s, WidthClosureLedger? ledger, int index) =>
        s is null
            ? new() { FontName = "", FontSize = 0, Shift = ledger == null ? null : ledger.ShiftAt }
            : new()
            {
                FontName = s.FontName,
                FontExtGState = s.FontExtGState,
                FontSize = s.FontSize,
                CharacterSpacing = s.CharSpacing,
                // #1752: a re-justified line's rebuilt runs use its new spacing,
                // never restate the old one.
                WordSpacing = ledger?.WordSpacingFor(index) ?? s.WordSpacing,
                HorizontalScaling = s.HorizontalScaling,
                TextRenderingMode = s.TextRenderMode,
                TextRise = s.TextRise,
                TextLeading = s.TextLeading,
                Shift = ledger == null ? null : ledger.ShiftAt,   // #1751
            };

    private static PdfRectangle ComputeBoundsFromMatches(List<LetterMatch> matches) =>
        ComputeBoundsFromLetters(matches.Select(m => m.Letter).ToList());

    private static PdfRectangle ComputeBoundsFromLetters(IReadOnlyList<Letter> glyphs)
    {
        if (glyphs.Count == 0) return new PdfRectangle(0, 0, 0, 0);
        double left = double.MaxValue, bottom = double.MaxValue;
        double right = double.MinValue, top = double.MinValue;
        foreach (var g in glyphs)
        {
            var r = g.GlyphRectangle;
            if (r.Left < left) left = r.Left;
            if (r.Bottom < bottom) bottom = r.Bottom;
            if (r.Right > right) right = r.Right;
            if (r.Top > top) top = r.Top;
        }
        return new PdfRectangle(left, bottom, right, top);
    }

    /// <summary>
    /// The run's effective rendered size, from the transformed glyph geometry.
    /// Median, so one clipped or superscripted glyph cannot skew the run.
    /// </summary>
    private static double MedianGlyphHeight(List<LetterMatch> matches)
    {
        if (matches.Count == 0) return 0;
        var heights = matches.Select(m => m.Letter.GlyphRectangle.Normalize().Height)
                             .Where(h => h > 0)
                             .OrderBy(h => h)
                             .ToList();
        return heights.Count == 0 ? 0 : heights[heights.Count / 2];
    }

    private static List<BlockInfo> IdentifyTextBlocks(IReadOnlyList<ContentOperator> ops)
    {
        var blocks = new List<BlockInfo>();
        int? openBt = null;
        for (int i = 0; i < ops.Count; i++)
        {
            if (ops[i].Name == "BT")
            {
                // #2166: a BT while one is still open. Text objects cannot nest
                // (§9.4); the walker treats the second BT as a fresh text object,
                // so its letters still describe the first one's glyphs. Recording
                // no block for the first object copied its text through verbatim:
                // located, boxed, never removed. Close it here as an implicit end.
                if (openBt.HasValue && openBt.Value < i - 1)
                    blocks.Add(new BlockInfo { BtIndex = openBt.Value, EtIndex = i - 1, ImplicitEnd = true });
                openBt = i;
            }
            else if (!openBt.HasValue && ops[i].Category == OperatorCategory.TextShowing)
            {
                // #2166: a text-showing operator outside every BT…ET (none yet,
                // or after ET). Readers draw it and extract it, so it must be
                // judged like any other; see BlockInfo.Orphan for what may be done to it.
                blocks.Add(new BlockInfo { BtIndex = i, EtIndex = i, Orphan = true });
            }
            else if (ops[i].Name == "ET" && openBt.HasValue)
            {
                blocks.Add(new BlockInfo { BtIndex = openBt.Value, EtIndex = i });
                openBt = null;
            }
        }

        // #1039: a BT that is never closed used to record NO block at all, so
        // every glyph it drew was invisible to reconstruction — the match was
        // found, removal did nothing, and the resulting stall handed the page
        // to the whole-operator fallback, which destroyed the line (#1038).
        // Every real viewer treats end-of-content as an implicit ET (§9.4), so
        // the last operator closes the block here too.
        if (openBt.HasValue && openBt.Value < ops.Count - 1)
            blocks.Add(new BlockInfo
            {
                BtIndex = openBt.Value,
                EtIndex = ops.Count - 1,
                ImplicitEnd = true,
            });

        return blocks;
    }

    /// <summary>Closed index range of a BT…ET block in the operator list.</summary>
    private sealed class BlockInfo
    {
        public required int BtIndex { get; init; }
        public required int EtIndex { get; init; }

        /// <summary>
        /// True when the block was closed by end-of-content rather than by an
        /// <c>ET</c> operator (#1039). The block's operators are copied
        /// unchanged either way, but a reconstructed block appended after this
        /// one must be preceded by an explicit <c>ET</c> — text objects cannot
        /// nest (§9.4), and emitting <c>BT</c> while one is still open would
        /// leave the output less valid than the input.
        /// </summary>
        public bool ImplicitEnd { get; init; }

        /// <summary>
        /// #2166: one text-showing operator outside every <c>BT…ET</c>. It is
        /// only ever split in place: a reconstructed <c>BT…ET</c> here would reset
        /// the text matrix that later operators outside a text object draw from,
        /// moving text nobody asked to move. A removal the split refuses is left
        /// in place and reported by verification as still present. <c>'</c> and
        /// <c>"</c> split as their §9.4.3 equivalent sequence (#2249).
        /// </summary>
        public bool Orphan { get; init; }
    }

    /// <summary>A text-op classified as needing reconstruction.</summary>
    private sealed class ReconstructionJob
    {
        public required int Index { get; init; }
        public required ContentOperator Source { get; init; }
        public required string Text { get; init; }
        public required List<LetterMatch> Matches { get; init; }
        public required double EffectiveFontSize { get; init; }
    }
}
