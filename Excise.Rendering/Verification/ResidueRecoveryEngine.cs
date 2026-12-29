using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Redaction.Recovery;
using Excise.Core.Text;

namespace Excise.Rendering.Verification;

/// <summary>
/// #1133 — estimates candidates for text a redaction REMOVED, from the width of
/// the gap it left. Our take on Edact-Ray (PETS 2023), built on excise's
/// advantage: it reads the PDF's OWN exact glyph advances (page.Letters +
/// the font in the file), not rendered pixels, so it works at ±0.5pt where
/// pixel/OCR tools work at ±2pt. Measured: that turns a 7-8 candidate shortlist
/// into 1-3.
///
/// <para><b>Never asserts an answer.</b> Output is candidates that fit the width
/// plus residual entropy in bits. Even at one candidate it reports the bits, not
/// "the answer is X" — the epistemic difference between measurement and claim is
/// the whole safety property (#1131/#1126).</para>
///
/// <para>The width filter is the HARD constraint. Context ranking (a caller's
/// concern) only reorders within the admissible set; it never adds or removes a
/// candidate. So recall@N is a property of the width bound alone, reproducible.</para>
///
/// <para>Excise is the only witness that a gap exists, so callers must label the
/// result as uncorroborated.</para>
/// </summary>
internal static partial class ResidueRecoveryEngine
{
    public enum WidthMetricSource { Standard14Exact, FileFontExact, PositionTolerance, Unknown }

    /// <summary>
    /// How the gap was found. <see cref="TwoAnchor"/>: an unusually wide gulf
    /// BETWEEN two surviving glyphs (the original detector). <see cref="RedactionBox"/>:
    /// the width of the black rectangle a width-preserving redaction draws —
    /// anchor-independent, so it recovers the single-anchor (line-start/line-end)
    /// gaps a two-glyph gulf cannot see (#1140). The box width is a literal
    /// content-stream constant, not an excise-estimated metric.
    /// </summary>
    public enum GapKind { TwoAnchor, RedactionBox }

    /// <summary>
    /// A detected gap on one text baseline. <paramref name="OrdinarySpace"/> says why the page's own layout
    /// explains it, or is null when only a removed word does (#2753). <paramref name="HasBox"/>: a filled box is
    /// drawn over it.
    /// </summary>
    public readonly record struct Gap(
        int Page, double X0, double X1, double Baseline, double GapWidthPt,
        string Font, double SizePt, WidthMetricSource MetricSource, double TolerancePt,
        GapKind Kind = GapKind.TwoAnchor, string? OrdinarySpace = null, bool HasBox = false)
    {
        /// <summary>The widths of the font on the gap's line, or null when neither the file nor the standard 14 has them.</summary>
        internal FontRuler? Ruler { get; init; }

        /// <summary>
        /// How far a text is from filling the gap. The text had the width of the gap, or of the gap less a word space for each side where the
        /// blank went with the text, as a box drawn a little wider than the word takes it.
        /// </summary>
        internal double MissBy(double textWidthPt)
        {
            var least = Math.Abs(textWidthPt - GapWidthPt);
            for (var spaces = 1; spaces <= OpenSides && GapWidthPt > spaces * WordSpacePt; spaces++)
                least = Math.Min(least, Math.Abs(textWidthPt - (GapWidthPt - spaces * WordSpacePt)));
            return least;
        }

        /// <summary>How many sides end at a letter and not at a blank.</summary>
        internal int OpenSides { get; init; }

        internal double WordSpacePt { get; init; }
    }

    /// <summary>Candidates for one gap, with the honest metric.</summary>
    public sealed record Recovery(
        Gap Gap,
        IReadOnlyList<string> CandidatesFit,
        int CandidatesConsidered,
        double ResidualEntropyBits,
        string Status)   // "ok" | "no-metric" | "no-gap" | "no-fit" | "no-box": an ordinary space
    {
        /// <summary>How many words fit, also where <see cref="CandidatesFit"/> lists only the best of them (#1726).</summary>
        public int WordsFit { get; init; }
    }

    public sealed record Options(
        double ExactTolerancePt = 0.5,
        double FallbackTolerancePt = 2.0,
        int MaxCandidates = 500);

