using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Core.Text;

/// <summary>
/// Pure-logic letter hit-testing and reading-order range computation
/// for text selection. The control feeds in pointer coordinates (in
/// PDF points), this returns the run of letters between anchor and
/// focus in reading order — the shape of text the user expects when
/// they drag from word A on line N to word B on line M.
/// </summary>
[System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
public static class TextSelectionEngine
{
    internal enum PageTextOrderStrategy
    {
        RawStream,
        ColumnAware,
    }

    // Whole-page ordering needs stronger evidence than a drag selection. Six
    // scattered form-grid rows can manufacture apparent gutters while still
    // having no objective reading order (#947). Eight clustered lines is the
    // first bounded shape that requires repeated structure beyond that case.
    private const int MinimumStructuredPageLines = 8;
    private const int MinimumStructuredPageLetters = 64;
    private const int MinimumPairedProseLines = 8;

    /// <summary>
    /// Find the letter at the given PDF-space point, or the closest letter
    /// on the same line if the point isn't directly over any glyph.
    /// Returns null only when the page has no letters at all.
    /// </summary>
    public static Letter? HitTest(IReadOnlyList<Letter> letters, double pdfX, double pdfY)
    {
        if (letters.Count == 0) return null;

        // 1) Direct hit — pointer lies inside a glyph rect.
        Letter? insideHit = null;
        foreach (var l in letters)
        {
            var r = l.GlyphRectangle;
            if (pdfX >= r.Left && pdfX <= r.Right &&
                pdfY >= r.Bottom && pdfY <= r.Top)
            {
                insideHit = l;
                break;
            }
        }
        if (insideHit != null) return insideHit;

        // 2) No direct hit — find the line the pointer is on (Y closest
        // to the glyph's vertical centre) and pick the X-closest letter.
        Letter? best = null;
        double bestDist = double.PositiveInfinity;
        foreach (var l in letters)
        {
            var r = l.GlyphRectangle;
            var cy = (r.Bottom + r.Top) * 0.5;
            // Penalise vertical distance heavily so we anchor to the pointer's
            // *line* and only pick X-closest within it. The weight must exceed
            // the widest realistic horizontal gap between a pointer and its
            // line's nearest glyph (dragging past a SHORT line's end can be
            // 100s of pt), or an adjacent line's glyph that happens to be
            // X-closer wins and the selection jumps a line. That mis-pick is
            // also what let sub-pixel rounding at fractional zoom flip the drag
            // focus between lines and over-span the highlight (#845). A generous
            // weight keeps a point on a line's Y-band anchored to that line;
            // dragging ONTO another line (pointer on its band, dy≈0) is
            // unaffected.
            var dy = Math.Abs(pdfY - cy);
            var dx = pdfX < r.Left ? r.Left - pdfX
                   : pdfX > r.Right ? pdfX - r.Right
                   : 0;
            var dist = dy * 40.0 + dx;
            if (dist < bestDist) { bestDist = dist; best = l; }
        }
        return best;
    }

    /// <summary>
    /// Letters are returned by Excise.Core.Text in glyph-emit order. To
    /// produce a meaningful selection range we re-sort into reading order.
    /// Uses the <see cref="ReadingOrderStrategy.ColumnAware"/> strategy — the
    /// highest-quality copy default (#774). Overload kept parameterless so
    /// every existing call site inherits the new default.
    /// </summary>
    public static List<Letter> SortReadingOrder(IEnumerable<Letter> letters)
        => SortReadingOrder(letters, ReadingOrderStrategy.ColumnAware);

    /// <summary>
    /// Re-sort a page's glyphs into the linear sequence used for selection and
    /// copy, per the chosen <paramref name="strategy"/> (#774):
    /// <list type="bullet">
    /// <item><see cref="ReadingOrderStrategy.RawStream"/> — the order Excise.Core
    /// emitted (content-stream / logical order), untouched.</item>
    /// <item><see cref="ReadingOrderStrategy.Simple"/> — geometric: lines
    /// top-to-bottom, glyphs left-to-right within a line. Interleaves columns
    /// that share a vertical band.</item>
    /// <item><see cref="ReadingOrderStrategy.ColumnAware"/> (default) — detect
    /// vertical column gutters and emit each column top-to-bottom before the
    /// next, so a whole-page/cross-column copy reads column-by-column.
    /// Single-column pages fall through to identical <c>Simple</c> output.</item>
    /// </list>
    /// </summary>
    public static List<Letter> SortReadingOrder(IEnumerable<Letter> letters, ReadingOrderStrategy strategy)
        => SortReadingOrder(letters, strategy, tablesByRow: true);

    /// <param name="tablesByRow">
    /// Whether <see cref="ReadingOrderStrategy.ColumnAware"/> reads tables row by row (#2770).
    /// </param>
    private static List<Letter> SortReadingOrder(
        IEnumerable<Letter> letters, ReadingOrderStrategy strategy, bool tablesByRow)
    {
        if (strategy == ReadingOrderStrategy.RawStream)
            return letters.ToList();

        // #2008: the geometric sorts read lines along user-space x. A line a
        // matrix turns runs along another axis, and sorting its glyphs "top to
        // bottom" spells it backwards or scatters it among the upright lines.
        // Upright glyphs sort exactly as before; turned glyphs follow them in
        // producer order, which shows each turned line in its writing order.
        var all = letters as IReadOnlyList<Letter> ?? letters.ToList();
        IReadOnlyList<Letter> upright = all;
        List<Letter>? turned = null;
        if (all.Any(IsTurned))
        {
            upright = all.Where(letter => !IsTurned(letter)).ToList();
            turned = all.Where(IsTurned).ToList();
        }

        var sorted = strategy == ReadingOrderStrategy.Simple
            ? SortSimple(upright)
            : SortColumnAware(upright, tablesByRow);
        if (turned != null)
            sorted.AddRange(turned);
        return sorted;
    }

    /// <summary>
    /// Whole-page text order for <c>PdfPage.Text</c> (#938/#947). Reorder only
    /// when the page has repeated line structure and a validated column gutter;
    /// scattered form grids retain producer order. <see cref="JoinText(IReadOnlyList{Letter}, WhitespaceMode)"/>
    /// supplies geometric spaces and line breaks in either case.
    /// </summary>
    /// <summary>Shared empty result for the boundaries out-parameter: callers
    /// only read it, and allocating a list per page just to say "none" is the
    /// kind of churn #966 was about.</summary>
    private static readonly List<double> EmptyBoundaries = new();

    internal static List<Letter> SortPageTextOrder(IEnumerable<Letter> letters)
    {
        var all = letters as IReadOnlyList<Letter> ?? letters.ToList();
        // Reuse the boundaries the classifier already computed instead of
        // deriving them a second time (#966). DetectColumnBoundaries is not
        // cheap — it groups every letter into lines and sweeps them — and
        // running it twice per page was pure duplicate work, invisible because
        // both calls return the same answer.
        return DeterminePageTextOrder(all, out var boundaries) == PageTextOrderStrategy.ColumnAware
            ? SortStructuredPageText(all, boundaries)
            : all.ToList();
    }

    /// <summary>
    /// Classify whether whole-page geometry is strong enough to override the
    /// PDF producer's content-stream order. Kept separate so corpus fixtures
    /// can pin the verdict independently of the final joined string.
    /// </summary>
    internal static PageTextOrderStrategy DeterminePageTextOrder(
        IReadOnlyList<Letter> letters, out List<double> boundaries)
    {
        boundaries = EmptyBoundaries;
        if (letters.Count < MinimumStructuredPageLetters)
            return PageTextOrderStrategy.RawStream;

        // Core has already restored logical order inside RTL runs. A visual
        // left-to-right page sort would undo that work. Vertical writing has
        // the same axis mismatch, so both stay in logical producer order.
        if (letters.Any(letter => ContainsStrongRtl(letter.Value)) ||
            letters.Any(letter => letter.IsVerticalWriting))
        {
            return PageTextOrderStrategy.RawStream;
        }

        var visualLines = GroupIntoLines(letters);
        if (visualLines.Count < MinimumStructuredPageLines)
            return PageTextOrderStrategy.RawStream;

        // Whole-page reordering is deliberately narrower than selection
        // ordering. One stable gutter plus repeated prose on both sides
        // excludes tables, form grids, and mixed/nested layouts. Repeated
        // right-to-left crossings prove the producer actually interleaved the
        // columns; an already column-major stream needs no intervention.
        boundaries = DetectColumnBoundaries(letters, visualLines);
        if (boundaries.Count != 1)
            return PageTextOrderStrategy.RawStream;

        var boundary = boundaries[0];
        var runs = BuildPageTextRuns(letters);
        var bodyLineCount = 0;
        var pairedProseLineCount = 0;
        foreach (var line in GroupPageRunsIntoLines(runs))
        {
            if (line.Any(run => run.Left < boundary && run.Right > boundary))
                continue;

            var contentRuns = line.Where(run => run.AlphanumericCount > 0).ToList();
            if (contentRuns.Count == 0) continue;
            bodyLineCount++;

            var left = contentRuns.Where(run => run.CentreX < boundary).ToList();
            var right = contentRuns.Where(run => run.CentreX >= boundary).ToList();
            if (left.Count == 1 && right.Count == 1 &&
                IsProseRun(left[0]) && IsProseRun(right[0]))
            {
                pairedProseLineCount++;
            }
        }

        if (pairedProseLineCount < MinimumPairedProseLines ||
            pairedProseLineCount * 2 <= bodyLineCount)
        {
            return PageTextOrderStrategy.RawStream;
        }

        var previousColumn = -1;
        var backtrackCount = 0;
        foreach (var run in runs.Where(run => run.AlphanumericCount > 0))
        {
            var column = run.CentreX < boundary ? 0 : 1;
            if (previousColumn == 1 && column == 0) backtrackCount++;
            previousColumn = column;
        }

        return backtrackCount >= Math.Max(3, pairedProseLineCount / 2)
            ? PageTextOrderStrategy.ColumnAware
            : PageTextOrderStrategy.RawStream;
    }

    /// <summary>
    /// A producer may draw a line's letters and then its signs (#2802). When those
    /// later glyphs sit in the gaps of the same line, read the line left to right.
    /// A line with a wide gap, such as two columns, keeps the order it already has.
    /// </summary>
    internal static List<Letter> ReadLateGlyphsOnTheirLine(List<Letter> ordered)
    {
        if (ordered.Count < 2)
            return ordered;
        if (ordered.Any(letter => letter.IsVerticalWriting) ||
            ordered.Any(letter => ContainsStrongRtl(letter.Value)))
            return ordered;

        // Group by the letter boxes, the same rule JoinText uses for a line break.
        // Font size is the wrong measure here: some files set a size hundreds of
        // times the drawn letters, and that would join every row of the page.
        var lines = LinesByLetterBox(ordered);
        var lineOf = new Dictionary<Letter, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < lines.Count; i++)
            foreach (var letter in lines[i])
                lineOf[letter] = i;

        // Reorder only the places a line already occupies. Pulling the whole line
        // forward would undo a column order that had already been restored.
        var result = ordered.ToList();
        for (var index = 0; index < lines.Count; index++)
        {
            var slots = new List<int>();
            for (var i = 0; i < result.Count; i++)
                if (lineOf.TryGetValue(result[i], out var line) && line == index)
                    slots.Add(i);
            if (slots.Count < 2)
                continue;

            var members = slots.Select(slot => result[slot]).ToList();
            if (!ShouldReadLeftToRight(members))
                continue;
            members.Sort((a, b) => a.GlyphRectangle.Left.CompareTo(b.GlyphRectangle.Left));
            for (var i = 0; i < slots.Count; i++)
                result[slots[i]] = members[i];
        }
        return result;
    }

    private static List<List<Letter>> LinesByLetterBox(List<Letter> letters)
    {
        var lines = new List<List<Letter>>();
        foreach (var letter in letters.OrderByDescending(letter =>
                     (letter.GlyphRectangle.Bottom + letter.GlyphRectangle.Top) * 0.5))
        {
            var centre = (letter.GlyphRectangle.Bottom + letter.GlyphRectangle.Top) * 0.5;
            var height = Math.Max(1, letter.GlyphRectangle.Height);
            List<Letter>? host = null;
            foreach (var line in lines)
            {
                var sample = line[0];
                var sampleCentre = (sample.GlyphRectangle.Bottom + sample.GlyphRectangle.Top) * 0.5;
                var limit = 0.5 * Math.Min(height, Math.Max(1, sample.GlyphRectangle.Height));
                if (Math.Abs(sampleCentre - centre) <= limit)
                {
                    host = line;
                    break;
                }
            }
            if (host == null)
                lines.Add([letter]);
            else
                host.Add(letter);
        }
        return lines;
    }

    private static bool ShouldReadLeftToRight(List<Letter> line)
    {
        var backwards = 0;
        var forwards = 0;
        for (var i = 1; i < line.Count; i++)
        {
            if (line[i].StartX + 0.5 < line[i - 1].StartX) backwards++;
            else if (line[i].StartX > line[i - 1].StartX + 0.5) forwards++;
        }
        // A mirrored or turned line already reads in its own order. Sorting it by
        // the left edge would spell the word backwards.
        if (backwards == 0 || backwards > forwards)
            return false;

        var sorted = line.OrderBy(letter => letter.GlyphRectangle.Left).ToList();
        var height = sorted.Max(letter => letter.GlyphRectangle.Height);
        var limit = Math.Max(18, height * 2);
        for (var i = 1; i < sorted.Count; i++)
        {
            var previous = sorted[i - 1].GlyphRectangle;
            var current = sorted[i].GlyphRectangle;
            if (current.Left - previous.Right > limit)
                return false;
            var overlap = Math.Min(previous.Right, current.Right) - Math.Max(previous.Left, current.Left);
            var narrower = Math.Min(previous.Width, current.Width);
            if (narrower > 0 && overlap > 0.3 * narrower)
                return false;
        }
        return true;
    }

    private static bool IsProseRun(PageTextRun run) =>
        run.AlphanumericCount >= 12 &&
        run.LetterCount >= 10 &&
        run.LetterCount >= 0.75 * run.AlphanumericCount;

    /// <summary>
    /// Column-order whole-page text without geometrically re-sorting individual
    /// glyphs. The copy path needs visual glyph order for highlighting; page
    /// extraction needs the extractor's logical order (ligatures, RTL repair,
    /// overlapping runs) preserved. Reorder coherent runs as units instead.
    /// </summary>
    private static List<Letter> SortStructuredPageText(
        IReadOnlyList<Letter> letters, List<double>? knownBoundaries = null)
    {
        var boundaries = knownBoundaries ?? DetectColumnBoundaries(letters);
        if (boundaries.Count == 0) return letters.ToList();

        var lines = GroupPageRunsIntoLines(BuildPageTextRuns(letters));
        var visualLines = GroupIntoLines(letters);
        var spanning = FindSpanningLineGlyphs(
            visualLines,
            letters.Min(letter => letter.GlyphRectangle.Left),
            letters.Max(letter => letter.GlyphRectangle.Right),
            EstimateColumnGap(letters));
        var result = new List<Letter>(letters.Count);
        var band = new List<PageTextRun>();

        void FlushBand()
        {
            if (band.Count == 0) return;

            var columns = new List<PageTextRun>[boundaries.Count + 1];
            for (var i = 0; i < columns.Length; i++) columns[i] = new List<PageTextRun>();
            foreach (var run in band)
            {
                var column = 0;
                while (column < boundaries.Count && run.CentreX > boundaries[column]) column++;
                columns[column].Add(run);
            }

            foreach (var column in columns)
            {
                foreach (var line in GroupPageRunsIntoLines(column))
                    foreach (var run in line.OrderBy(run => run.Left))
                        result.AddRange(run.Letters);
            }
            band.Clear();
        }

        foreach (var line in lines)
        {
            // A coherent run crossing a gutter is a full-width title/header,
            // not column body. It separates column bands and stays in place.
            if (line.Any(run => run.Letters.Any(spanning.Contains) ||
                    boundaries.Any(boundary => run.Left < boundary && run.Right > boundary)))
            {
                FlushBand();
                foreach (var run in line.OrderBy(run => run.Left))
                    result.AddRange(run.Letters);
            }
            else
            {
                band.AddRange(line);
            }
        }
        FlushBand();
        return result;
    }

    private static List<PageTextRun> BuildPageTextRuns(IReadOnlyList<Letter> letters)
    {
        var runs = new List<PageTextRun>();
        List<Letter>? current = null;
        foreach (var letter in letters)
        {
            if (current == null || !ContinuesPageTextRun(current[^1], letter))
            {
                current = new List<Letter>();
                runs.Add(new PageTextRun(current));
            }
            current.Add(letter);
        }
        foreach (var run in runs) run.Seal();
        return runs;
    }

    private static bool ContinuesPageTextRun(Letter previous, Letter current)
    {
        if (!SameLine(previous, current)) return false;

        var fontSize = Math.Max(1, Math.Max(previous.FontSize, current.FontSize));
        var dx = Math.Abs(current.StartX - previous.StartX);
        return dx <= 3 * fontSize;
    }

    private static List<List<PageTextRun>> GroupPageRunsIntoLines(IEnumerable<PageTextRun> runs)
    {
        var lines = new List<List<PageTextRun>>();
        foreach (var run in runs.OrderByDescending(run => run.CentreY))
        {
            List<PageTextRun>? host = null;
            foreach (var line in lines)
            {
                var tolerance = 0.5 * Math.Min(run.Height, line[0].Height);
                if (tolerance <= 0) tolerance = 4;
                if (Math.Abs(run.CentreY - line[0].CentreY) <= tolerance)
                {
                    host = line;
                    break;
                }
            }

            if (host == null) lines.Add(new List<PageTextRun> { run });
            else host.Add(run);
        }

        lines.Sort((left, right) => right[0].CentreY.CompareTo(left[0].CentreY));
        return lines;
    }

    /// <summary>
    /// A run's geometry is FIXED at construction, so it is computed once here
    /// rather than on every property read (#966).
    ///
    /// Each of these was a LINQ pass over the run's letters, evaluated per
    /// access — and the callers read them inside an O(runs x lines) grouping
    /// loop and an O(n log n) sort comparator. On a dense 6-page form that was
    /// 33 MB of enumerator and closure garbage for ONE page, and it is why
    /// page.Text allocated 18x what page.Letters did. The values are
    /// identical; only the number of times they are computed changes.
    ///
    /// The list is captured, not copied: BuildPageTextRuns appends to it AFTER
    /// constructing the run, so the fields are filled by Seal() once the run is
    /// complete. A run is never read before that.
    /// </summary>
    private sealed class PageTextRun
    {
        internal PageTextRun(List<Letter> letters) => Letters = letters;

        internal List<Letter> Letters { get; }

        internal void Seal()
        {
            double left = double.PositiveInfinity, right = double.NegativeInfinity;
            double bottom = double.PositiveInfinity, top = double.NegativeInfinity;
            int letterCount = 0, alnum = 0;
            foreach (var letter in Letters)
            {
                var r = letter.GlyphRectangle;
                if (r.Left < left) left = r.Left;
                if (r.Right > right) right = r.Right;
                if (r.Bottom < bottom) bottom = r.Bottom;
                if (r.Top > top) top = r.Top;
                foreach (var ch in letter.Value)
                {
                    if (char.IsLetter(ch)) letterCount++;
                    if (char.IsLetterOrDigit(ch)) alnum++;
                }
            }
            Left = left; Right = right; Bottom = bottom; Top = top;
            LetterCount = letterCount; AlphanumericCount = alnum;
        }

        internal double Left { get; private set; }
        internal double Right { get; private set; }
        internal double Bottom { get; private set; }
        internal double Top { get; private set; }
        internal double CentreX => (Left + Right) * 0.5;
        internal double CentreY => (Bottom + Top) * 0.5;
        internal double Height => Top - Bottom;
        internal int LetterCount { get; private set; }
        internal int AlphanumericCount { get; private set; }
    }

    /// <summary>
    /// Geometric reading order: lines top-to-bottom, glyphs left-to-right.
    /// This is the pre-#774 behaviour, preserved verbatim so single-column
    /// output is byte-identical.
    /// </summary>
    internal static List<Letter> SortSimple(IEnumerable<Letter> letters)
    {
        var lines = GroupIntoLines(letters, byDrawnSize: true);

        // Sort each line left-to-right (visual order — see class remarks).
        foreach (var line in lines)
        {
            line.Sort((a, b) => a.GlyphRectangle.Left.CompareTo(b.GlyphRectangle.Left));
            MoveStraySpacesToEnd(line);
        }

        // Sort lines top-to-bottom (PDF Y-up: descending centre Y).
        lines.Sort((a, b) => LineCentreY(b).CompareTo(LineCentreY(a)));

        return lines.SelectMany(l => l).ToList();
    }

    /// <summary>
    /// The space of an empty small line can lie over the first letter of a line in large type. It
    /// separates no words there (#2796).
    /// </summary>
    private static void MoveStraySpacesToEnd(List<Letter> line)
    {
        var strays = line.Where(space => string.IsNullOrWhiteSpace(space.Value) && line.Exists(l =>
            !string.IsNullOrWhiteSpace(l.Value) && Math.Abs(l.StartY - space.StartY) > 0.1 * EmSize(l)
            && (space.GlyphRectangle.Left + space.GlyphRectangle.Right) * 0.5 is var x
            && x > l.GlyphRectangle.Left && x < l.GlyphRectangle.Right)).ToList();
        if (strays.Count == 0) return;
        line.RemoveAll(strays.Contains);
        line.AddRange(strays);
    }

    /// <summary>
    /// Column-aware reading order (#774): partition the page into left-to-right
    /// column bands separated by detected vertical gutters, then emit each band
    /// top-to-bottom/left-to-right (<see cref="SortSimple"/>) before the next.
    /// When no gutter qualifies (single-column, or a full-width line spans the
    /// page) this is exactly <see cref="SortSimple"/> — so single-column copy is
    /// byte-identical and the change is provably scoped to genuine columns.
    ///
    /// #1204: the line/column geometry below assumes glyphs advance along +X
    /// and stack along -Y — the horizontal-writing axes. A vertical (Identity-V)
    /// run advances along Y instead, so grouping "by line" buckets one glyph per
    /// row and interleaves columns row-by-row (row 1 of every column, then row 2
    /// of every column, ...) instead of reading one column top-to-bottom before
    /// the next. <see cref="DeterminePageTextOrder"/> already carries this exact
    /// guard for whole-page order ("Vertical writing has the same axis mismatch
    /// [as RTL], so both stay in logical producer order"); the interactive
    /// selection default needs the same bail-out, not a second vertical layout
    /// engine — for content emitted column-by-column (the common producer
    /// order), producer order already reads correctly top-to-bottom per column.
    /// </summary>
    private static List<Letter> SortColumnAware(IEnumerable<Letter> letters, bool tablesByRow)
    {
        var all = letters as IReadOnlyList<Letter> ?? letters.ToList();
        // #1915: WMode is authoritative; stacked horizontal glyphs are not vertical text.
        if (all.Any(letter => letter.IsVerticalWriting))
            return all.ToList();

        // #2619: narrow gutters and pages with headers across them. Tables and short
        // columns still go through the wide-gap test below.
        if (ProseColumns.TrySort(all, byLists: false) is { } columns)
            return columns;

        // #2770: the wide spaces of a table are no gutters. Its rows stay whole, as a full-width line does.
        var gutterThreshold = EstimateColumnGap(all);
        var tables = tablesByRow ? TableRows.Find(all, gutterThreshold) : [];
        if (tablesByRow && tables.Count == 0 && MarginNotes.TrySort(all, rest => SortColumnAware(rest, tablesByRow)) is { } withNotes)
            return withNotes;
        var boundaries = DetectColumnBoundaries(
            tables.Count == 0 ? all : all.Where(letter => !tables.ContainsKey(letter)).ToList());
        if (boundaries.Count == 0) // #2675: a short list beside a column
            return ProseColumns.TrySort(all, byLists: true) ?? SortSimple(all);

        // Band-segment (#774/#824): walk visual lines top-to-bottom. A continuous
        // full-width line (running header/footer/title/page number) SEPARATES the
        // column bands — flush the current band column-by-column, then emit the
        // spanning line in place. Without this, a header's own glyphs get bucketed
        // into both columns and the header is torn apart.
        double minX = all.Min(l => l.GlyphRectangle.Left);
        double maxX = all.Max(l => l.GlyphRectangle.Right);
        var lines = GroupIntoLines(all, byDrawnSize: true).OrderByDescending(LineCentreY).ToList(); // top→bottom (PDF Y-up)
        var spanning = FindSpanningLineGlyphs(lines, minX, maxX, gutterThreshold);

        var result = new List<Letter>(all.Count);
        var band = new List<Letter>();

        void FlushBand()
        {
            if (band.Count == 0) return;
            var buckets = new List<Letter>[boundaries.Count + 1];
            for (int i = 0; i < buckets.Length; i++) buckets[i] = new List<Letter>();
            foreach (var l in band)
            {
                var cx = (l.GlyphRectangle.Left + l.GlyphRectangle.Right) * 0.5;
                int col = 0;
                while (col < boundaries.Count && cx > boundaries[col]) col++;
                buckets[col].Add(l);
            }
            foreach (var bucket in buckets)
                result.AddRange(SortSimple(bucket));
            band.Clear();
        }

        foreach (var line in lines)
        {
            // A line within one column spans nothing, however wide that column is (#2796).
            if (line.Count > 0 && ((spanning.Contains(line[0]) && boundaries.Exists(x =>
                    line.Exists(l => l.GlyphRectangle.Left < x) && line.Exists(l => l.GlyphRectangle.Right > x))) || tables.ContainsKey(line[0])))
            {
                FlushBand();
                result.AddRange(SortSimple(line));
            }
            else
            {
                band.AddRange(line);
            }
        }
        FlushBand();
        return result;
    }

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

        var lines = knownLines ?? GroupIntoLines(letters);
        if (lines.Count < 4) return empty;

        var gutterThreshold = EstimateColumnGap(letters);
        if (double.IsInfinity(gutterThreshold)) return empty;

        // Vertical content extent (by line centre) — a real gutter must run
        // down most of it.
        double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
        foreach (var line in lines)
        {
            var cy = LineCentreY(line);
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
    private static bool IsColumnGutter(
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

        var leftLines = GroupIntoLines(leftSide);
        var rightLines = GroupIntoLines(rightSide);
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
    private static HashSet<Letter> FindSpanningLineGlyphs(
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
    private static (double Min, double Max) VerticalExtent(List<List<Letter>> lines)
    {
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        foreach (var line in lines)
        {
            var cy = LineCentreY(line);
            if (cy < min) min = cy;
            if (cy > max) max = cy;
        }
        return (min, max);
    }

    /// <summary>
    /// Bucket letters into approximate lines by baseline/centre Y. Two letters
    /// share a line when their vertical centres differ by less than half the
    /// smaller font size (kerned text and superscripts stay on one line).
    /// A smaller subscript whose centre sits lower than that still joins the
    /// line when its box overlaps that line and sits among its letters (#2774).
    /// Within a returned line the letters keep their input relative order;
    /// callers sort as they need (visual L-R for selection ranges, logical
    /// page order for copied text). Lines themselves are unsorted.
    /// </summary>
    /// <param name="letters">The letters.</param>
    /// <param name="byDrawnSize">
    /// Measure letters whose font size is 1 by <see cref="EmSize"/>, for selection (#2784). In files that put the size in the
    /// text matrix that is every letter, and a number set half a point lower than its line
    /// became a line of its own. Page text and redaction keep the font size, so what they find stays as it was.
    /// </param>
    internal static List<List<Letter>> GroupIntoLines(IEnumerable<Letter> letters, bool byDrawnSize = false)
    {
        // Any other font size counts: some fonts give letter boxes ten times as high as the letters.
        double SizeOf(Letter l) => byDrawnSize && l.FontSize <= 1 ? EmSize(l) : l.FontSize;

        // Stable descending sort by Top, done by hand (#966). OrderByDescending
        // allocates a source buffer, a key array, an index map and then a List;
        // this allocates the array and the index map and sorts once.
        //
        // STABILITY IS LOAD-BEARING, so it is preserved explicitly by breaking
        // ties on the original index. Callers read line[0] as the line's
        // representative sample (its centre-Y sets the matching tolerance), so
        // which equal-Top glyph lands first can change how later glyphs group
        // when two glyphs share a Top but differ in height. An unstable sort
        // would be a silent, layout-dependent behaviour change; this is not.
        // Materialise ONCE. The parameter is IEnumerable, and sizing an array
        // from Count() would enumerate a second time — wrong for a lazy or
        // single-pass sequence, and needless work for any other.
        var source = letters as IReadOnlyList<Letter> ?? letters.ToList();
        var count = source.Count;
        var order = new int[count];
        for (var i = 0; i < count; i++) order[i] = i;
        Array.Sort(order, (a, b) =>
        {
            var byTop = source[b].GlyphRectangle.Top.CompareTo(source[a].GlyphRectangle.Top);
            return byTop != 0 ? byTop : a.CompareTo(b);
        });
        var ordered = new List<Letter>(count);
        for (var i = 0; i < count; i++) ordered.Add(source[order[i]]);

        var lines = new List<List<Letter>>();

        // Bucket line indices by quantised centre-Y so a letter examines only
        // the lines that could possibly be within tolerance, instead of every
        // line found so far (#966).
        //
        // THIS PRESERVES THE ORIGINAL SEMANTICS EXACTLY, which matters because
        // this grouping feeds reading order and therefore redaction. The rule
        // was "first line in insertion order whose centre-Y is within
        // 0.5 * min(fontSize) of this letter". Tolerance can never exceed
        // maxTol = 0.5 * (largest font size on the page), and the 4.0 fallback
        // for a zero font size, so a bucket of that width plus its two
        // neighbours is guaranteed to contain every line the linear scan could
        // have matched. Candidates are then examined in ASCENDING LINE INDEX,
        // which is insertion order — so "first match wins" picks the same line
        // the scan did. Anything outside those buckets was unreachable, not
        // merely unlikely.
        double maxTol = 4.0;
        foreach (var l in ordered)
            if (SizeOf(l) is var size && size > 0) maxTol = Math.Max(maxTol, 0.5 * size);
        var bucketOf = new Dictionary<long, List<int>>();
        var candidates = new List<int>();

        foreach (var l in ordered)
        {
            var cy = (l.GlyphRectangle.Bottom + l.GlyphRectangle.Top) * 0.5;
            var key = (long)Math.Floor(cy / maxTol);

            candidates.Clear();
            for (var k = key - 1; k <= key + 1; k++)
                if (bucketOf.TryGetValue(k, out var bucket))
                    candidates.AddRange(bucket);
            candidates.Sort();

            int hostIndex = -1;
            foreach (var idx in candidates)
            {
                var sample = lines[idx][0];
                var sampleCy = (sample.GlyphRectangle.Bottom + sample.GlyphRectangle.Top) * 0.5;
                var tol = 0.5 * Math.Min(SizeOf(l), SizeOf(sample));
                if (tol <= 0) tol = 4.0;
                if (Math.Abs(sampleCy - cy) <= tol) { hostIndex = idx; break; }
            }

            if (hostIndex >= 0)
            {
                lines[hostIndex].Add(l);
            }
            else
            {
                lines.Add(new List<Letter> { l });
                var newIndex = lines.Count - 1;
                if (!bucketOf.TryGetValue(key, out var bucket))
                    bucketOf[key] = bucket = new List<int>();
                bucket.Add(newIndex);
            }
        }

        AttachSmallerScripts(lines, SizeOf);
        return lines;
    }

    /// <summary>
    /// A subscript is often too far below the line's centre for the half-size
    /// rule, so it became a line of its own and was copied after the paragraph
    /// (#2774). Join a smaller line back when its letters overlap the host line
    /// and sit across that line's width. A footnote on the next line does not
    /// overlap, so it stays its own line.
    /// </summary>
    private static void AttachSmallerScripts(List<List<Letter>> lines, Func<Letter, double> sizeOf)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            var script = lines[i];
            if (script.Count == 0) continue;
            var scriptSize = script.Min(sizeOf);
            if (scriptSize <= 0) continue;

            var scriptTop = script.Max(l => l.GlyphRectangle.Top);
            var scriptBottom = script.Min(l => l.GlyphRectangle.Bottom);
            var scriptLeft = script.Min(l => l.GlyphRectangle.Left);
            var scriptRight = script.Max(l => l.GlyphRectangle.Right);

            var hostIndex = -1;
            var hostGap = double.PositiveInfinity;
            for (var h = 0; h < lines.Count; h++)
            {
                if (h == i || lines[h].Count == 0) continue;
                var host = lines[h];
                var hostSize = host.Max(sizeOf);
                if (hostSize <= 0 || scriptSize >= 0.9 * hostSize) continue;

                var hostTop = host.Max(l => l.GlyphRectangle.Top);
                var hostBottom = host.Min(l => l.GlyphRectangle.Bottom);
                if (scriptBottom >= hostTop || scriptTop <= hostBottom) continue;

                var hostLeft = host.Min(l => l.GlyphRectangle.Left);
                var hostRight = host.Max(l => l.GlyphRectangle.Right);
                if (scriptRight < hostLeft || scriptLeft > hostRight) continue;

                var gap = Math.Abs(LineCentreY(host) - LineCentreY(script));
                if (gap < hostGap) { hostGap = gap; hostIndex = h; }
            }

            if (hostIndex < 0) continue;
            lines[hostIndex].AddRange(script);
            script.Clear();
        }

        lines.RemoveAll(line => line.Count == 0);
    }

    private static double LineCentreY(List<Letter> line)
    {
        var r = line[0].GlyphRectangle;
        return (r.Bottom + r.Top) * 0.5;
    }

    /// <summary>
    /// Range of letters between <paramref name="anchor"/> and
    /// <paramref name="focus"/> in reading order. <paramref name="ordered"/>
    /// must be the output of <see cref="SortReadingOrder"/>. Inclusive of
    /// both endpoints. Returns empty list if either endpoint isn't found
    /// in the ordered set.
    /// </summary>
    public static List<Letter> RangeBetween(IReadOnlyList<Letter> ordered, Letter anchor, Letter focus)
    {
        var aIdx = -1; var fIdx = -1;
        for (int i = 0; i < ordered.Count; i++)
        {
            if (ReferenceEquals(ordered[i], anchor)) aIdx = i;
            if (ReferenceEquals(ordered[i], focus)) fIdx = i;
            if (aIdx >= 0 && fIdx >= 0) break;
        }
        if (aIdx < 0 || fIdx < 0) return new List<Letter>();

        var lo = Math.Min(aIdx, fIdx);
        var hi = Math.Max(aIdx, fIdx);
        var result = new List<Letter>(hi - lo + 1);
        for (int i = lo; i <= hi; i++) result.Add(ordered[i]);
        return result;
    }

    /// <summary>
    /// The word <paramref name="at"/> is in, as its first and last letter (#2680): the letters around it up to
    /// a space, a word gap or the end of the line, without the punctuation at its ends. A space or a
    /// punctuation mark on its own is its own word. Null when the letter is not in <paramref name="reading"/>,
    /// which must be the output of <see cref="SortReadingOrder"/>.
    /// </summary>
    internal static (Letter First, Letter Last)? WordAt(IReadOnlyList<Letter> reading, Letter at)
    {
        var index = -1;
        for (int i = 0; i < reading.Count && index < 0; i++)
        {
            if (ReferenceEquals(reading[i], at)) index = i;
        }
        if (index < 0) return null;
        if (IsSpaceGlyph(at.Value)) return (at, at);

        var spaceBefore = ComputeWordSpaces(reading);
        // Whether the letters at i - 1 and i are in one word.
        bool Joined(int i) =>
            !spaceBefore[i] && !IsSpaceGlyph(reading[i - 1].Value) && !IsSpaceGlyph(reading[i].Value) &&
            !WritingModeChanges(reading[i - 1], reading[i]) && SameLine(Frame(reading[i - 1]), Frame(reading[i]));
        static bool IsMark(Letter l) => l.Value.All(c => char.IsPunctuation(c) || char.IsSymbol(c));

        int first = index, last = index;
        while (first > 0 && Joined(first)) first--;
        while (last < reading.Count - 1 && Joined(last + 1)) last++;
        if (!IsMark(at))
        {
            while (IsMark(reading[first])) first++;
            while (IsMark(reading[last])) last--;
        }
        return (reading[first], reading[last]);
    }

    /// <summary>
    /// Joined text of a letter run in the pre-existing line-faithful mode
    /// (<see cref="WhitespaceMode.LineFaithful"/>). Kept as the parameterless
    /// entry point so every existing call site and test is byte-identical;
    /// callers that want paragraph/list-aware output pass a
    /// <see cref="WhitespaceMode"/>.
    /// </summary>
    public static string JoinText(IReadOnlyList<Letter> letters)
        => JoinText(letters, WhitespaceMode.LineFaithful);

    /// <summary>
    /// Joined text of a letter run per the chosen <paramref name="mode"/>.
    /// Word spacing is identical in both modes: a single space is inserted when
    /// the same-line gap between consecutive glyphs exceeds a fraction of the
    /// em (a word boundary, measured direction-agnostically for RTL, #373; see
    /// <see cref="ComputeWordSpaces"/>). Latin ligatures are spelled out (#2242).
    /// The modes differ only in the vertical dimension —
    /// <see cref="WhitespaceMode.LineFaithful"/> emits one <c>\n</c> per visual
    /// line change; <see cref="WhitespaceMode.Smart"/> adds heuristic paragraph
    /// blank lines and bullet/number list indentation. See
    /// <c>docs/copy-whitespace-reliability.md</c> for measured reliability.
    /// </summary>
    public static string JoinText(IReadOnlyList<Letter> letters, WhitespaceMode mode)
        => JoinText(letters, mode, letters);

    /// <param name="pageLetters">The page the run came from, whose other words tell a broken word from a compound (#2620).</param>
    private static string JoinText(
        IReadOnlyList<Letter> letters, WhitespaceMode mode, IReadOnlyList<Letter> pageLetters)
    {
        if (letters.Count == 0) return string.Empty;
        // #1047: an overprinted stack (faux bold) reads once, in page text and in
        // copied text alike (OverprintedGlyphs, the rule redaction matches by).
        letters = OverprintedGlyphs.Representatives(letters);
        var text = mode == WhitespaceMode.Smart
            ? JoinSmart(letters, pageLetters)
            : JoinLineFaithful(letters);
        // #2242: joined text spells a Latin ligature glyph out ("ﬁ" → "fi"), as
        // MuPDF and poppler do, so copied and exported words are the words a
        // reader types. Letter.Value keeps the raw code point (LatinLigatures).
        return LatinLigatures.Fold(text);
    }

    /// <summary>
    /// Pre-existing behaviour, preserved verbatim: single space on a same-line
    /// word gap, single <c>\n</c> on every visual line change.
    /// </summary>
    /// <param name="sources">Gets, for each <c>char</c> of the result, the index of its letter, or -1 for one put in.</param>
    internal static string JoinLineFaithful(IReadOnlyList<Letter> letters, List<int>? sources = null)
    {
        var spaceBefore = ComputeWordSpaces(letters);
        var sb = new System.Text.StringBuilder(letters.Count);
        sb.Append(letters[0].Value);
        NoteSource(0);
        for (int i = 1; i < letters.Count; i++)
        {
            if (IsVisualLineBreak(letters[i - 1], letters[i]))
                sb.Append('\n');
            else if (spaceBefore[i])
                sb.Append(' ');
            NoteSource(-1);
            sb.Append(letters[i].Value);
            NoteSource(i);
        }
        return sb.ToString();

        void NoteSource(int letter)
        {
            while (sources != null && sources.Count < sb.Length)
                sources.Add(letter);
        }
    }

    /// <summary>
    /// The line-faithful break rule: <paramref name="cur"/> starts a new
    /// visual line when the writing mode changes or its centre sits more than
    /// half a line height off <paramref name="prev"/>'s, in the line frame.
    /// </summary>
    private static bool IsVisualLineBreak(Letter prev, Letter cur)
    {
        var a = Frame(prev);
        var b = Frame(cur);
        var prevCy = (a.Bottom + a.Top) * 0.5;
        var curCy = (b.Bottom + b.Top) * 0.5;
        return WritingModeChanges(prev, cur) || !SameLine(a, b);
    }

    /// <summary>
    /// The visual lines of a reading-ordered letter run, each with its text and
    /// where it sits on the page (#2477): what
    /// <see cref="JoinText(IReadOnlyList{Letter})"/> returns, split at its
    /// <c>\n</c>s, so the lines joined with <c>\n</c> are that text exactly.
    /// <see cref="TextLine.Bounds"/> is the union of the line's glyph
    /// rectangles in content-stream space, for a screen reader to point at.
    /// </summary>
    /// <param name="letters">The letters, in reading order.</param>
    /// <param name="replacementOf">
    /// The replacement text that stands for a letter, or null for a letter that reads as itself
    /// (<c>/ActualText</c>, ISO 32000-2 §14.9.4; #2468). Letters that share one instance are
    /// replaced together: the text goes where the first of them is and the rest add nothing, but
    /// the spaces and line breaks around them stay. A line left with no text of its own gives its
    /// place to the line that holds the replacement.
    /// </param>
    internal static IReadOnlyList<TextLine> JoinLines(
        IReadOnlyList<Letter> letters, Func<Letter, TextReplacement?>? replacementOf = null)
    {
        if (letters.Count == 0) return Array.Empty<TextLine>();
        letters = OverprintedGlyphs.Representatives(letters);
        var spaceBefore = ComputeWordSpaces(letters);
        var lines = new List<TextLine>();
        var sb = new System.Text.StringBuilder();
        // Where each replacement was written: the index of its line.
        Dictionary<TextReplacement, int>? written = null;
        TextReplacement? previous = null;
        PdfRectangle bounds = default;
        for (int i = 0; i < letters.Count; i++)
        {
            var letter = letters[i];
            var box = letter.GlyphRectangle.Normalize();
            var replacement = replacementOf?.Invoke(letter);
            var inside = replacement != null && ReferenceEquals(replacement, previous);
            if (i == 0)
            {
                bounds = box;
            }
            else if (IsVisualLineBreak(letters[i - 1], letter))
            {
                EndLine();
                bounds = box;
            }
            else
            {
                bounds = Union(bounds, box);
                // A space glyph swallowed by a replacement still separates it from its neighbour.
                var edge = !inside && (previous != null || replacement != null);
                if ((spaceBefore[i] && !inside)
                    || (edge && ((previous != null && string.IsNullOrWhiteSpace(letters[i - 1].Value))
                                 || (replacement != null && string.IsNullOrWhiteSpace(letter.Value)))))
                {
                    if (!edge || (sb.Length > 0 && !char.IsWhiteSpace(sb[^1])))
                        sb.Append(' ');
                }
            }

            if (replacement == null)
                sb.Append(letter.Value);
            else if ((written ??= new Dictionary<TextReplacement, int>(ReferenceEqualityComparer.Instance))
                     .TryAdd(replacement, lines.Count))
                sb.Append(replacement.Text);
            previous = replacement;
        }
        EndLine();
        return lines;

        void EndLine()
        {
            if (previous != null && string.IsNullOrWhiteSpace(sb.ToString())
                && written!.TryGetValue(previous, out var home) && home < lines.Count)
                lines[home] = lines[home] with { Bounds = Union(lines[home].Bounds, bounds) };
            else
                lines.Add(new TextLine(LatinLigatures.Fold(sb.ToString()), bounds));
            sb.Clear();
        }

        static PdfRectangle Union(PdfRectangle a, PdfRectangle b) =>
            new(Math.Min(a.Left, b.Left), Math.Min(a.Bottom, b.Bottom),
                Math.Max(a.Right, b.Right), Math.Max(a.Top, b.Top));
    }

    /// <summary>Word-space threshold: a same-line origin-to-origin advance this
    /// many times the line's typical advance reads as a word break.</summary>
    private const double WordGapAdvanceFactor = 1.5;

    /// <summary>Word-space threshold for fonts with usable widths: a same-line
    /// blank wider than this fraction of the em reads as a word break. #2242
    /// measured the band on real pages: letter-spaced caps and kerned pairs
    /// reach 0.13 em (InDesign tracking, 0082167), the narrowest word gaps
    /// 0.17 em (PageMaker, 0126272) and 0.196 em (pdfTeX <c>-235</c> TJ glue,
    /// 500018), and #835's CMR10 gaps sit at 0.3 em. The old 0.25 em bar
    /// fused the pdfTeX lines ("andDEXaredoing").</summary>
    private const double WordGapEmFraction = 0.15;

    /// <summary>#2242: the most character spacing (<c>Tc</c>) read as tracking
    /// rather than blank: the old word bar, so declared tracking joins as it did
    /// before #2242. Letter-spaced display caps (0.48, 0.83 em) and Tc used to
    /// place glyphs (4.9, 15.8 em) sit above it and read as gaps, as in MuPDF and
    /// poppler.</summary>
    private const double MaxTrackingEm = 0.25;

    /// <summary>
    /// Decide, for each letter, whether a same-line word space should precede it.
    ///
    /// This is <b>width-independent</b> on purpose: it compares the glyph's
    /// origin-to-origin ADVANCE (from the content stream, always correct) to the
    /// line's median advance, rather than the width-based gap
    /// <c>cur.Left − prev.Right</c>. Some fonts report a near-zero glyph advance
    /// width (#833), which makes the width-based gap ≈ the full advance and fires
    /// a space between <i>every</i> letter ("w o r r y"). Comparing advances to a
    /// per-line median avoids that entirely: ordinary letters advance by ~the
    /// median (no space), a genuine word gap advances markedly more (space). A
    /// pair where either glyph is already whitespace is skipped — the real space
    /// glyph, appended verbatim, does the separating.
    /// </summary>
    private static bool[] ComputeWordSpaces(IReadOnlyList<Letter> letters)
    {
        var result = new bool[letters.Count];
        var advances = new List<double>();
        var widths = new List<double>();
        var ems = new List<double>();
        int i = 0;
        while (i < letters.Count)
        {
            // Extent of the current visual line (same segmentation as the callers).
            int end = i + 1;
            advances.Clear();
            widths.Clear();
            ems.Clear();
            widths.Add(GlyphWidth(letters[i]));
            ems.Add(DrawnEm(letters[i]));
            while (end < letters.Count && !WritingModeChanges(letters[end - 1], letters[end])
                   && SameLine(Frame(letters[end - 1]), Frame(letters[end])))
            {
                advances.Add(Advance(letters[end - 1], letters[end]));
                widths.Add(GlyphWidth(letters[end]));
                ems.Add(DrawnEm(letters[end]));
                end++;
            }

            double medianWidth = Median(widths);
            double medianAdvance = Median(advances);
            // #2242: the line's typical em, not its first glyph's: a drop cap or
            // a page number opening the line is not the body text's size.
            double lineEm = Median(ems);

            // When the font reports usable glyph widths, keep the original
            // width-based gap rule (unchanged for normal documents). Only
            // when widths are DEGENERATE (~0, #833) fall back to the
            // width-independent advance-vs-median rule.
            bool degenerateWidths = lineEm > 0 && medianWidth < 0.2 * lineEm;
            // Narrow glyphs that fill their advances have true widths, and it is the em that is wrong: a
            // Type 3 font whose glyphs are drawn in dots has no em to give. A letter is about half of one.
            if (degenerateWidths && medianAdvance > 0 && medianWidth > 0.8 * medianAdvance)
            {
                degenerateWidths = false;
                for (int n = 0; n < ems.Count; n++) ems[n] = 2 * medianWidth;
            }
            for (int k = i + 1; k < end; k++)
            {
                // A pair where either glyph is already whitespace is skipped — the
                // real space glyph, appended verbatim, does the separating (#833).
                if (IsSpaceGlyph(letters[k - 1].Value) || IsSpaceGlyph(letters[k].Value))
                    continue;

                // The pair's own em: the larger of the two, so a size change
                // inside a line (a drop cap, a superscript) never lowers the bar.
                double fontSize = Math.Max(ems[k - 1 - i], ems[k - i]);

                // #1203: a Latin→RTL boundary is a bidi RUN SEAM, not a word
                // gap between two adjacent painted glyphs. The caller already
                // re-ordered this sequence from visual to LOGICAL order
                // (ToLogicalOrder), so letters[k] — the RTL run's FIRST
                // logical glyph — is the glyph that was MIRROR-painted at
                // that run's visually-RIGHTMOST edge, not the one immediately
                // after letters[k-1]. Comparing letters[k-1] to letters[k]
                // directly measures the RTL run's whole width as "the gap"
                // and fabricates a space the source never had. The real
                // geometric neighbor is the RTL run's NEAR (leftmost) visual
                // edge, so find that run's extent and gap against it instead
                // — an abutting run still reads gap≈0 (no space), a real
                // producer-positioned gap still reads real (space, matching
                // plain LTR text's own gap rule below).
                //
                // An RTL→Latin seam (RTL-first mixed direction) is #785's
                // open whole-line-UBA gap, not this issue's — left at the
                // pre-existing no-space behavior rather than guessed at here.
                if (ContainsStrongRtl(letters[k - 1].Value) != ContainsStrongRtl(letters[k].Value))
                {
                    // #2607: inside a right-to-left line, a comma, a bracket or a number
                    // has its gap on its left, like the words around it.
                    if (RightToLeftGap(letters, k) is { } leftward)
                    {
                        result[k] = fontSize > 0 && leftward > WordGapEmFraction * fontSize;
                        continue;
                    }

                    if (!ContainsStrongRtl(letters[k].Value)) { result[k] = false; continue; }

                    var rtlRunEnd = k;
                    while (rtlRunEnd < end && ContainsStrongRtl(letters[rtlRunEnd].Value)) rtlRunEnd++;
                    double rtlRunNearEdge = double.PositiveInfinity;
                    for (int m = k; m < rtlRunEnd; m++)
                        rtlRunNearEdge = Math.Min(rtlRunNearEdge, Frame(letters[m]).Left);

                    var seamGap = rtlRunNearEdge - Frame(letters[k - 1]).Right;
                    result[k] = fontSize > 0 && seamGap > WordGapEmFraction * fontSize;
                    continue;
                }

                var pr = Frame(letters[k - 1]);
                var cr = Frame(letters[k]);
                if (degenerateWidths && medianAdvance > 0)
                {
                    result[k] = Advance(letters[k - 1], letters[k]) > medianAdvance * WordGapAdvanceFactor;
                }
                else
                {
                    // #835: a word space is a HORIZONTAL quantity, so judge the
                    // gap against a fraction of the em, not against the glyph
                    // HEIGHT. The old `0.5·lineHeight` bar (≈0.5em) sat above a
                    // normal word space, so tight-tracking lines with no real
                    // space glyph fused ("ForewordItisagreat"). Wide letters keep
                    // gap≈0 (their real rect abuts the next glyph), so this does
                    // not over-space. See WordGapEmFraction for the measured band.
                    // #2242: declared tracking (Tc) is not blank between words.
                    // A heading set with 2 Tc at 12 pt reads whole, as it did
                    // under the old 0.25 em bar, so a letter-spaced term an area
                    // redaction previews still names the term its carrier scrub
                    // removes (#1834). TJ kerning (pdfTeX word glue) is not Tc
                    // and stays. Past MaxTrackingEm the Tc is spacing out display
                    // caps or placing glyphs (MathType, tables: 0.5-16 em), and
                    // MuPDF and poppler both read the gap it leaves.
                    // Tracking under the bar cannot split a word by itself and is
                    // left in: PageMaker's 0.025 em per-glyph Tc would otherwise
                    // pull its 0.171 em word gaps under the bar (0126272).
                    var tracking = letters[k - 1].CharSpacingAfter;
                    var isTracking = tracking > WordGapEmFraction * fontSize && tracking <= MaxTrackingEm * fontSize;
                    var gap = Math.Max(cr.Left - pr.Right, pr.Left - cr.Right) - (isTracking ? tracking : 0);
                    result[k] = fontSize > 0 && gap > WordGapEmFraction * fontSize;
                }
            }
            i = end;
        }
        return result;
    }

    /// <summary>
    /// #2242: the glyph's rendered em, the scale every word-gap bar is a
    /// fraction of. <see cref="Letter.FontSize"/> is the <c>Tf</c> operand
    /// alone; under the <c>1 Tf</c> + <c>s 0 0 s Tm</c> idiom (PageMaker,
    /// InDesign, Acrobat OCR layers) it reads 1 while the glyph is s points
    /// tall, which turned a 0.25 em bar into 0.25 pt and split every tracked
    /// or kerned letter pair ("Fr om", "k u m u l a t i f"). The frame height
    /// is the walker's em cell through Tm × CTM. Same measure as the
    /// redaction matcher's <c>SizeAt</c>, so copy and redaction scale gaps alike.
    /// </summary>
    internal static double EmSize(Letter l)
    {
        var frame = Frame(l);
        return Math.Max(l.FontSize, Math.Abs(frame.Top - frame.Bottom));
    }

    /// <summary>
    /// The height a glyph is drawn at: <see cref="EmSize"/> without the <c>Tf</c> operand, which says
    /// nothing on a page that draws at size 220 and scales it by 0.05. There the bar was twenty times
    /// too high, and "requirements" came apart after its m.
    /// </summary>
    private static double DrawnEm(Letter l)
    {
        var frame = Frame(l);
        var height = Math.Abs(frame.Top - frame.Bottom);
        return height > 0 && !l.IsVerticalWriting ? height : EmSize(l);
    }

    private static double Advance(Letter a, Letter b) =>
        Math.Abs(Frame(b).Left - Frame(a).Left);

    private static double GlyphWidth(Letter l) =>
        Math.Abs(Frame(l).Right - Frame(l).Left);

    /// <summary>
    /// #1902: a glyph's rectangle in the frame of the line it is written along.
    /// The join helpers read X as "along the line, in reading order" and Y as
    /// "across lines, later lines lower". Horizontal writing is user space
    /// unchanged. A vertical-writing glyph (§9.7.4.3) advances DOWN a column
    /// and columns follow right-to-left, so its along-axis is −y and its
    /// across-axis is x: a column joins as one line and a new column breaks.
    /// A horizontal glyph a matrix turns is read along its turned line (#2008).
    /// The ONE line frame: the redaction matcher's line model reads glyphs in
    /// it too (#2011), so Find, copy and redaction agree on what a line is.
    /// </summary>
    internal static PdfRectangle Frame(Letter l)
    {
        var r = l.GlyphRectangle;
        return l.IsVerticalWriting ? new PdfRectangle(-r.Top, r.Left, -r.Bottom, r.Right) : LineFrame(l).Box;
    }

    /// <summary>
    /// #2242: a word break as MuPDF and poppler read one: more than
    /// <see cref="LooseWordGapEm"/> of the glyph size blank between two glyph
    /// frames (<see cref="Frame"/>) on one line. pdfTeX sets word space as TJ
    /// kerning (<c>[(and)-235(DEX)]TJ</c>, 0.235 em) with no space glyph, under
    /// every stricter word-gap rule here. Read only by the second, term-with-a-space
    /// pass of redaction matching and Find, which add matches and never take one.
    /// </summary>
    internal static bool IsLooseWordGap(PdfRectangle previous, PdfRectangle current, double size) =>
        size > 0 && current.Left - previous.Right > LooseWordGapEm * size;

    /// <summary>
    /// #2607: the blank between <c>letters[k - 1]</c> and <c>letters[k]</c> where the line
    /// runs right to left, or null where it does not. Letters are in logical order, so the
    /// next one lies to the LEFT. A number or a Latin word between right-to-left letters
    /// runs the other way, so the gap is measured from the near edge of the whole of it.
    /// </summary>
    internal static double? RightToLeftGap(IReadOnlyList<Letter> letters, int k)
    {
        var (prev, cur) = (letters[k - 1], letters[k]);
        var (prevRtl, curRtl) = (ContainsStrongRtl(prev.Value), ContainsStrongRtl(cur.Value));
        if (!prevRtl && !curRtl || !OneLine(k)) return null;

        var (a, b) = (Frame(prev).Normalize(), Frame(cur).Normalize());
        var (left, right) = (a.Left, b.Right);
        if (!prevRtl)
            for (var i = k - 2; i >= 0 && OneLine(i + 1) && !ContainsStrongRtl(letters[i].Value); i--)
                left = Math.Min(left, Frame(letters[i]).Normalize().Left);
        else
            // A vowel point sits inside the letter before it, whose own edge counts.
            for (var i = k - 1; i > 0 && OneLine(i) && IsNonSpacingMark(letters[i].Value); i--)
                left = Math.Min(left, Frame(letters[i - 1]).Normalize().Left);
        if (!curRtl)
            for (var i = k + 1; i < letters.Count && OneLine(i) && !ContainsStrongRtl(letters[i].Value); i++)
                right = Math.Max(right, Frame(letters[i]).Normalize().Right);

        var leftward = curRtl ? b.Left < left : right < a.Right;
        return leftward ? left - right : null;

        bool OneLine(int i) => !WritingModeChanges(letters[i - 1], letters[i])
            && SameLine(Frame(letters[i - 1]), Frame(letters[i]));
    }

    /// <summary>#2607: whether page text puts a space before <c>letters[k]</c> in a line that runs right to left.</summary>
    internal static bool IsRightToLeftWordGap(IReadOnlyList<Letter> letters, int k) =>
        !IsSpaceGlyph(letters[k - 1].Value) && !IsSpaceGlyph(letters[k].Value)
        && RightToLeftGap(letters, k) is { } gap
        && gap > WordGapEmFraction * Math.Max(EmSize(letters[k - 1]), EmSize(letters[k]));

    private static bool IsNonSpacingMark(string value) =>
        value.Length > 0 && value.All(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark);

    /// <summary>The fraction of the glyph size <see cref="IsLooseWordGap"/> reads as a word break.</summary>
    internal const double LooseWordGapEm = 0.1;

    /// <summary>
    /// The indices of <paramref name="letters"/> (one word, in order) that a
    /// <see cref="IsLooseWordGap"/> separates from the letter before them.
    /// </summary>
    internal static List<int> LooseWordBreaks(IReadOnlyList<Letter> letters)
    {
        var breaks = new List<int>();
        for (var k = 1; k < letters.Count; k++)
        {
            var (prev, cur) = (letters[k - 1], letters[k]);
            if (WritingModeChanges(prev, cur)) continue;
            var (a, b) = (Frame(prev).Normalize(), Frame(cur).Normalize());
            var size = Math.Max(Math.Max(prev.FontSize, a.Height), Math.Max(cur.FontSize, b.Height));
            if (IsLooseWordGap(a, b, size) || RightToLeftGap(letters, k) > LooseWordGapEm * size) breaks.Add(k);
        }
        return breaks;
    }

    /// <summary>Glyphs in different writing modes never share a line: their
    /// frames measure different page axes and can coincide by accident. Nor do
    /// glyphs advancing in different directions (#2008).</summary>
    internal static bool WritingModeChanges(Letter a, Letter b) =>
        a.IsVerticalWriting != b.IsVerticalWriting || DirectionChanges(a, b);

    /// <summary>Below this |sin| (and with a positive cos) a glyph's advance is
    /// user-space +x: upright, read in user space exactly as before #2008.</summary>
    private const double TurnedSineTolerance = 1e-3;

    /// <summary>Two turned glyphs share a direction within this many radians.
    /// Glyphs of one string share Tm exactly; at 1000 pt from the origin the
    /// frames of two glyphs this far apart in angle differ by 0.1 pt.</summary>
    internal const double SameDirectionTolerance = 1e-4;

    /// <summary>
    /// #2008: a horizontal-writing glyph whose advance a matrix turns off
    /// user-space +x (Tm or CTM rotation, or a negative Th). Vertical writing
    /// has its own frame (#1902) and is never "turned".
    /// </summary>
    internal static bool IsTurned(Letter l) =>
        // Upright text carries exactly 0 (atan2(0, +x)): skip the trigonometry
        // on the per-glyph join path #600/#966 tuned.
        l.BaselineAngle != 0 &&
        !l.IsVerticalWriting &&
        (Math.Abs(Math.Sin(l.BaselineAngle)) > TurnedSineTolerance || Math.Cos(l.BaselineAngle) < 0);

    /// <summary>#2008: an upright glyph and a turned one, or two turned glyphs
    /// with different directions, are on different lines.</summary>
    internal static bool DirectionChanges(Letter a, Letter b)
    {
        bool at = IsTurned(a), bt = IsTurned(b);
        if (!at && !bt) return false;
        if (at != bt) return true;
        var d = Math.Abs(Math.IEEERemainder(a.BaselineAngle - b.BaselineAngle, 2 * Math.PI));
        return d > SameDirectionTolerance;
    }

    /// <summary>
    /// #2008: a horizontal glyph's box in the frame of the line it is written
    /// along, and its baseline in that frame. X runs along the advance, Y
    /// across it: user space turned back by <see cref="Letter.BaselineAngle"/>.
    /// An upright glyph (and every vertical-writing glyph, which
    /// <see cref="Frame"/> handles) is its <see cref="Letter.GlyphRectangle"/>
    /// and <see cref="Letter.StartY"/> unchanged, so upright text groups
    /// exactly as before. A turned glyph's extent along the line is its
    /// advance (<see cref="Letter.Width"/>); its extent across is the cell
    /// height, recovered from the user-space bounding box of the turned cell.
    /// </summary>
    internal static (PdfRectangle Box, double Baseline) LineFrame(Letter l)
    {
        if (!IsTurned(l))
            return (l.GlyphRectangle, l.StartY);

        double c = Math.Cos(l.BaselineAngle), s = Math.Sin(l.BaselineAngle);
        double ac = Math.Abs(c), az = Math.Abs(s);
        var r = l.GlyphRectangle;
        double boxW = Math.Abs(r.Right - r.Left), boxH = Math.Abs(r.Top - r.Bottom);
        double w = Math.Abs(l.Width);
        // The cell is w along the advance and h across it, so its bounding box
        // is (w·|c| + h·|s|) wide and (w·|s| + h·|c|) tall. Solve on the axis
        // the height dominates.
        double h = az >= ac ? (boxW - w * ac) / az : (boxH - w * az) / ac;
        if (!(h > 1e-6)) h = Math.Max(Math.Min(boxW, boxH), 1e-3);

        var (u, v) = IntoLineFrame(l.BaselineAngle, l.StartX, l.StartY);
        return (new PdfRectangle(u, v, u + w, v + h), v);
    }

    /// <summary>A user-space point in the frame of a line advancing along
    /// <paramref name="angle"/>: user space turned back by that angle.</summary>
    internal static (double U, double V) IntoLineFrame(double angle, double x, double y)
    {
        double c = Math.Cos(angle), s = Math.Sin(angle);
        return (c * x + s * y, -s * x + c * y);
    }

    /// <summary>
    /// #2055: a glyph's box in the frame of a line advancing along
    /// <paramref name="angle"/>. A glyph written along that same direction is
    /// its own turned cell (<see cref="LineFrame"/>); any other glyph is the
    /// bounding box of its user-space box turned into the frame, which holds
    /// the whole glyph and errs toward overlap.
    /// </summary>
    internal static PdfRectangle BoxInLineFrame(Letter l, double angle)
    {
        if (IsTurned(l) && Math.Abs(Math.IEEERemainder(l.BaselineAngle - angle, 2 * Math.PI)) <= SameDirectionTolerance)
            return LineFrame(l).Box;

        var r = l.GlyphRectangle.Normalize();
        double minU = double.MaxValue, minV = double.MaxValue, maxU = double.MinValue, maxV = double.MinValue;
        foreach (var (x, y) in new[] { (r.Left, r.Bottom), (r.Right, r.Bottom), (r.Left, r.Top), (r.Right, r.Top) })
        {
            var (u, v) = IntoLineFrame(angle, x, y);
            minU = Math.Min(minU, u); maxU = Math.Max(maxU, u);
            minV = Math.Min(minV, v); maxV = Math.Max(maxV, v);
        }
        return new PdfRectangle(minU, minV, maxU, maxV);
    }

    private static bool SameLine(Letter a, Letter b) => SameLine(a.GlyphRectangle, b.GlyphRectangle);

    private static bool SameLine(PdfRectangle ar, PdfRectangle br)
    {
        var aCy = (ar.Bottom + ar.Top) * 0.5;
        var bCy = (br.Bottom + br.Top) * 0.5;
        var ah = ar.Top - ar.Bottom;
        var bh = br.Top - br.Bottom;
        var lineHeight = Math.Min(ah, bh);
        if (Math.Abs(aCy - bCy) <= 0.5 * lineHeight) return true;
        // A subscript's centre sits lower than half the smaller height, but its
        // box still overlaps the letters beside it (#2774).
        return Math.Min(ah, bh) < 0.9 * Math.Max(ah, bh)
            && ar.Bottom < br.Top && br.Bottom < ar.Top;
    }

    private static bool IsSpaceGlyph(string v) =>
        string.IsNullOrEmpty(v) || char.IsWhiteSpace(v[0]);

    /// <summary>One rectangle per line run of the selected glyphs (#2009); see the body.</summary>
    internal static IReadOnlyList<PdfRectangle> LineRectangles(IReadOnlyList<Letter> letters)
    {
        // #2009: one rectangle per line run of the selected glyphs, so text markup writes one
        // quad per line instead of the whole selection's bounding box. A line is a run of
        // consecutive glyphs whose pen stays on one baseline: the step to the next glyph moves
        // less than half a font size ACROSS the line's axis. The axis is the one the first
        // real step of the line moved along, so text turned in user space (a /Rotate page whose
        // text matrix turns the other way) groups by its own baseline, not by page y.
        var result = new List<PdfRectangle>();
        if (letters.Count == 0)
            return result;

        PdfRectangle current = EffectiveHighlightRect(letters, 0);
        int axis = -1; // 0 = the line runs along x, 1 = along y, -1 = not yet known
        for (int i = 1; i < letters.Count; i++)
        {
            var prev = letters[i - 1];
            var l = letters[i];
            double dx = l.StartX - prev.StartX, dy = l.StartY - prev.StartY;
            bool moved = Math.Abs(dx) > 1e-6 || Math.Abs(dy) > 1e-6;
            int stepAxis = axis >= 0 ? axis : (Math.Abs(dx) >= Math.Abs(dy) ? 0 : 1);
            double across = stepAxis == 0 ? Math.Abs(dy) : Math.Abs(dx);
            double halfFont = 0.5 * Math.Max(1, Math.Abs(prev.FontSize));

            var rect = EffectiveHighlightRect(letters, i);
            if (moved && across > halfFont)
            {
                result.Add(current);
                current = rect;
                axis = -1;
                continue;
            }

            if (moved && axis < 0)
                axis = stepAxis;
            current = new PdfRectangle(
                Math.Min(current.Left, rect.Left), Math.Min(current.Bottom, rect.Bottom),
                Math.Max(current.Right, rect.Right), Math.Max(current.Top, rect.Top));
        }
        result.Add(current);
        return result;
    }

    /// <summary>
    /// The glyph rectangle to DRAW A SELECTION HIGHLIGHT with — widened to the
    /// glyph's advance when the reported width is degenerate (#833). Some fonts
    /// report a near-zero glyph advance width, which would paint an invisible
    /// ~0-wide sliver; the origin-to-origin advance to the next same-line glyph
    /// (ground-truth position, always correct) is the real visual extent. Only
    /// degenerate widths are overridden — a normal width passes through
    /// unchanged — and the substitute is capped at the font size so a trailing
    /// word gap or line end does not over-paint. Reading direction is preserved.
    /// </summary>
    internal static PdfRectangle EffectiveHighlightRect(IReadOnlyList<Letter> letters, int i)
    {
        var l = letters[i];
        var g = l.GlyphRectangle;
        double width = Math.Abs(g.Right - g.Left);
        double fontSize = l.FontSize > 0 ? l.FontSize : Math.Abs(g.Top - g.Bottom);

        if (fontSize <= 0 || width >= 0.2 * fontSize)
            return g; // width looks real — leave it alone

        double advance = 0;
        if (i + 1 < letters.Count && SameLine(l, letters[i + 1]))
            advance = Math.Abs(letters[i + 1].GlyphRectangle.Left - g.Left);

        double effective = advance > 0 ? Math.Min(advance, fontSize) : Math.Max(fontSize * 0.5, width);
        double right = g.Right >= g.Left ? g.Left + effective : g.Left - effective;
        return new PdfRectangle(g.Left, g.Bottom, right, g.Top);
    }

    // ── Smart whitespace: paragraph + list awareness ─────────────────────────

    /// <summary>Paragraph break when the inter-line gap exceeds this multiple of
    /// the block's typical (median) leading. Conservative on purpose — a value
    /// near 1.0 would split every slightly-loose line.</summary>
    private const double ParagraphGapFactor = 1.6;

    /// <summary>An indent is only recognised (for list nesting) when the line's
    /// left edge sits this many median-glyph-widths right of the block's left
    /// margin. Keeps ordinary ragged left edges from reading as nesting.</summary>
    private const double IndentUnitFactor = 2.0;

    /// <summary>
    /// One visual line distilled from the letter run: its joined text (built
    /// with the same word-spacing rule as line-faithful mode, so word spacing
    /// never regresses), left edge, vertical centre and glyph height.
    /// </summary>
    private readonly record struct JoinLine(string Text, double Left, double CentreY, double Height);

    /// <summary>
    /// <see cref="WhitespaceMode.Smart"/>: line-faithful word spacing, plus a
    /// blank line at detected paragraph breaks and preserved indentation for
    /// bullet/number list items. Wrapped lines are NOT reflowed. The heuristics
    /// and their failure modes are documented and measured in
    /// <c>docs/copy-whitespace-reliability.md</c>.
    /// </summary>
    private static string JoinSmart(IReadOnlyList<Letter> letters, IReadOnlyList<Letter> pageLetters)
    {
        var lines = BuildLines(letters);
        if (lines.Count <= 1)
            return lines.Count == 0 ? string.Empty : lines[0].Text;

        // Typical leading = median of consecutive line-centre deltas (PDF Y-up:
        // reading order runs top→bottom, so centres descend and deltas are
        // positive). Robust to the odd large gap.
        var deltas = new List<double>(lines.Count - 1);
        for (int i = 1; i < lines.Count; i++)
        {
            var d = lines[i - 1].CentreY - lines[i].CentreY;
            if (d > 0) deltas.Add(d);
        }
        double medianLeading = Median(deltas);

        // Block left margin = the smallest left edge; indentation is measured
        // relative to it. Indent unit derives from the median glyph height as a
        // stand-in for character width (avoids a second pass over glyphs).
        double leftMargin = double.PositiveInfinity;
        double medianHeight = Median(lines.Select(l => l.Height).ToList());
        foreach (var l in lines)
            if (l.Left < leftMargin) leftMargin = l.Left;
        double indentUnit = Math.Max(medianHeight * 0.5, 1.0);

        var sb = new System.Text.StringBuilder();
        AppendLine(sb, lines[0], leftMargin, indentUnit);
        for (int i = 1; i < lines.Count; i++)
        {
            var prev = lines[i - 1];
            var cur = lines[i];
            bool curIsList = TryGetListMarker(cur.Text, out _);
            var gap = prev.CentreY - cur.CentreY;

            // List items stay tight on their own lines (never blank-separated),
            // so a multi-item list copies as a contiguous list. Otherwise a gap
            // meaningfully larger than the typical leading is a paragraph break.
            if (curIsList)
                sb.Append('\n');
            else if (medianLeading > 0 && gap > medianLeading * ParagraphGapFactor)
                sb.Append("\n\n");
            else
                sb.Append('\n');

            AppendLine(sb, cur, leftMargin, indentUnit);
        }
        return LineEndHyphens.Join(sb.ToString(), () => LatinLigatures.Fold(JoinLineFaithful(pageLetters)));
    }

    /// <summary>Append one line's text, prefixing preserved indentation (two
    /// spaces per indent level) when the line is a list item sitting right of
    /// the block margin. Non-list lines are emitted flush so ordinary prose is
    /// unindented.</summary>
    private static void AppendLine(
        System.Text.StringBuilder sb, JoinLine line, double leftMargin, double indentUnit)
    {
        if (TryGetListMarker(line.Text, out _))
        {
            int level = (int)Math.Round((line.Left - leftMargin) / (indentUnit * IndentUnitFactor));
            if (level < 0) level = 0;
            if (level > 4) level = 4;
            if (level > 0) sb.Append(' ', level * 2);
        }
        sb.Append(line.Text);
    }

    /// <summary>
    /// Group a reading-ordered letter run into visual lines, joining glyphs
    /// within a line with the line-faithful word-spacing rule. A new line begins
    /// on the same vertical-centre change line-faithful mode breaks on, so the
    /// line segmentation is identical — Smart mode only decides the SEPARATOR
    /// between these lines.
    /// </summary>
    private static List<JoinLine> BuildLines(IReadOnlyList<Letter> letters)
    {
        var result = new List<JoinLine>();
        var sb = new System.Text.StringBuilder();
        double left = double.PositiveInfinity;
        double sumCy = 0, sumH = 0;
        int count = 0;

        void Flush()
        {
            if (count == 0) return;
            result.Add(new JoinLine(sb.ToString(), left, sumCy / count, sumH / count));
            sb.Clear();
            left = double.PositiveInfinity;
            sumCy = 0; sumH = 0; count = 0;
        }

        var spaceBefore = ComputeWordSpaces(letters);
        var isLeftToRight = !letters.Any(l => ContainsStrongRtl(l.Value));
        for (int i = 0; i < letters.Count; i++)
        {
            var cur = Frame(letters[i]);
            var curCy = (cur.Bottom + cur.Top) * 0.5;
            var curH = cur.Top - cur.Bottom;
            if (i > 0)
            {
                var prev = Frame(letters[i - 1]);
                var lineHeight = Math.Min(prev.Top - prev.Bottom, cur.Top - cur.Bottom);
                if (WritingModeChanges(letters[i - 1], letters[i]) || !SameLine(prev, cur)
                    // From a note in the margin back to the text beside it (#2794).
                    || (isLeftToRight && prev.Left - cur.Right > 5 * lineHeight && !string.IsNullOrWhiteSpace(letters[i].Value)))
                    Flush();
                else if (spaceBefore[i])
                    sb.Append(' ');
            }
            sb.Append(letters[i].Value);
            if (cur.Left < left) left = cur.Left;
            sumCy += curCy; sumH += curH; count++;
        }
        Flush();
        return result;
    }

    /// <summary>
    /// True when <paramref name="text"/> begins (after leading spaces) with a
    /// recognised list marker: a bullet (•, ·, ‣, ◦, -, –, —, *) or an ordinal
    /// (<c>N.</c>, <c>N)</c>, <c>a.</c>, <c>a)</c>) followed by whitespace. The
    /// matched marker is returned. This is a lexical guess — see the reliability
    /// doc for where it mis-fires (e.g. a sentence opening with a hyphen, a
    /// table cell that starts with a number).
    /// </summary>
    internal static bool TryGetListMarker(string text, out string marker)
    {
        marker = string.Empty;
        if (string.IsNullOrEmpty(text)) return false;
        int i = 0;
        while (i < text.Length && text[i] == ' ') i++;
        if (i >= text.Length) return false;

        char c = text[i];
        // Single-glyph bullet markers, must be followed by a space/end.
        const string bullets = "•·‣◦*⁃∙-–—";
        if (bullets.Contains(c))
        {
            if (i + 1 >= text.Length || text[i + 1] == ' ')
            {
                marker = c.ToString();
                return true;
            }
            return false;
        }

        // Ordinal markers: 1-3 digits or a single letter, then '.' or ')' then
        // whitespace/end. "1." / "12)" / "a." / "iv)" (roman falls under letters
        // only as a single char — kept deliberately narrow).
        int start = i;
        if (char.IsDigit(c))
        {
            int digits = 0;
            while (i < text.Length && char.IsDigit(text[i]) && digits < 3) { i++; digits++; }
        }
        else if (char.IsLetter(c) && (i + 1 < text.Length && (text[i + 1] == '.' || text[i + 1] == ')')))
        {
            i++; // single-letter ordinal
        }
        else
        {
            return false;
        }
        if (i < text.Length && (text[i] == '.' || text[i] == ')'))
        {
            i++;
            if (i >= text.Length || text[i] == ' ')
            {
                marker = text.Substring(start, i - start);
                return true;
            }
        }
        return false;
    }

    /// <summary>Median of a value list (0 when empty). Sorts a copy.</summary>
    private static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(v => v).ToList();
        return sorted[sorted.Count / 2];
    }

    // ── RTL selection + multi-column awareness (#373) ────────────────────────

    /// <summary>
    /// Result of resolving a drag selection: the letters to HIGHLIGHT, in
    /// visual (left-to-right) order so their glyph rectangles are drawn as
    /// the user sees them, and the copied TEXT in logical reading order.
    /// <c>TextLetters</c> are the letters that text was joined from, in its order.
    /// </summary>
    internal readonly record struct SelectionResult(
        List<Letter> VisualRange, string Text, IReadOnlyList<Letter> TextLetters);

    /// <summary>
    /// Resolve a drag from <paramref name="anchor"/> to <paramref name="focus"/>
    /// into the highlight rectangles and the copied text (#373). The highlight
    /// follows visual order (contiguous glyph rects, including within an RTL
    /// run), while the text is re-ordered to logical reading order so Arabic/
    /// Hebrew comes out the way it is read, not the way it is painted.
    /// <paramref name="readingOrdered"/> is <see cref="SortReadingOrder"/>'s
    /// visual output; <paramref name="logicalPageLetters"/> is the page's
    /// letter sequence from Excise.Core (already in logical order via its bidi
    /// reorderer, #632).
    /// </summary>
    internal static SelectionResult BuildSelection(
        IReadOnlyList<Letter> readingOrdered,
        IReadOnlyList<Letter> logicalPageLetters,
        Letter anchor, Letter focus,
        double columnGapThreshold,
        WhitespaceMode whitespaceMode = WhitespaceMode.Smart)
    {
        var visualRange = ColumnAwareRange(readingOrdered, anchor, focus, columnGapThreshold);
        var logical = ToLogicalOrder(visualRange, logicalPageLetters);
        var read = ActualTextReading.Read(logical);
        return new SelectionResult(visualRange, JoinText(read, whitespaceMode, logicalPageLetters), read);
    }

    /// <summary>
    /// The letters of <paramref name="pageLetters"/> that <paramref name="strategy"/>
    /// removes from <paramref name="area"/>, in the logical reading order a drag
    /// selection copies them in (#1834). A redaction mark's preview is this text,
    /// and the preview is the term list the carrier scrub removes.
    /// </summary>
    internal static List<Letter> SelectInRectangle(
        IReadOnlyList<Letter> pageLetters, PdfRectangle area, GlyphRemovalStrategy strategy)
    {
        // Tables keep the column order here: the lines of this text are the terms redaction looks for.
        var selected = SortReadingOrder(pageLetters, ReadingOrderStrategy.ColumnAware, tablesByRow: false)
            .Where(l => strategy.Selects(l.GlyphRectangle, area))
            .ToList();
        return ToLogicalOrder(selected, pageLetters);
    }

    /// <summary>
    /// Re-order a visually-selected letter run into logical reading order for
    /// copy/extraction (#373). The selection is built visually so the on-screen
    /// highlight rectangles stay contiguous, but copied RTL text must read in
    /// logical order. This does NOT re-run bidi: it reuses the order Excise.Core
    /// already produced (<see cref="PdfPage"/> letters were reordered by the
    /// extractor's bidi pass, #632) by sorting each line's selected letters on
    /// their index in <paramref name="logicalPageLetters"/>. Selections with no
    /// strong-RTL glyph short-circuit unchanged, so pure-LTR copy is provably
    /// untouched.
    /// </summary>
    internal static List<Letter> ToLogicalOrder(
        IReadOnlyList<Letter> selected, IReadOnlyList<Letter> logicalPageLetters)
    {
        if (selected.Count <= 1) return selected.ToList();

        bool anyRtl = false;
        foreach (var l in selected)
            if (ContainsStrongRtl(l.Value)) { anyRtl = true; break; }
        if (!anyRtl) return selected.ToList();

        var logicalIndex = new Dictionary<Letter, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < logicalPageLetters.Count; i++)
            logicalIndex[logicalPageLetters[i]] = i;

        var lines = GroupIntoLines(selected, byDrawnSize: true);
        lines.Sort((a, b) => LineCentreY(b).CompareTo(LineCentreY(a)));

        var result = new List<Letter>(selected.Count);
        foreach (var line in lines)
        {
            line.Sort((a, b) =>
            {
                var ia = logicalIndex.TryGetValue(a, out var va) ? va : int.MaxValue;
                var ib = logicalIndex.TryGetValue(b, out var vb) ? vb : int.MaxValue;
                if (ia != ib) return ia.CompareTo(ib);
                return a.GlyphRectangle.Left.CompareTo(b.GlyphRectangle.Left);
            });
            result.AddRange(line);
        }
        return result;
    }

    /// <summary>
    /// <see cref="RangeBetween"/> with bounded column-gutter awareness (#373):
    /// when both endpoints sit in the same column band, letters that fall in a
    /// DIFFERENT column band (an adjacent column sharing an intervening line's
    /// Y-band) are dropped, so a column-local drag does not vacuum up the
    /// neighbouring column. Cross-column selections (endpoints in different
    /// bands) are left as the plain range — full multi-column reading order is
    /// deferred to #774. Columns are detected as maximal horizontal gaps wider
    /// than <paramref name="columnGapThreshold"/>. A table the drag enters, leaves or passes over
    /// keeps all its columns (#2750); only a drag within one column of one table leaves the others out.
    /// </summary>
    internal static List<Letter> ColumnAwareRange(
        IReadOnlyList<Letter> ordered, Letter anchor, Letter focus, double columnGapThreshold)
    {
        var range = RangeBetween(ordered, anchor, focus);
        if (range.Count == 0 || columnGapThreshold <= 0 || double.IsInfinity(columnGapThreshold))
            return range;

        var bandOf = ComputeColumnBands(ordered, columnGapThreshold);
        if (!bandOf.TryGetValue(anchor, out var anchorBand) ||
            !bandOf.TryGetValue(focus, out var focusBand) ||
            anchorBand != focusBand)
            return range;

        bool InBand(Letter l) => bandOf.TryGetValue(l, out var band) && band == anchorBand;
        if (range.TrueForAll(InBand)) return range;

        var tables = TableRows.Find(ordered, columnGapThreshold);
        var ownTable = tables.TryGetValue(anchor, out var from) && tables.TryGetValue(focus, out var to) && from == to
            ? from
            : -1;
        return range.Where(l => InBand(l) || (tables.TryGetValue(l, out var table) && table != ownTable)).ToList();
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
    private static Dictionary<Letter, int> ComputeColumnBands(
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

    /// <summary>
    /// True when <paramref name="value"/> contains a strong right-to-left
    /// scalar (Hebrew/Arabic/Syriac blocks and their presentation forms,
    /// excluding the Arabic-Indic digit ranges which are bidi-weak). This is a
    /// codepoint-range test, not a bidi implementation — it only gates whether
    /// the logical re-order in <see cref="ToLogicalOrder"/> needs to run. Ranges
    /// mirror Excise.Core's reorderer (#632/#373).
    /// </summary>
    internal static bool ContainsStrongRtl(string? value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        foreach (var c in value)
        {
            if (c >= '\u0660' && c <= '\u0669') continue; // Arabic-Indic digits (weak)
            if (c >= '\u06F0' && c <= '\u06F9') continue; // Extended Arabic-Indic digits (weak)
            if ((c >= '\u0590' && c <= '\u08FF') ||       // Hebrew … Arabic Extended
                (c >= '\uFB1D' && c <= '\uFB4F') ||       // Hebrew presentation forms
                (c >= '\uFB50' && c <= '\uFDFF') ||       // Arabic presentation forms A
                (c >= '\uFE70' && c <= '\uFEFF'))         // Arabic presentation forms B
                return true;
        }
        return false;
    }
}

/// <summary>
/// One visual line of joined text (#2477): its text and the union of its glyph
/// rectangles in content-stream space.
/// </summary>
/// <param name="Text">The line as <see cref="TextSelectionEngine.JoinText(IReadOnlyList{Letter})"/> spells it.</param>
/// <param name="Bounds">The line's glyphs' bounding box, content-stream points.</param>
internal readonly record struct TextLine(string Text, PdfRectangle Bounds);

/// <summary>
/// Text that stands for a group of glyphs in <see cref="TextSelectionEngine.JoinLines"/> (#2468).
/// The instance, not the text, identifies the group.
/// </summary>
internal sealed class TextReplacement(string text)
{
    /// <summary>What the glyphs really say.</summary>
    public string Text { get; } = text;
}
