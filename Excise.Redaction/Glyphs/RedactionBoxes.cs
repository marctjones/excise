using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Content.Text;
using Excise.Content.Text.Search;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Glyphs;

/// <summary>
/// The boxes a redaction works with, computed from the letters of one line: the area that
/// removes them, and the covering box each <see cref="WidthPolicy"/> draws over them.
/// </summary>
internal static class RedactionBoxes
{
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

    /// <summary>The middle of the box around <paramref name="letters"/>.</summary>
    internal static (double X, double Y) CentreOf(IReadOnlyList<Letter> letters) => MatchPlace.CentreOf(BoundingBoxOf(letters));

    /// <summary>
    /// #2055: the area one line of a match removes glyphs from. Upright text,
    /// and text a quarter turn turns, is the page-space box as before: the
    /// centreline (#942), or under <see cref="GlyphRemovalStrategy.FullyContained"/>
    /// the line's box. A line turned by any other angle keeps that box for the
    /// carrier passes, and carries the same centreline (or box) in its own line
    /// frame for the glyph decision: around a diagonal run the page-space box
    /// is a square, and it took glyphs of the lines above and below.
    /// </summary>
    internal static GlyphArea GlyphAreaOf(IReadOnlyList<Letter> line, PdfRectangle lineBox, GlyphRemovalStrategy strategy)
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

    /// <summary>
    /// A narrow rectangle through every matched glyph's center. Search already
    /// identified the exact glyphs, so using their full union with AnyOverlap
    /// can wrongly catch the next line when producer glyph boxes overlap due to
    /// tight leading. The small padding keeps single-glyph and axis-aligned
    /// horizontal/vertical matches non-degenerate (#942).
    /// </summary>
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
}