    /// <summary>
    /// Recover candidates for every gap in <paramref name="pdfPath"/>, ranking against
    /// <paramref name="dictionary"/>. A gap that ordinary layout explains is in the list with
    /// <see cref="Gap.OrdinarySpace"/> set.
    /// </summary>
    public static IReadOnlyList<Recovery> Recover(
        string pdfPath, IReadOnlyList<string> dictionary, Options? options = null, CancellationToken cancellationToken = default)
    {
        var opt = options ?? new Options();
        var results = new List<Recovery>();
        try
        {
            using var doc = PdfDocument.Open(pdfPath);
            for (var number = 1; number <= doc.PageCount; number++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try { RecoverPage(doc.GetPage(number), dictionary, opt, results); }
                catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { /* the other pages stand alone */ }
            }
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { /* what was found so far stands */ }
        MarkRepeated(results);
        return results;
    }

    private static void RecoverPage(PdfPage page, IReadOnlyList<string> dictionary, Options opt, List<Recovery> results)
    {
        var letters = page.Letters.ToList();
        if (letters.Count < 1) return;

        // Letter.FontName is the RESOURCE name (/F1); metrics are keyed by
        // /BaseFont (Helvetica). Resolve the map once, or every case falls
        // to the pixel-tolerance rung and recovery collapses.
        var baseFontOf = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, font) in page.GetFonts())
        {
            var bf = font.ResolveName(page.Document, "BaseFont");
            if (bf != null) baseFontOf[name] = bf;
        }
        var rulers = new Dictionary<string, FontRuler?>(StringComparer.Ordinal);
        FontRuler? RulerOf(Letter letter)
        {
            if (!rulers.TryGetValue(letter.FontName, out var ruler))
                rulers[letter.FontName] = ruler = MarkFitter.RulerOf(page, letters, letter);
            return ruler;
        }

        // #1140: the width-preserving redaction box. Its rectangle width
        // leaks the removed run's width even where there is no glyph on one
        // side. Collected from the same content stream the letters came from.
        List<ContentOperator> fills = [];
        try
        {
            var ops = new ContentStreamParser(page.GetContentStreamBytes(), page).Parse();
            fills = ops.Operators
                .Where(o => o.BoundingBox.HasValue && IsFillOperator(o.Name))
                .ToList();
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { /* box channel is best-effort; the glyph-gap path stands alone */ }

        var boxes = DetectBoxGaps(page.PageNumber, letters, fills, baseFontOf, RulerOf, opt).ToList();
        var twoAnchor = DetectGaps(page, letters, boxes, baseFontOf, RulerOf, opt);
        foreach (var gap in twoAnchor)
        {
            var ranked = Rank(gap, dictionary, opt);
            // #2753: a wide space with no box over it that the layout explains is set apart.
            results.Add(gap.OrdinarySpace == null ? ranked : ranked with { Status = "no-box" });
        }

        // #1140: box gaps SUPPLEMENT the two-anchor gaps — only where a
        // two-anchor gulf did not already cover the same span (a width-preserving
        // redaction with both anchors present draws a box AND leaves a gulf; the
        // gulf already handled it).
        foreach (var gap in boxes)
        {
            if (twoAnchor.Any(t => Overlaps(t, gap))) continue;
            results.Add(Rank(gap, dictionary, opt));
        }
    }

    private static bool Overlaps(Gap a, Gap b)
        => Math.Abs(a.Baseline - b.Baseline) < a.SizePt / 2 && a.X0 < b.X1 && b.X0 < a.X1;

    private static bool IsFillOperator(string name)
        => name is "f" or "F" or "f*" or "B" or "B*" or "b" or "b*";

