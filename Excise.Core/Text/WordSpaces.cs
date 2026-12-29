using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Text;

/// <summary>
/// The one rule for where a word ends without a blank: whether the gap between two letters of a line is a word space.
/// Copying, page text, word lists, Find and redaction all ask here.
/// </summary>
internal static class WordSpaces
{
    private const double WordGapAdvanceFactor = 1.5;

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
    internal static bool[] Compute(IReadOnlyList<Letter> letters) => Decide(letters, atLineStarts: false);

    /// <summary>For each letter, whether a word can't go on into it: <see cref="Compute"/>, or it is on another line.</summary>
    internal static bool[] WordStarts(IReadOnlyList<Letter> letters) => Decide(letters, atLineStarts: true);

    private static bool[] Decide(IReadOnlyList<Letter> letters, bool atLineStarts)
    {
        var result = new bool[letters.Count];
        // Measured once: every search of a page and every word list asks for all of them.
        var frames = new PdfRectangle[letters.Count];
        for (var i = 0; i < frames.Length; i++) frames[i] = LetterGeometry.Frame(letters[i]);
        for (var start = 0; start < letters.Count;)
        {
            var line = MeasureLine(letters, frames, start);
            DecideLine(letters, frames, start, line, result);
            if (atLineStarts && start > 0) result[start] = true;
            start = line.End;
        }
        return result;
    }

    private readonly record struct LineMeasure(
        int End, double MedianAdvance, bool DegenerateWidths, double[] Ems);

    private static LineMeasure MeasureLine(IReadOnlyList<Letter> letters, PdfRectangle[] frames, int start)
    {
        int end = start + 1;
        while (end < letters.Count && !LetterGeometry.WritingModeChanges(letters[end - 1], letters[end])
               && LetterGeometry.SameLine(frames[end - 1], frames[end])) end++;

        var ems = new double[end - start];
        for (int n = 0; n < ems.Length; n++) ems[n] = LetterGeometry.DrawnEm(letters[start + n], frames[start + n]);
        // #2242: the line's typical em, not its first glyph's: a drop cap or
        // a page number opening the line is not the body text's size.
        double lineEm = MedianOf(ems);

        // When the font reports usable glyph widths, keep the original
        // width-based gap rule (unchanged for normal documents). Only
        // when widths are DEGENERATE (~0, #833) fall back to the
        // width-independent advance-vs-median rule.
        if (!(lineEm > 0) || !IsMedianWidthBelow(0.2 * lineEm, frames, start, end))
            return new LineMeasure(end, 0, false, ems);

        var widths = new double[end - start];
        for (int n = 0; n < widths.Length; n++) widths[n] = WidthOf(frames[start + n]);
        var advances = new double[end - start - 1];
        for (int n = 0; n < advances.Length; n++) advances[n] = Advance(frames[start + n], frames[start + n + 1]);
        double medianWidth = MedianOf(widths);
        double medianAdvance = MedianOf(advances);
        // Narrow glyphs that fill their advances have true widths, and it is the em that is wrong: a
        // Type 3 font whose glyphs are drawn in dots has no em to give. A letter is about half of one.
        if (medianAdvance > 0 && medianWidth > 0.8 * medianAdvance)
        {
            Array.Fill(ems, 2 * medianWidth);
            return new LineMeasure(end, medianAdvance, false, ems);
        }

        return new LineMeasure(end, medianAdvance, true, ems);
    }

    private static double WidthOf(PdfRectangle frame) => Math.Abs(frame.Right - frame.Left);

    private static double Advance(PdfRectangle frame, PdfRectangle next) => Math.Abs(next.Left - frame.Left);

    /// <summary>Whether <see cref="MedianOf"/> of the line's glyph widths is below <paramref name="bar"/>, without sorting them.</summary>
    private static bool IsMedianWidthBelow(double bar, PdfRectangle[] frames, int start, int end)
    {
        var below = 0;
        for (var i = start; i < end; i++)
            if (WidthOf(frames[i]) < bar) below++;
        return below > (end - start) / 2;
    }

    /// <summary><see cref="CopiedTextJoin.Median"/>, which sorts nothing where all values are the same, as the sizes of most lines are.</summary>
    private static double MedianOf(double[] values) =>
        values.Length > 0 && !values.AsSpan().ContainsAnyExcept(values[0]) ? values[0] : CopiedTextJoin.Median(values);

