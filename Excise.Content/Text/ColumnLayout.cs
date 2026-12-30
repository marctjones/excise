using Excise.Objects.Primitives;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Content.Text;

/// <summary>
/// Column gutters, spanning headers and the gap that separates two columns.
/// Prose columns and table rows already have their own owners; this is the
/// wide-gap column rule selection and page order still share.
/// </summary>
internal static class ColumnLayout
{

    /// <summary>
    /// Detect vertical column-gutter X positions, ordered left-to-right. A
    /// gutter is an interior X-interval wide enough to be a column separator
    /// (wider than <see cref="EstimateColumnGap"/>) that has a genuine
    /// multi-line text block on <em>both</em> sides, the two blocks running in
    /// parallel down most of the page (see <see cref="IsColumnGutter"/>). That
    /// two-tall-blocks test is what distinguishes a real column boundary from a
    /// wide word space, an indent, or a ragged margin, so <c>hello[ ]world</c>
    /// never splits. Returns an empty list (→ single column) when nothing
    /// qualifies.
    ///
    /// Bounded on purpose (#774): detection is global, so a full-width line
    /// (banner heading, footer) spanning the gutter defeats it and the page
    /// falls back to single-column order. Baseline-aligned wide-gap tables,
    /// nested/uneven columns, and text wrapping around figures are out of
    /// scope — the conservative bar means those degrade to the old geometric
    /// order rather than mis-splitting (a narrow-gap table never produces a
    /// candidate gutter at all).
    /// </summary>
    internal static List<double> DetectColumnBoundaries(IReadOnlyList<Letter> letters)
        => DetectColumnBoundaries(letters, null);

    /// <summary>
    /// <paramref name="knownLines"/> lets a caller that has ALREADY grouped
    /// these same letters into lines hand that work over instead of paying for
    /// it twice (#966). GroupIntoLines sorts every letter and builds a list per
    /// line; on a 126-page instruction booklet doing it twice per page was
    /// pure duplicate cost, invisible because both calls agree.
    /// </summary>
    internal static List<double> DetectColumnBoundaries(
        IReadOnlyList<Letter> letters, List<List<Letter>>? knownLines)
    {
        var empty = new List<double>();
        if (letters.Count < 8) return empty;

        var lines = knownLines ?? PageReadingOrder.GroupIntoLines(letters);
        if (lines.Count < 4) return empty;

        var gutterThreshold = EstimateColumnGap(letters);
        if (double.IsInfinity(gutterThreshold)) return empty;

        // Vertical content extent (by line centre) — a real gutter must run
        // down most of it.
        double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
        foreach (var line in lines)
        {
            var cy = PageReadingOrder.LineCentreY(line);
            if (cy < minY) minY = cy;
            if (cy > maxY) maxY = cy;
        }
        var contentHeight = maxY - minY;
        if (contentHeight <= 0) return empty;

        // Exclude CONTINUOUS full-width lines (running headers/footers/titles/
        // page numbers) from the sweep (#774/#824). Their glyphs cover the gutter
        // X-range, so the cumulative sweep never sees a gap and the whole page
        // falls back to woven row-major order. A two-column BODY line also spans
        // the width but has an internal gap ≥ the gutter threshold, so it is kept
        // — that gap is exactly the gutter we want to find. (On a genuine single-
        // column page every line is continuous-full-width and gets excluded, so
        // no gutter is found and the caller stays on SortSimple — unchanged.)
        var spanning = FindSpanningLineGlyphs(lines, minX: letters.Min(l => l.GlyphRectangle.Left),
            maxX: letters.Max(l => l.GlyphRectangle.Right), gutterThreshold);

        // Candidate interior gaps: sweep glyphs by X and record maximal
        // uncovered X-intervals wider than the gutter threshold. Columns are
        // horizontally disjoint, so their separating gutter shows up as a gap
        // where the running right edge never reaches the next glyph's left.
        // Filter and sort in place (#966); same reasoning as above for why an
        // unstable sort is safe when the only use of order is a left-to-right
        // running-maximum sweep.
        var sorted = new List<Letter>(letters.Count);
        foreach (var l in letters)
            if (!spanning.Contains(l)) sorted.Add(l);
        if (sorted.Count == 0) return empty;
        sorted.Sort(static (a, b) => a.GlyphRectangle.Left.CompareTo(b.GlyphRectangle.Left));
        double runningRight = double.NegativeInfinity;
        var boundaries = new List<double>();
        foreach (var l in sorted)
        {
            var r = l.GlyphRectangle;
            if (!double.IsNegativeInfinity(runningRight) &&
                r.Left - runningRight > gutterThreshold)
            {
                var gutterCentre = (runningRight + r.Left) * 0.5;
                if (IsColumnGutter(letters, gutterCentre, contentHeight))
                    boundaries.Add(gutterCentre);
            }
            runningRight = Math.Max(runningRight, r.Right);
        }

        boundaries.Sort();
        return boundaries;
    }

