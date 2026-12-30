using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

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
internal sealed class PageLines
{
    /// <summary>The page's letters as the page holds them, every overprinted copy included.</summary>
    public IReadOnlyList<Letter> Letters { get; }

    /// <summary>The letters with overprinted copies collapsed, in stream order.</summary>
    public List<Letter> View { get; }

    /// <summary>Per view letter, the first original letter it stands for.</summary>
    public List<int> SpanStart { get; }

    /// <summary>Per view letter, the last original letter it stands for.</summary>
    public List<int> SpanEnd { get; }

    /// <summary>Every view letter, in stream order.</summary>
    public int[] StreamOrder { get; }

    /// <summary>#1883: the view letters of each block, line after line, that
    /// wraps between lines the stream does not draw one after the other.</summary>
    public List<int[]> OffStreamBlocks { get; } = new();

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
        Letters = letters;
        // #1047: the one overprint rule page text and words read too. A view
        // only: every original stamp of a matched letter is removed.
        (View, SpanStart, SpanEnd) = OverprintedGlyphs.Collapse(letters);
        StreamOrder = Enumerable.Range(0, View.Count).ToArray();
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

        LinkWraps();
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
    private void LinkWraps()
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
        // Joined once, at the end: a page can have thousands of runs on one line.
        var joined = new List<(int First, int Last)>(runs.Count);
        var gaps = new List<(int Line, int End)>();
        for (var r = 0; r < runs.Count; r++)
        {
            if (jumped[r] && joined.Count > 0 && !HeadsAColumn(r))
            {
                gaps.Add((joined.Count - 1, runs[r].Start - 1));
                joined[^1] = joined[^1] with { Last = r };
            }
            else
                joined.Add((r, r));
        }
        var lines = joined.ConvertAll(line => line.First == line.Last
            ? runs[line.First]
            : LineOf(runs[line.First].Start, runs[line.Last].End, runs[line.First].First, runs[line.Last].Last));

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
            for (var i = SpanStart[lines[from].Last]; i <= SpanEnd[lines[from].Last]; i++) _wrapFrom[Letters[i]] = id;
            for (var i = SpanStart[lines[to].First]; i <= SpanEnd[lines[to].First]; i++) _wrapTo[Letters[i]] = id;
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
            if (offStream) OffStreamBlocks.Add(block.ToArray());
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
            hasRtl = hasRtl || RightToLeftLetters.AreIn(View[v].Value);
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
        /// <paramref name="glyph"/>, within the farthest a line can wrap. Those less than half its size away stand on
        /// its own line and are left out: a page can hold thousands of lines on one place.</summary>
        public IEnumerable<int> Near(int glyph, bool above)
        {
            if (!_byDirection.TryGetValue(_page._dirAt[glyph], out var list)) yield break;
            var centre = _page.CentreAt(glyph);
            var ownLine = 0.49 * _page.SizeAt(glyph); // callers ask for more than 0.5
            var (lo, hi) = above ? (centre + ownLine, centre + _reach) : (centre - _reach, centre - ownLine);
            var i = list.BinarySearch((lo, int.MinValue));
            for (i = i < 0 ? ~i : i; i < list.Count && list[i].Centre <= hi; i++)
                yield return list[i].Line;
        }
    }

    /// <summary>
    /// The view letters by where they stand: line by line, and along each line. Null when that is the order they are
    /// drawn in. Of letters that stand on each other only the first is in it. A line that runs from right to left is left out.
    /// </summary>
    public List<int>? ByPlace()
    {
        var inked = StreamOrder.Where(v => !View[v].IsVerticalWriting && !RightToLeftLetters.AreIn(View[v].Value))
            .OrderBy(v => _dirAt[v]).ThenByDescending(v => _rectAt[v].Bottom).ToList();
        var order = new List<int>(inked.Count);
        for (int start = 0, end; start < inked.Count; start = end)
        {
            for (end = start + 1; end < inked.Count && _dirAt[inked[end]] == _dirAt[inked[start]]
                 && _rectAt[inked[start]].Bottom - _rectAt[inked[end]].Bottom < 0.1 * SizeAt(inked[start]);) end++;
            var last = -1;
            foreach (var v in inked.GetRange(start, end - start).OrderBy(v => _rectAt[v].Left).ThenBy(v => v))
            {
                if (last >= 0 && View[v].Value == View[last].Value
                    && _rectAt[v].Left - _rectAt[last].Left < 0.3 * (_rectAt[last].Right - _rectAt[last].Left)) continue;
                order.Add(last = v);
            }
        }
        return Enumerable.Range(1, Math.Max(order.Count - 1, 0)).All(i => order[i] > order[i - 1]) ? null : order;
    }

    /// <summary>Whether <paramref name="next"/> is the first glyph of the line the
    /// line ending in <paramref name="last"/> wraps onto.</summary>
    public bool IsWrap(Letter last, Letter next) =>
        _wrapFrom.TryGetValue(last, out var from) && _wrapTo.TryGetValue(next, out var to) && from == to;

    /// <summary>Whether <paramref name="next"/> starts the line the line ending in <paramref name="last"/> wraps onto,
    /// and the stream does not draw the two one after the other.</summary>
    private bool IsOffStreamWrap(Letter last, Letter next) => IsWrap(last, next) && _wrapOffStream[_wrapFrom[last]];

    private double CentreAt(int v) => (_rectAt[v].Bottom + _rectAt[v].Top) / 2;

    /// <summary>The size a wrap is measured in: the larger of the font size and the glyph
    /// height, because a unit font scaled by <c>Tm</c> reports a size of 1.</summary>
    private double SizeAt(int v) => Math.Max(View[v].FontSize, _rectAt[v].Height);

    /// <summary>Do the two glyphs sit on one line: one direction, centres within half a font size.</summary>
