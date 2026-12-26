using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Core.Text;

/// <summary>
/// Pointer hit-testing and the letter range of a drag. Reading order, column
/// gutters, copied text and letter geometry each have their own owner;
/// these members stay here so existing callers keep the same names.
/// </summary>
[System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
public static class TextSelectionEngine
{
    internal enum PageTextOrderStrategy
    {
        RawStream,
        ColumnAware,
    }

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

    public static List<Letter> SortReadingOrder(IEnumerable<Letter> letters)
        => PageReadingOrder.SortReadingOrder(letters);

    public static List<Letter> SortReadingOrder(IEnumerable<Letter> letters, ReadingOrderStrategy strategy)
        => PageReadingOrder.SortReadingOrder(letters, strategy);

    internal static List<Letter> SortPageTextOrder(IEnumerable<Letter> letters)
        => PageReadingOrder.SortPageTextOrder(letters);

    internal static PageTextOrderStrategy DeterminePageTextOrder(
        IReadOnlyList<Letter> letters, out List<double> boundaries)
        => PageReadingOrder.DeterminePageTextOrder(letters, out boundaries);

    internal static List<Letter> ReadLateGlyphsOnTheirLine(List<Letter> ordered)
        => PageReadingOrder.ReadLateGlyphsOnTheirLine(ordered);

    internal static List<Letter> SortSimple(IEnumerable<Letter> letters)
        => PageReadingOrder.SortSimple(letters);

    internal static List<double> DetectColumnBoundaries(IReadOnlyList<Letter> letters)
        => ColumnLayout.DetectColumnBoundaries(letters);

    internal static List<double> DetectColumnBoundaries(
        IReadOnlyList<Letter> letters, List<List<Letter>>? knownLines)
        => ColumnLayout.DetectColumnBoundaries(letters, knownLines);

    internal static List<List<Letter>> GroupIntoLines(IEnumerable<Letter> letters, bool byDrawnSize = false)
        => PageReadingOrder.GroupIntoLines(letters, byDrawnSize);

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
        if (LetterGeometry.IsSpaceGlyph(at.Value)) return (at, at);

        var spaceBefore = CopiedTextJoin.ComputeWordSpaces(reading);
        // Whether the letters at i - 1 and i are in one word.
        bool Joined(int i) =>
            !spaceBefore[i] && !LetterGeometry.IsSpaceGlyph(reading[i - 1].Value) && !LetterGeometry.IsSpaceGlyph(reading[i].Value) &&
            !LetterGeometry.WritingModeChanges(reading[i - 1], reading[i]) && LetterGeometry.SameLine(LetterGeometry.Frame(reading[i - 1]), LetterGeometry.Frame(reading[i]));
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

    public static string JoinText(IReadOnlyList<Letter> letters)
        => CopiedTextJoin.JoinText(letters);

    public static string JoinText(IReadOnlyList<Letter> letters, WhitespaceMode mode)
        => CopiedTextJoin.JoinText(letters, mode);

    internal static string JoinLineFaithful(IReadOnlyList<Letter> letters, List<int>? sources = null)
        => CopiedTextJoin.JoinLineFaithful(letters, sources);

    internal static IReadOnlyList<TextLine> JoinLines(
        IReadOnlyList<Letter> letters, Func<Letter, TextReplacement?>? replacementOf = null)
        => CopiedTextJoin.JoinLines(letters, replacementOf);

    internal static double EmSize(Letter l) => LetterGeometry.EmSize(l);

    internal static PdfRectangle Frame(Letter l) => LetterGeometry.Frame(l);

    internal static bool IsLooseWordGap(PdfRectangle previous, PdfRectangle current, double size) =>
        LetterGeometry.IsLooseWordGap(previous, current, size);

    internal static double? RightToLeftGap(IReadOnlyList<Letter> letters, int k)
        => LetterGeometry.RightToLeftGap(letters, k);

    internal static bool IsRightToLeftWordGap(IReadOnlyList<Letter> letters, int k) =>
        LetterGeometry.IsRightToLeftWordGap(letters, k);

    internal const double LooseWordGapEm = LetterGeometry.LooseWordGapEm;

    internal static List<int> LooseWordBreaks(IReadOnlyList<Letter> letters)
        => LetterGeometry.LooseWordBreaks(letters);

    internal static bool WritingModeChanges(Letter a, Letter b) =>
        LetterGeometry.WritingModeChanges(a, b);

    internal const double SameDirectionTolerance = LetterGeometry.SameDirectionTolerance;

    internal static bool IsTurned(Letter l) => LetterGeometry.IsTurned(l);

    internal static bool DirectionChanges(Letter a, Letter b) =>
        LetterGeometry.DirectionChanges(a, b);

    internal static (PdfRectangle Box, double Baseline) LineFrame(Letter l)
        => LetterGeometry.LineFrame(l);

    internal static (double U, double V) IntoLineFrame(double angle, double x, double y)
        => LetterGeometry.IntoLineFrame(angle, x, y);

    internal static PdfRectangle BoxInLineFrame(Letter l, double angle)
        => LetterGeometry.BoxInLineFrame(l, angle);

    internal static IReadOnlyList<PdfRectangle> LineRectangles(IReadOnlyList<Letter> letters)
        => LetterGeometry.LineRectangles(letters);

    internal static PdfRectangle EffectiveHighlightRect(IReadOnlyList<Letter> letters, int i)
        => LetterGeometry.EffectiveHighlightRect(letters, i);

    internal static bool TryGetListMarker(string text, out string marker)
        => CopiedTextJoin.TryGetListMarker(text, out marker);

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
        return new SelectionResult(visualRange, CopiedTextJoin.JoinText(read, whitespaceMode, logicalPageLetters), read);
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
        var selected = PageReadingOrder.SortReadingOrder(pageLetters, ReadingOrderStrategy.ColumnAware, tablesByRow: false)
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
            if (LetterGeometry.ContainsStrongRtl(l.Value)) { anyRtl = true; break; }
        if (!anyRtl) return selected.ToList();

        var logicalIndex = new Dictionary<Letter, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < logicalPageLetters.Count; i++)
            logicalIndex[logicalPageLetters[i]] = i;

        var lines = PageReadingOrder.GroupIntoLines(selected, byDrawnSize: true);
        lines.Sort((a, b) => PageReadingOrder.LineCentreY(b).CompareTo(PageReadingOrder.LineCentreY(a)));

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

        var bandOf = ColumnLayout.ComputeColumnBands(ordered, columnGapThreshold);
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

    internal static double EstimateColumnGap(IReadOnlyList<Letter> letters)
        => ColumnLayout.EstimateColumnGap(letters);

    internal static bool ContainsStrongRtl(string? value)
        => LetterGeometry.ContainsStrongRtl(value);
}