    /// <summary>
    /// A gap is an unusually wide gulf between two consecutive glyphs on the
    /// same baseline. "Unusually" = wider than the font's own space advance
    /// plus a margin, so ordinary inter-word spacing is not mistaken for a
    /// redaction.
    /// </summary>
    private static List<Gap> DetectGaps(
        PdfPage page, List<Letter> letters, List<Gap> boxes, Dictionary<string, string> baseFontOf,
        Func<Letter, FontRuler?> rulerOf, Options opt)
    {
        var found = new List<(Gap Gap, List<Letter> Line, int Left)>();
        // Group by baseline so we compare glyphs on one line. Upright text only: a turned line shares no Y.
        foreach (var line in letters
                     .Where(l => l.BaselineAngle == 0 && !l.IsVerticalWriting)
                     .GroupBy(l => Math.Round(l.StartY, 1))
                     .OrderByDescending(g => g.Key))
        {
            var ordered = line.OrderBy(l => l.GlyphRectangle.Left).ToList();
            var right = ordered[0].GlyphRectangle.Right;
            for (var i = 0; i < ordered.Count - 1; i++)
            {
                right = Math.Max(right, ordered[i].GlyphRectangle.Right);
                var next = ordered[i + 1].GlyphRectangle.Left;
                var gapWidth = next - right;

                var a = ordered[i];
                var size = RecoveryGeometry.DrawnSizePt(a);
                var baseFont = baseFontOf.TryGetValue(a.FontName, out var bf) ? bf : a.FontName;
                if (gapWidth <= SpaceAdvancePt(baseFont, size) * 1.8) continue;   // ordinary spacing

                var ruler = rulerOf(a);
                var (source, tol) = SourceFor(baseFont, ruler, opt);
                found.Add((new Gap(
                    Page: page.PageNumber,
                    X0: right,
                    X1: next,
                    Baseline: line.Key,
                    // EDGE TO EDGE: the surviving glyphs on either side abut the
                    // removed run with no extra space, so the raw gap already
                    // equals the removed string's rendered width. (Verified on
                    // the #1134 corpus: gap 35.3pt == width("James") 35.3pt.)
                    GapWidthPt: gapWidth,
                    Font: baseFont, SizePt: size,
                    MetricSource: source,
                    TolerancePt: tol)
                {
                    Ruler = ruler,
                    OpenSides = (IsBlank(a) ? 0 : 1) + (IsBlank(ordered[i + 1]) ? 0 : 1),
                    WordSpacePt = WordSpaceBeside(ordered, right, next) ?? (ruler?.WidthOf(' ') is { } blank ? blank * size / 1000 : SpaceAdvancePt(baseFont, size)),
                }, ordered, i));
            }
        }

        if (found.Count == 0) return [];
        var occupied = Occupied(page, letters);
        var starts = found.Select(f => (f.Gap, Text: TextAfter(f.Line, f.Left))).ToList();
        return found.Select((f, i) => boxes.Any(b => Overlaps(f.Gap, b))
            ? f.Gap with { HasBox = true }
            : f.Gap with { OrdinarySpace = OrdinaryReason(f.Gap, f.Line, f.Left, starts, i, occupied) }).ToList();
    }

    // ── gaps that the page's own layout explains (#2753) ─────────────────────

    /// <summary>The text from the right edge of a gap up to the next wide gap: where it starts and ends, and whether it is a figure.</summary>
    private readonly record struct TextRun(double Left, double Right, bool IsFigure);

    /// <summary>
    /// Why ordinary layout explains the gap, or null. Asked only where no box is drawn over it: a box one line
    /// tall with nothing in it is what a redaction leaves, whatever the layout around it.
    /// </summary>
    private static string? OrdinaryReason(
        Gap gap, List<Letter> line, int left, List<(Gap Gap, TextRun Text)> all, int index, List<PdfRectangle> occupied)
    {
        // A removed word stood between words. Blank glyphs with no word before or after them are an empty line,
        // an indent or a blank at the end of a line.
        if (line.Take(left + 1).All(IsBlank) || line.Skip(left + 1).All(IsBlank))
            return "blank at the edge of a line";

        var middle = new PdfRectangle(gap.X0 + 0.5, gap.Baseline, gap.X1 - 0.5, gap.Baseline + gap.SizePt / 2);
        if (occupied.Any(o => o.Left < middle.Right && o.Right > middle.Left && o.Bottom < middle.Top && o.Top > middle.Bottom))
            return "something else on the page stands in it";

        // A column: the text after the gap starts where the text after a gap in two other lines starts. Figures
        // line up on the right instead. Words that end together say nothing: justified lines all do.
        var before = string.Concat(line.Take(left + 1).Select(l => l.Value)).Trim();
        if (ListMarker().IsMatch(before))
            return "indent after a number or letter in a list";
        var after = string.Concat(line.Skip(left + 1).Take(4).Select(l => l.Value)).Trim();
        if (after.StartsWith("..", StringComparison.Ordinal) || after.StartsWith("__", StringComparison.Ordinal))
            return "dots or a line to write on";

        if (IsRunOfTabs(line, left))
            return "tabs";

        var text = all[index].Text;
        var column = all.Where((other, i) => i != index && Math.Abs(other.Gap.Baseline - gap.Baseline) > gap.SizePt / 2
                && (Math.Abs(other.Text.Left - text.Left) <= ColumnTolerancePt
                    || (text.IsFigure && other.Text.IsFigure && Math.Abs(other.Text.Right - text.Right) <= ColumnTolerancePt)))
            .Select(other => other.Gap.Baseline).Distinct().Count();
        if (column >= 2)
            return "space between columns";

        var words = WordSpaces(line).ToList();
        var own = words.FindIndex(w => w.X0 <= gap.X0 + 0.01 && w.X1 >= gap.X1 - 0.01);
        if (own >= 0 && words.Count >= 3)
        {
            var others = words.Where((_, i) => i != own).Select(w => w.X1 - w.X0).Order().ToList();
            if (words[own].X1 - words[own].X0 <= others[(others.Count - 1) / 2] * JustifiedSpread)
                return "all words on the line stand this far apart";
        }
        return null;
    }