    /// <summary>
    /// True when <paramref name="gutterCentre"/> separates two genuine column
    /// blocks: the glyphs whose centre falls left of it and those to its right
    /// each form a block of at least three text lines, and the two blocks'
    /// vertical extents overlap over at least half the page's content height
    /// (they run in parallel down the page). Real columns have <em>staggered</em>
    /// baselines across the gutter — so a per-line "same line straddles the
    /// gap" test fails on exactly the layout we want to split; measuring each
    /// side as its own block sidesteps that. A lone wide gap on one ragged line
    /// (<c>hello[ ]world</c>) has a one-line right block and is rejected.
    /// </summary>
    internal static bool IsColumnGutter(
        IReadOnlyList<Letter> letters, double gutterCentre, double contentHeight)
    {
        var leftSide = new List<Letter>();
        var rightSide = new List<Letter>();
        foreach (var l in letters)
        {
            var cx = (l.GlyphRectangle.Left + l.GlyphRectangle.Right) * 0.5;
            if (cx < gutterCentre) leftSide.Add(l);
            else rightSide.Add(l);
        }

        var leftLines = PageReadingOrder.GroupIntoLines(leftSide);
        var rightLines = PageReadingOrder.GroupIntoLines(rightSide);
        if (leftLines.Count < 3 || rightLines.Count < 3) return false;

        var (lMin, lMax) = VerticalExtent(leftLines);
        var (rMin, rMax) = VerticalExtent(rightLines);
        var overlap = Math.Min(lMax, rMax) - Math.Max(lMin, rMin);
        return overlap >= 0.5 * contentHeight;
    }

    /// <summary>
    /// Glyphs of CONTINUOUS full-width lines — a line spanning most of the page
    /// width with NO internal horizontal gap ≥ <paramref name="gutterThreshold"/>
    /// (a running header/footer/title/page number). A two-column BODY line also
    /// spans the width but has the gutter gap, so it is NOT flagged. #774/#824.
    /// </summary>
    internal static HashSet<Letter> FindSpanningLineGlyphs(
        List<List<Letter>> lines, double minX, double maxX, double gutterThreshold)
    {
        var result = new HashSet<Letter>();
        double pageW = maxX - minX;
        if (pageW <= 0 || double.IsInfinity(gutterThreshold)) return result;
        var sortBuffer = new List<Letter>();

        foreach (var line in lines)
        {
            double lMin = double.PositiveInfinity, lMax = double.NegativeInfinity;
            foreach (var l in line)
            {
                lMin = Math.Min(lMin, l.GlyphRectangle.Left);
                lMax = Math.Max(lMax, l.GlyphRectangle.Right);
            }
            if (lMax - lMin < 0.6 * pageW) continue; // not full-width

            // Sort a REUSED buffer instead of allocating an OrderBy pipeline per
            // line (#966). List.Sort is unstable where OrderBy is stable, which
            // is safe here: for two glyphs with equal Left, the second's gap is
            // Left - runningRight where runningRight already covers the first,
            // so it is non-positive and can never raise maxGap. Order among
            // equal Lefts therefore cannot change the result.
            sortBuffer.Clear();
            sortBuffer.AddRange(line);
            sortBuffer.Sort(static (a, b) => a.GlyphRectangle.Left.CompareTo(b.GlyphRectangle.Left));

            double maxGap = 0, rr = double.NegativeInfinity;
            foreach (var l in sortBuffer)
            {
                if (!double.IsNegativeInfinity(rr))
                    maxGap = Math.Max(maxGap, l.GlyphRectangle.Left - rr);
                rr = Math.Max(rr, l.GlyphRectangle.Right);
            }
            if (maxGap < gutterThreshold) // continuous → header/footer, not columns
                foreach (var l in line) result.Add(l);
        }
        return result;
    }

    /// <summary>Min/max line-centre Y across a set of lines.</summary>
    internal static (double Min, double Max) VerticalExtent(List<List<Letter>> lines)
    {
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        foreach (var line in lines)
        {
            var cy = PageReadingOrder.LineCentreY(line);
            if (cy < min) min = cy;
            if (cy > max) max = cy;
        }
        return (min, max);
    }


    /// <summary>
    /// A page-geometry-derived column-gutter width: a horizontal gap wider than
    /// this many times the median glyph width is treated as a column boundary,
    /// not a word space. Returns +∞ when there are no letters (no columns).
    /// </summary>
    internal static double EstimateColumnGap(IReadOnlyList<Letter> letters)
    {
        if (letters.Count == 0) return double.PositiveInfinity;

        // One array and one sort, rather than a Select/Where/OrderBy/ToList
        // chain (#966). Same median, same result — this runs once per page over
        // every glyph, and on a 126-page booklet the LINQ form was a measurable
        // share of the classification cost that ends in "do nothing".
        var widths = new double[letters.Count];
        var n = 0;
        foreach (var l in letters)
        {
            var w = l.GlyphRectangle.Width;
            if (w > 0) widths[n++] = w;
        }
        if (n == 0) return double.PositiveInfinity;
        Array.Sort(widths, 0, n);
        return widths[n / 2] * ColumnGapFactor;
    }

    /// <summary>Column-gutter width as a multiple of the median glyph width.</summary>
    private const double ColumnGapFactor = 3.0;

    /// <summary>
    /// Assign each letter a left-to-right column-band index by sweeping X and
    /// starting a new band whenever the gap to the running right edge exceeds
    /// <paramref name="gapThreshold"/>. Bands ignore Y (bounded — a full-width
    /// line can merge two columns; full analysis is #774).
    /// </summary>
    internal static Dictionary<Letter, int> ComputeColumnBands(
        IReadOnlyList<Letter> letters, double gapThreshold)
    {
        var map = new Dictionary<Letter, int>(ReferenceEqualityComparer.Instance);
        var sorted = letters.OrderBy(l => l.GlyphRectangle.Left).ToList();
        int band = -1;
        double runningRight = double.NegativeInfinity;
        foreach (var l in sorted)
        {
            var r = l.GlyphRectangle;
            if (band < 0 || r.Left - runningRight > gapThreshold)
            {
                band++;
                runningRight = r.Right;
            }
            else
            {
                runningRight = Math.Max(runningRight, r.Right);
            }
            map[l] = band;
        }
        return map;
    }
}
