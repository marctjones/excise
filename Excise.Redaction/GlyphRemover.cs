using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>What stands for the removed text of one area under <see cref="WidthPolicy.FixedMarker"/>.</summary>
internal enum AreaMarker
{
    /// <summary>One box of a fixed size (<see cref="RedactionBoxes.FixedMarkerBoxFor"/>), which the caller draws and
    /// moves by <see cref="GlyphRemover.MarkerShifts"/>, so its line is re-anchored as if closed (#1904): one line of a match.</summary>
    Fixed,

    /// <summary>The same box for every line the area removes text from, in <see cref="GlyphRemover.LineMarkers"/>: a
    /// text selection, whose own size would state how long the text was.</summary>
    FixedPerLine,

    /// <summary>The area itself, which stays where the caller drew it (#1725): a dragged rectangle.</summary>
    Area,
}

/// <summary>
/// Glyph-level redaction of a content stream's operator list, in three steps that each have a
/// type of their own: <see cref="GlyphSelection"/> chooses the glyphs that go,
/// <see cref="WidthClosureLedger"/> plans how far the text that stays moves under a policy that
/// closes the gaps, and <see cref="TextObjectWriter"/> writes the operators, with a
/// <see cref="TextPen"/> that puts each run where the plan says.
/// </summary>
/// <remarks>
/// <para>
/// A block that loses no glyphs keeps its operators. In one that does, each text-showing
/// operator is split in place (<see cref="OperandGlyphSplitter"/>); one that cannot be split
/// safely is taken out, and the runs of it that stay are rebuilt
/// (<see cref="OperationReconstructor"/>) in a new BT…ET block after the original ET, which
/// avoids nested BT/ET.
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

    /// <summary>#1689: <see cref="RedactionOptions.EvenOutLetterShifts"/>. Only under a policy that closes the width.</summary>
    internal bool EvenOutLetterShifts { get; set; }

    /// <summary>
    /// Under <see cref="WidthPolicy.FixedMarker"/>, what marks each redaction area (#1725). The line keeps exactly
    /// the marker's room, so that it covers nothing that follows. Null: <see cref="AreaMarker.Fixed"/> for every one.
    /// </summary>
    internal Func<PdfRectangle, AreaMarker>? MarkerOf { get; set; }

    /// <summary>The markers of the <see cref="AreaMarker.FixedPerLine"/> areas, by the area's index, where the pass put them.</summary>
    internal ILookup<int, PdfRectangle> LineMarkers { get; private set; } = Array.Empty<(int, PdfRectangle)>().ToLookup(m => m.Item1, m => m.Item2);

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
        var blocks = TextObjectRange.FindAll(operations);
        var selection = new GlyphSelection(operations, blocks, letters, redactionAreas, strategy, _letterFinder);

        var ledger = ClosesWidth && selection.Removals.Count > 0
            ? PlanWidthClosure(operations, letters, selection)
            : null;
        if (ledger != null)
        {
            WidthNotes.AddRange(ledger.Notes);
            MarkerShifts = ledger.MarkerShifts();
            if (Width == WidthPolicy.FixedMarker) LineMarkers = ledger.LineMarkers();
            Ledger = ledger;
        }

        var result = new List<ContentOperator>(operations.Count);
        var writer = new TextObjectWriter(
            operations, selection, ledger, _textSegmenter, _reconstructor, BlankInPlace, result, WidthNotes)
        {
            EvenOutLetterShifts = EvenOutLetterShifts,
        };

        int i = 0;
        foreach (var block in blocks)
        {
            for (; i < block.BtIndex; i++)
                writer.WriteOutside(i);
            writer.Write(block);
            i = block.EtIndex + 1;
        }
        for (; i < operations.Count; i++)
            writer.WriteOutside(i);
        writer.Finish();

        return result;
    }

    /// <summary>How far each line's text moves, given the gap <see cref="Width"/> keeps for each area.</summary>
    private WidthClosureLedger PlanWidthClosure(
        IReadOnlyList<ContentOperator> operations, IReadOnlyList<Letter> letters, GlyphSelection selection)
    {
        var markerOf = MarkerOf ?? (static _ => AreaMarker.Fixed);
        Func<PdfRectangle, IReadOnlyList<Letter>, double, double, double>? keep = Width switch
        {
            WidthPolicy.FixedMarker => (area, removed, startX, _) =>
                (markerOf(area) == AreaMarker.Area ? area.Normalize().Right : FixedMarkerRight(removed)) - startX,
            WidthPolicy.QuantizeGap => (_, removed, _, width) => QuantizedGap(removed, width),
            _ => null,
        };
        // #2062: along a quarter-turned line, the marker's length (2 rendered
        // ems, or an area's own extent along the line) or the bucket.
        Func<PdfRectangle, IReadOnlyList<Letter>, double, double>? keepTurned = Width switch
        {
            WidthPolicy.FixedMarker => (area, removed, _) => markerOf(area) == AreaMarker.Area
                ? RedactionBoxes.ExtentAlongLine(area, removed)
                : RedactionBoxes.FixedMarkerLength(removed),
            WidthPolicy.QuantizeGap => (_, removed, width) => QuantizedGap(removed, width),
            _ => null,
        };
        return WidthClosureLedger.Build(
            operations, letters, selection.Removals, selection.Areas, selection.Strategy,
            keep, Width, PageBox,
            op => selection.MatchesOf(op).Select(m => m.Letter),
            markerOf, keepTurned);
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
        var heights = removed.Select(RedactionBoxes.CellHeight).Where(h => h > 0).OrderBy(h => h).ToList();
        if (heights.Count == 0 || !(width > 0)) return 0;
        var em = heights[heights.Count / 2];
        return Math.Ceiling(width / em - 1e-9) * em;
    }

    private static double FixedMarkerRight(IReadOnlyList<Letter> removed) =>
        RedactionBoxes.FixedMarkerBoxFor(
            BoundsOf(removed), removed).Normalize().Right;

    /// <summary>The rectangle around <paramref name="glyphs"/>; empty for none.</summary>
    internal static PdfRectangle BoundsOf(IReadOnlyList<Letter> glyphs)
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
}