    // "1.", "(b)", "iv)" and the like. Not "v.", after which a case names a party.
    [GeneratedRegex(@"^(?!v\.$)\(?(?:[A-Za-z]|[ivxIVX]{1,6}|\d{1,3})[.)]$")]
    private static partial Regex ListMarker();

    /// <summary>
    /// Whether the gap belongs to three or more that only blank glyphs separate, two of them equally wide. That is
    /// how a word processor writes tabs: a blank, then a move to the next stop.
    /// </summary>
    private static bool IsRunOfTabs(List<Letter> line, int left)
    {
        var first = left;
        while (first > 0 && IsBlank(line[first])) first--;
        var end = left + 1;
        while (end < line.Count - 1 && IsBlank(line[end])) end++;
        var widths = new List<double>();
        for (var i = first; i < end; i++)
        {
            var width = line[i + 1].GlyphRectangle.Left - line[i].GlyphRectangle.Right;
            if (width > RecoveryGeometry.DrawnSizePt(line[i]) * 0.45) widths.Add(width);
        }
        widths.Sort();
        return widths.Count >= 3 && widths.Zip(widths.Skip(1)).Any(pair => pair.Second - pair.First <= ColumnTolerancePt);
    }

    /// <summary>
    /// Mark the gaps that stand at the same place on two other pages: a running header or footer. Its page number
    /// can move one end, so one end is enough.
    /// </summary>
    private static void MarkRepeated(List<Recovery> results)
    {
        for (var i = 0; i < results.Count; i++)
        {
            var gap = results[i].Gap;
            if (gap.OrdinarySpace != null || gap.HasBox) continue;
            var pages = results.Select(r => r.Gap).Where(other => other.Page != gap.Page
                    && Math.Abs(other.Baseline - gap.Baseline) <= ColumnTolerancePt
                    && (Math.Abs(other.X0 - gap.X0) <= ColumnTolerancePt || Math.Abs(other.X1 - gap.X1) <= ColumnTolerancePt))
                .Select(other => other.Page).Distinct().Take(2).Count();
            if (pages == 2) results[i] = results[i] with
            {
                Status = "no-box",
                Gap = gap with { OrdinarySpace = "header or footer that repeats" },
            };
        }
    }

    /// <summary>How far two lines of one column may start apart. Tabs and table cells repeat to a fraction of a point.</summary>
    private const double ColumnTolerancePt = 0.6;

    /// <summary>How much wider than the line's middle word space a space may be and still be one of them.</summary>
    private const double JustifiedSpread = 1.4;

    private static bool IsBlank(Letter letter) => string.IsNullOrWhiteSpace(letter.Value);

