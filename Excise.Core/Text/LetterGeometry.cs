using Excise.Core.Graphics;
using Excise.Core.Primitives;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Core.Text;

/// <summary>
/// Letter boxes, line frames, writing direction and the word-gap scale.
/// Selection, reading order, copied text, extraction and redaction all measure
/// glyphs here, so a line is the same line for Find, copy and redaction.
/// </summary>
internal static class LetterGeometry
{
    /// <summary>Word-space threshold for fonts with usable widths: a same-line
    /// blank wider than this fraction of the em reads as a word break. #2242
    /// measured the band on real pages: letter-spaced caps and kerned pairs
    /// reach 0.13 em (InDesign tracking, 0082167), the narrowest word gaps
    /// 0.17 em (PageMaker, 0126272) and 0.196 em (pdfTeX <c>-235</c> TJ glue,
    /// 500018), and #835's CMR10 gaps sit at 0.3 em. The old 0.25 em bar
    /// fused the pdfTeX lines ("andDEXaredoing").</summary>
    internal const double WordGapEmFraction = 0.15;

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
    internal static double DrawnEm(Letter l)
    {
        var frame = Frame(l);
        var height = Math.Abs(frame.Top - frame.Bottom);
        return height > 0 && !l.IsVerticalWriting ? height : EmSize(l);
    }

    internal static double Advance(Letter a, Letter b) =>
        Math.Abs(Frame(b).Left - Frame(a).Left);

    internal static double GlyphWidth(Letter l) =>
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

    internal static bool IsNonSpacingMark(string value) =>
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
    internal const double TurnedSineTolerance = 1e-3;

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

    internal static bool SameLine(Letter a, Letter b) => SameLine(a.GlyphRectangle, b.GlyphRectangle);

    internal static bool SameLine(PdfRectangle ar, PdfRectangle br)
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

    internal static bool IsSpaceGlyph(string v) =>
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