    private static void DecideLine(
        IReadOnlyList<Letter> letters, PdfRectangle[] frames, int start, LineMeasure line, bool[] result)
    {
        for (int k = start + 1; k < line.End; k++)
        {
            // A pair where either glyph is already whitespace is skipped — the
            // real space glyph, appended verbatim, does the separating (#833).
            if (LetterGeometry.IsSpaceGlyph(letters[k - 1].Value) || LetterGeometry.IsSpaceGlyph(letters[k].Value))
                continue;

            // The pair's own em: the larger of the two, so a size change
            // inside a line (a drop cap, a superscript) never lowers the bar.
            double fontSize = Math.Max(line.Ems[k - 1 - start], line.Ems[k - start]);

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
            if (RightToLeftLetters.AreIn(letters[k - 1].Value) != RightToLeftLetters.AreIn(letters[k].Value))
            {
                result[k] = SeamSpace(letters, k, line.End, fontSize);
                continue;
            }

            var (pr, cr) = (frames[k - 1], frames[k]);
            if (line.DegenerateWidths && line.MedianAdvance > 0)
            {
                result[k] = Advance(pr, cr) > line.MedianAdvance * WordGapAdvanceFactor;
            }
            else
            {
                // #835: a word space is a HORIZONTAL quantity, so judge the
                // gap against a fraction of the em, not against the glyph
                // HEIGHT. The old `0.5·lineHeight` bar (≈0.5em) sat above a
                // normal word space, so tight-tracking lines with no real
                // space glyph fused ("ForewordItisagreat"). Wide letters keep
                // gap≈0 (their real rect abuts the next glyph), so this does
                // not over-space. See LetterGeometry.WordGapEmFraction for the measured band.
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
                var isTracking = tracking > LetterGeometry.WordGapEmFraction * fontSize && tracking <= MaxTrackingEm * fontSize
                    && !StandsAlone(letters, k, start, line.End, tracking);
                var gap = Math.Max(cr.Left - pr.Right, pr.Left - cr.Right) - (isTracking ? tracking : 0);
                result[k] = fontSize > 0 && gap > LetterGeometry.WordGapEmFraction * fontSize;
            }
        }
    }

    /// <summary>
    /// Whether the letters on both sides of this pair are set close while the pair alone has
    /// <paramref name="tracking"/>. That is how a producer without a space glyph sets a word space
    /// ("PARTS SOLUTION"); a letter-spaced word has the same gap after its other letters too.
    /// </summary>
    private static bool StandsAlone(IReadOnlyList<Letter> letters, int k, int start, int end, double tracking) =>
        k - 2 >= start && k + 1 < end
        && IsClose(letters[k - 2], letters[k - 1], tracking) && IsClose(letters[k], letters[k + 1], tracking);

    private static bool IsClose(Letter a, Letter b, double tracking) =>
        !LetterGeometry.IsSpaceGlyph(a.Value) && !LetterGeometry.IsSpaceGlyph(b.Value)
        && LetterGeometry.Frame(b).Left - LetterGeometry.Frame(a).Right < 0.25 * tracking;

    private static bool SeamSpace(IReadOnlyList<Letter> letters, int k, int end, double fontSize)
    {
        // #2607: inside a right-to-left line, a comma, a bracket or a number
        // has its gap on its left, like the words around it.
        if (LetterGeometry.RightToLeftGap(letters, k) is { } leftward)
            return fontSize > 0 && leftward > LetterGeometry.WordGapEmFraction * fontSize;

        if (!RightToLeftLetters.AreIn(letters[k].Value)) return false;

        var rtlRunEnd = k;
        while (rtlRunEnd < end && RightToLeftLetters.AreIn(letters[rtlRunEnd].Value)) rtlRunEnd++;
        double rtlRunNearEdge = double.PositiveInfinity;
        for (int m = k; m < rtlRunEnd; m++)
            rtlRunNearEdge = Math.Min(rtlRunNearEdge, LetterGeometry.Frame(letters[m]).Left);

        var seamGap = rtlRunNearEdge - LetterGeometry.Frame(letters[k - 1]).Right;
        return fontSize > 0 && seamGap > LetterGeometry.WordGapEmFraction * fontSize;
    }
}