    private static TextRun TextAfter(List<Letter> line, int left)
    {
        var text = line.Skip(left + 1).SkipWhile(IsBlank).ToList();
        if (text.Count == 0) return new TextRun(double.NaN, double.NaN, false);
        var right = text[0].GlyphRectangle.Right;
        var isFigure = false;
        var isWords = false;
        foreach (var letter in text)
        {
            if (letter.GlyphRectangle.Left - right > RecoveryGeometry.DrawnSizePt(letter)) break;
            if (IsBlank(letter)) continue;
            right = Math.Max(right, letter.GlyphRectangle.Right);
            isFigure |= letter.Value.Any(char.IsDigit);
            isWords |= letter.Value.Any(char.IsLetter);
        }
        return new TextRun(text[0].GlyphRectangle.Left, right, isFigure && !isWords);
    }

    /// <summary>The spaces between the words of a line, whether a blank glyph, a move of the pen or both make them.</summary>
    private static IEnumerable<(double X0, double X1)> WordSpaces(List<Letter> line)
    {
        Letter? last = null;
        var blank = false;
        foreach (var letter in line)
        {
            if (IsBlank(letter)) { blank = true; continue; }
            if (last != null)
            {
                var width = letter.GlyphRectangle.Left - last.GlyphRectangle.Right;
                if (width > 0 && (blank || width > RecoveryGeometry.DrawnSizePt(last) * 0.15))
                    yield return (last.GlyphRectangle.Right, letter.GlyphRectangle.Left);
            }
            last = letter;
            blank = false;
        }
    }

    /// <summary>The middle one of the line's other word spaces, or null when it has none.</summary>
    private static double? WordSpaceBeside(List<Letter> line, double x0, double x1)
    {
        var others = WordSpaces(line).Where(w => w.X1 <= x0 + 0.01 || w.X0 >= x1 - 0.01)
            .Select(w => w.X1 - w.X0).Where(width => width < RecoveryGeometry.DrawnSizePt(line[0])).Order().ToList();
        return others.Count == 0 ? null : others[(others.Count - 1) / 2];
    }

    /// <summary>What can stand in a gap on another baseline or as an object of its own: other text and form fields.</summary>
    private static List<PdfRectangle> Occupied(PdfPage page, List<Letter> letters)
    {
        var areas = letters.Where(l => !IsBlank(l)).Select(l => l.GlyphRectangle.Normalize()).ToList();
        areas.AddRange(page.GetAnnotations().Where(a => a.Subtype == PdfAnnotationSubtype.Widget).Select(a => a.Rect.Normalize()));
        return areas;
    }

