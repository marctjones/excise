using Excise.Core.Graphics;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Core.Text;

/// <summary>
/// Reading order of a page's letters: simple geometric order, column-aware
/// order, and the narrower whole-page order <c>PdfPage.Text</c> uses.
/// </summary>
internal static class PageReadingOrder
{
    // Whole-page ordering needs stronger evidence than a drag selection. Six
    // scattered form-grid rows can manufacture apparent gutters while still
    // having no objective reading order (#947). Eight clustered lines is the
    // first bounded shape that requires repeated structure beyond that case.
    internal const int MinimumStructuredPageLines = 8;
    internal const int MinimumStructuredPageLetters = 64;
    internal const int MinimumPairedProseLines = 8;

    private static readonly List<double> EmptyBoundaries = new();

    /// <summary>
    /// Letters are returned by Excise.Core.Text in glyph-emit order. To
    /// produce a meaningful selection range we re-sort into reading order.
    /// Uses the <see cref="ReadingOrderStrategy.ColumnAware"/> strategy — the
    /// highest-quality copy default (#774). Overload kept parameterless so
    /// every existing call site inherits the new default.
    /// </summary>
    internal static List<Letter> SortReadingOrder(IEnumerable<Letter> letters)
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
    internal static List<Letter> SortReadingOrder(IEnumerable<Letter> letters, ReadingOrderStrategy strategy)
        => SortReadingOrder(letters, strategy, tablesByRow: true);

    /// <param name="tablesByRow">
    /// Whether <see cref="ReadingOrderStrategy.ColumnAware"/> reads tables row by row (#2770).
    /// </param>
    internal static List<Letter> SortReadingOrder(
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
        if (all.Any(LetterGeometry.IsTurned))
        {
            upright = all.Where(letter => !LetterGeometry.IsTurned(letter)).ToList();
            turned = all.Where(LetterGeometry.IsTurned).ToList();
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
    /// scattered form grids retain producer order. <see cref="CopiedTextJoin.JoinText(IReadOnlyList{Letter}, WhitespaceMode)"/>
    /// supplies geometric spaces and line breaks in either case.
    /// </summary>
    internal static List<Letter> SortPageTextOrder(IEnumerable<Letter> letters)
    {
        var all = letters as IReadOnlyList<Letter> ?? letters.ToList();
        // Reuse the boundaries the classifier already computed instead of
        // deriving them a second time (#966). DetectColumnBoundaries is not
        // cheap — it groups every letter into lines and sweeps them — and
        // running it twice per page was pure duplicate work, invisible because
        // both calls return the same answer.
        return DeterminePageTextOrder(all, out var boundaries) == TextSelectionEngine.PageTextOrderStrategy.ColumnAware
            ? SortStructuredPageText(all, boundaries)
            : all.ToList();
    }

    /// <summary>
    /// Classify whether whole-page geometry is strong enough to override the
    /// PDF producer's content-stream order. Kept separate so corpus fixtures
    /// can pin the verdict independently of the final joined string.
    /// </summary>
    internal static TextSelectionEngine.PageTextOrderStrategy DeterminePageTextOrder(
        IReadOnlyList<Letter> letters, out List<double> boundaries)
    {
        boundaries = EmptyBoundaries;
        if (letters.Count < MinimumStructuredPageLetters)
            return TextSelectionEngine.PageTextOrderStrategy.RawStream;

        // Core has already restored logical order inside RTL runs. A visual
        // left-to-right page sort would undo that work. Vertical writing has
        // the same axis mismatch, so both stay in logical producer order.
        if (letters.Any(letter => LetterGeometry.ContainsStrongRtl(letter.Value)) ||
            letters.Any(letter => letter.IsVerticalWriting))
        {
            return TextSelectionEngine.PageTextOrderStrategy.RawStream;
        }

        var visualLines = GroupIntoLines(letters);
        if (visualLines.Count < MinimumStructuredPageLines)
            return TextSelectionEngine.PageTextOrderStrategy.RawStream;

        // Whole-page reordering is deliberately narrower than selection
        // ordering. One stable gutter plus repeated prose on both sides
        // excludes tables, form grids, and mixed/nested layouts. Repeated
        // right-to-left crossings prove the producer actually interleaved the
        // columns; an already column-major stream needs no intervention.
        boundaries = ColumnLayout.DetectColumnBoundaries(letters, visualLines);
        if (boundaries.Count != 1)
            return TextSelectionEngine.PageTextOrderStrategy.RawStream;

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
            return TextSelectionEngine.PageTextOrderStrategy.RawStream;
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
            ? TextSelectionEngine.PageTextOrderStrategy.ColumnAware
            : TextSelectionEngine.PageTextOrderStrategy.RawStream;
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
            ordered.Any(letter => LetterGeometry.ContainsStrongRtl(letter.Value)))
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
        var boundaries = knownBoundaries ?? ColumnLayout.DetectColumnBoundaries(letters);
        if (boundaries.Count == 0) return letters.ToList();

        var lines = GroupPageRunsIntoLines(BuildPageTextRuns(letters));
        var visualLines = GroupIntoLines(letters);
        var spanning = ColumnLayout.FindSpanningLineGlyphs(
            visualLines,
            letters.Min(letter => letter.GlyphRectangle.Left),
            letters.Max(letter => letter.GlyphRectangle.Right),
            ColumnLayout.EstimateColumnGap(letters));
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
        if (!LetterGeometry.SameLine(previous, current)) return false;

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
            !string.IsNullOrWhiteSpace(l.Value) && Math.Abs(l.StartY - space.StartY) > 0.1 * LetterGeometry.EmSize(l)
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
        var gutterThreshold = ColumnLayout.EstimateColumnGap(all);
        var tables = tablesByRow ? TableRows.Find(all, gutterThreshold) : [];
        if (tablesByRow && tables.Count == 0 && MarginNotes.TrySort(all, rest => SortColumnAware(rest, tablesByRow)) is { } withNotes)
            return withNotes;
        var boundaries = ColumnLayout.DetectColumnBoundaries(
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
        var spanning = ColumnLayout.FindSpanningLineGlyphs(lines, minX, maxX, gutterThreshold);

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
        double SizeOf(Letter l) => byDrawnSize && l.FontSize <= 1 ? LetterGeometry.EmSize(l) : l.FontSize;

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
    internal static void AttachSmallerScripts(List<List<Letter>> lines, Func<Letter, double> sizeOf)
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

    internal static double LineCentreY(List<Letter> line)
    {
        var r = line[0].GlyphRectangle;
        return (r.Bottom + r.Top) * 0.5;
    }
}