#pragma warning disable CA1822 // #2363: called through an instance, like its siblings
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
#pragma warning disable CA1822 // called through an instance, like its siblings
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
    /// previous glyph's width after a capital. Only the
    /// text with the most spaces (<see cref="WordSpacing.Most"/>) reads it, so it can add a match and never take one.
    /// </summary>
    public bool IsLooseWordGapAt(int previous, int current)
    {
        if (string.IsNullOrWhiteSpace(View[previous].Value) || string.IsNullOrWhiteSpace(View[current].Value))
            return false;
        if (!SameLineAt(previous, current)) return false;
        return TextSelectionEngine.IsLooseWordGap(
            _rectAt[previous], _rectAt[current], Math.Max(SizeAt(previous), SizeAt(current)));
    }

    /// <summary>
    /// How each view letter of <paramref name="order"/> follows on the ones before it, for the text that is read in
    /// that order.
    /// </summary>
    /// <remarks>
    /// <para><see cref="LetterStep.Apart"/> rejects text created only by concatenating distant reading-order runs.
    /// Reconstruction can reorder runs in the extracted sequence, and an iterative redaction pass must not combine
    /// "You" in one column with an unrelated "r" on another line into a synthetic "your" (#942). Consecutive glyphs
    /// must be adjacent, or a line wrap (<see cref="IsWrap"/>, #1791): a phrase continues on the next line.
    /// Whitespace between them may also jump along the line (a justified gap), but not onto another line: a space
    /// glyph left at the foot of a column does not join the next column's head, exactly as when there is none
    /// (#1884).</para>
    /// <para><see cref="LetterStep.NewLine"/> (#1791) splits a match into its lines, so each gets its own removal box.
    /// One box around a match on two lines covers everything between them, which is #942. A line ends where the line
    /// model says the match wraps (#2011), or where the next glyph is not adjacent: two vertical columns a column
    /// pitch apart are adjacent glyph to glyph, and one box across both took the glyph after the term. #2608: a blank
    /// of the next line can lie right under the last glyph of this one, at the far end of a right-to-left line, and one
    /// box around both took the words beside it.</para>
    /// </remarks>
    public LetterStep[] StepsOf(IReadOnlyList<int> order) =>
        ReferenceEquals(order, StreamOrder) ? _streamSteps ??= Steps(order) : Steps(order);

    // Every text of the page in stream order asks for them. Nobody changes them.
    private LetterStep[]? _streamSteps;

    private LetterStep[] Steps(IReadOnlyList<int> order)
    {
        var steps = new LetterStep[order.Count];
        var wordStarts = WordSpaces.WordStarts(order.Select(v => View[v]).ToList());
        Letter? ink = null;
        for (var p = 0; p < order.Count; p++)
        {
            var letter = View[order[p]];
            var blank = string.IsNullOrWhiteSpace(letter.Value);
            var step = blank ? LetterStep.Blank : LetterStep.None;
            if (wordStarts[p]) step |= LetterStep.WordStart;
            if (p > 0)
            {
                // Copies of one glyph lie on each other, so the last copy stands for all of them.
                var previous = Letters[SpanEnd[order[p - 1]]];
                var adjacent = Adjacent(previous, letter);
                if (!SameLineAt(order[p - 1], order[p])) step |= LetterStep.OtherLine;
                if (ink != null)
                {
                    var afterBlank = !ReferenceEquals(ink, previous);
                    if (!blank)
                    {
                        var wrap = IsWrap(ink, letter);
                        if (!wrap && !(afterBlank ? Adjacent(ink, letter) || SameLine(ink, letter) : adjacent)) step |= LetterStep.Apart;
                        if (IsOffStreamWrap(ink, letter)) step |= LetterStep.OffStreamWrap;
                        if (wrap) step |= LetterStep.NewLine | LetterStep.Wrap;
                    }
                    else if (_wrapFrom.ContainsKey(ink) && !SameLine(ink, letter)) step |= LetterStep.NewLine;
                }
                if (!adjacent) step |= LetterStep.NewLine;
            }
            steps[p] = step;
            if (!blank) ink = Letters[SpanEnd[order[p]]];
        }
        return steps;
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

    private static double MedianAdvance(List<double> advances)
    {
        if (advances.Count == 0) return 0;
        advances.Sort();
        return advances[advances.Count / 2];
    }
}