    /// <summary>
    /// #1140 — single-anchor gaps recovered from the redaction BOX. A
    /// width-preserving redaction paints a filled rectangle whose width equals
    /// the removed run's rendered width; that leaks the width regardless of
    /// whether a glyph survives on both sides, one side, or neither.
    ///
    /// <para>Gated hard, because a filled rectangle is also a table cell, a rule,
    /// a highlight, or a page background:</para>
    /// <list type="bullet">
    ///   <item>thin horizontal band — height within [0.4, 2.5]× a same-baseline
    ///     line's font size (a redaction box is one line tall, not a block);</item>
    ///   <item>EMPTY of glyphs — a box with text inside it is a highlight over
    ///     readable text, not a removal (the text is extractable; 'certain' mode
    ///     owns that, not residue);</item>
    ///   <item>anchored to a real text line — a surviving glyph abuts it on the
    ///     left or right, which is also where the font/size to rank against
    ///     comes from;</item>
    ///   <item>wider than a space — narrower is punctuation-scale noise.</item>
    /// </list>
    /// </summary>
    private static IEnumerable<Gap> DetectBoxGaps(
        int pageNumber, List<Letter> letters, List<ContentOperator> fills,
        Dictionary<string, string> baseFontOf, Func<Letter, FontRuler?> rulerOf, Options opt)
    {
        if (fills.Count == 0) yield break;

        // Lines of surviving text, by baseline, for anchoring boxes to a font.
        var lines = letters
            .GroupBy(l => Math.Round(l.StartY, 1))
            .Select(g => new
            {
                Bottom = g.Key,
                Glyphs = g.OrderBy(l => l.GlyphRectangle.Left).ToList()
            })
            .ToList();
        if (lines.Count == 0) yield break;

        foreach (var fill in fills)
        {
            var box = fill.BoundingBox!.Value.Normalize();
            var boxH = box.Top - box.Bottom;
            var boxW = box.Right - box.Left;
            if (boxW <= 0 || boxH <= 0) continue;

            // The line whose baseline sits inside the box's vertical band — the
            // box is drawn ~4pt below the baseline and one em tall, so the
            // baseline falls within [box.Bottom, box.Top].
            var line = lines
                .Where(l => l.Bottom >= box.Bottom - 1 && l.Bottom <= box.Top + 1)
                .OrderBy(l => Math.Abs(l.Bottom - (box.Bottom + boxH * 0.25)))
                .FirstOrDefault();
            if (line == null) continue;

            var anchor = line.Glyphs[0];
            var size = RecoveryGeometry.DrawnSizePt(anchor);

            // Thin band: one text line tall, not a block fill.
            if (boxH < size * 0.4 || boxH > size * 2.5) continue;

            var baseFont = baseFontOf.TryGetValue(anchor.FontName, out var bf)
                ? bf : anchor.FontName;
            if (boxW <= SpaceAdvancePt(baseFont, size)) continue;

            // EMPTY: no surviving glyph centre inside the box span — otherwise
            // this is a highlight over intact text, not a removal.
            var hasTextInside = line.Glyphs.Any(g =>
            {
                var cx = (g.GlyphRectangle.Left + g.GlyphRectangle.Right) / 2.0;
                return cx > box.Left + 0.5 && cx < box.Right - 0.5;
            });
            if (hasTextInside) continue;

            // ANCHORED: a glyph on this line must abut the box on one side (its
            // left or right edge is adjacent), or the box is floating and far
            // more likely furniture than a redaction.
            var abuts = line.Glyphs.Any(g =>
                Math.Abs(g.GlyphRectangle.Right - box.Left) < size ||
                Math.Abs(g.GlyphRectangle.Left - box.Right) < size);
            if (!abuts) continue;

            var ruler = rulerOf(anchor);
            var (source, tol) = SourceFor(baseFont, ruler, opt);
            yield return new Gap(
                Page: pageNumber, X0: box.Left, X1: box.Right, Baseline: line.Bottom,
                GapWidthPt: boxW,
                Font: baseFont, SizePt: size,
                MetricSource: source, TolerancePt: tol,
                Kind: GapKind.RedactionBox, HasBox: true) { Ruler = ruler };
        }
    }

    private static Recovery Rank(Gap gap, IReadOnlyList<string> dictionary, Options opt)
    {
        if (gap.MetricSource == WidthMetricSource.Unknown)
            return new Recovery(gap, Array.Empty<string>(), dictionary.Count,
                Bits(dictionary.Count), "no-metric");

        var fit = new List<(string Word, double Delta)>();
        foreach (var word in dictionary)
        {
            if (gap.Ruler is not { } ruler || new RedactionFitAnalyzer.LineMeasure(ruler, gap.SizePt).WidthPt(word) is not { } w)
                continue;                              // uncomputable char
            var delta = gap.MissBy(w);
            if (delta <= gap.TolerancePt) fit.Add((word, delta));
        }

        // Width is the hard filter; the only ordering here is tightest-fit
        // first, which is not context — a caller adds that later.
        var ranked = fit.OrderBy(f => f.Delta).Take(opt.MaxCandidates)
                        .Select(f => f.Word).ToList();

        // #1726: from every word that fits. The list may be cut to the best of them.
        return new Recovery(gap, ranked, dictionary.Count,
            Bits(Math.Max(1, fit.Count)), fit.Count == 0 ? "no-fit" : "ok") { WordsFit = fit.Count };
    }

    // ── width helpers ────────────

    private static (WidthMetricSource, double) SourceFor(string font, FontRuler? ruler, Options opt) =>
        StandardFontMetrics.TryGetWidth(font, 'M', out _) ? (WidthMetricSource.Standard14Exact, opt.ExactTolerancePt)
        : ruler != null ? (WidthMetricSource.FileFontExact, opt.ExactTolerancePt)
        : (WidthMetricSource.PositionTolerance, opt.FallbackTolerancePt);

    private static double SpaceAdvancePt(string font, double size)
        => StandardFontMetrics.TryGetWidth(font, ' ', out var w)
            ? w / 1000.0 * size
            : 0.25 * size;   // reasonable default when the font is unknown

    private static double Bits(int n) => Math.Log2(Math.Max(1, n));
}
