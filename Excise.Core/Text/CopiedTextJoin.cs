using Excise.Core.Graphics;
using Excise.Core.Primitives;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Core.Text;

/// <summary>
/// Joins a reading-ordered letter run into copied or page text: word spaces,
/// line breaks, and the smart paragraph and list mode.
/// </summary>
internal static class CopiedTextJoin
{
    /// <summary>
    /// Joined text of a letter run in the pre-existing line-faithful mode
    /// (<see cref="WhitespaceMode.LineFaithful"/>). Kept as the parameterless
    /// entry point so every existing call site and test is byte-identical;
    /// callers that want paragraph/list-aware output pass a
    /// <see cref="WhitespaceMode"/>.
    /// </summary>
    internal static string JoinText(IReadOnlyList<Letter> letters)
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
    internal static string JoinText(IReadOnlyList<Letter> letters, WhitespaceMode mode)
        => JoinText(letters, mode, letters);

    /// <param name="pageLetters">The page the run came from, whose other words tell a broken word from a compound (#2620).</param>
    internal static string JoinText(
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
        var a = LetterGeometry.Frame(prev);
        var b = LetterGeometry.Frame(cur);
        var prevCy = (a.Bottom + a.Top) * 0.5;
        var curCy = (b.Bottom + b.Top) * 0.5;
        return LetterGeometry.WritingModeChanges(prev, cur) || !LetterGeometry.SameLine(a, b);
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
    internal static bool[] ComputeWordSpaces(IReadOnlyList<Letter> letters)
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
            widths.Add(LetterGeometry.GlyphWidth(letters[i]));
            ems.Add(LetterGeometry.DrawnEm(letters[i]));
            while (end < letters.Count && !LetterGeometry.WritingModeChanges(letters[end - 1], letters[end])
                   && LetterGeometry.SameLine(LetterGeometry.Frame(letters[end - 1]), LetterGeometry.Frame(letters[end])))
            {
                advances.Add(LetterGeometry.Advance(letters[end - 1], letters[end]));
                widths.Add(LetterGeometry.GlyphWidth(letters[end]));
                ems.Add(LetterGeometry.DrawnEm(letters[end]));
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
                if (LetterGeometry.IsSpaceGlyph(letters[k - 1].Value) || LetterGeometry.IsSpaceGlyph(letters[k].Value))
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
                if (LetterGeometry.ContainsStrongRtl(letters[k - 1].Value) != LetterGeometry.ContainsStrongRtl(letters[k].Value))
                {
                    // #2607: inside a right-to-left line, a comma, a bracket or a number
                    // has its gap on its left, like the words around it.
                    if (LetterGeometry.RightToLeftGap(letters, k) is { } leftward)
                    {
                        result[k] = fontSize > 0 && leftward > LetterGeometry.WordGapEmFraction * fontSize;
                        continue;
                    }

                    if (!LetterGeometry.ContainsStrongRtl(letters[k].Value)) { result[k] = false; continue; }

                    var rtlRunEnd = k;
                    while (rtlRunEnd < end && LetterGeometry.ContainsStrongRtl(letters[rtlRunEnd].Value)) rtlRunEnd++;
                    double rtlRunNearEdge = double.PositiveInfinity;
                    for (int m = k; m < rtlRunEnd; m++)
                        rtlRunNearEdge = Math.Min(rtlRunNearEdge, LetterGeometry.Frame(letters[m]).Left);

                    var seamGap = rtlRunNearEdge - LetterGeometry.Frame(letters[k - 1]).Right;
                    result[k] = fontSize > 0 && seamGap > LetterGeometry.WordGapEmFraction * fontSize;
                    continue;
                }

                var pr = LetterGeometry.Frame(letters[k - 1]);
                var cr = LetterGeometry.Frame(letters[k]);
                if (degenerateWidths && medianAdvance > 0)
                {
                    result[k] = LetterGeometry.Advance(letters[k - 1], letters[k]) > medianAdvance * WordGapAdvanceFactor;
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
                    var isTracking = tracking > LetterGeometry.WordGapEmFraction * fontSize && tracking <= MaxTrackingEm * fontSize;
                    var gap = Math.Max(cr.Left - pr.Right, pr.Left - cr.Right) - (isTracking ? tracking : 0);
                    result[k] = fontSize > 0 && gap > LetterGeometry.WordGapEmFraction * fontSize;
                }
            }
            i = end;
        }
        return result;
    }

    // ── Smart whitespace: paragraph + list awareness ─────────────────────────

    /// <summary>Paragraph break when the inter-line gap exceeds this multiple of
    /// the block's typical (median) leading. Conservative on purpose — a value
    /// near 1.0 would split every slightly-loose line.</summary>
    internal const double ParagraphGapFactor = 1.6;

    /// <summary>An indent is only recognised (for list nesting) when the line's
    /// left edge sits this many median-glyph-widths right of the block's left
    /// margin. Keeps ordinary ragged left edges from reading as nesting.</summary>
    internal const double IndentUnitFactor = 2.0;

    /// <summary>
    /// One visual line distilled from the letter run: its joined text (built
    /// with the same word-spacing rule as line-faithful mode, so word spacing
    /// never regresses), left edge, vertical centre and glyph height.
    /// </summary>
    internal readonly record struct JoinLine(string Text, double Left, double CentreY, double Height);

    /// <summary>
    /// <see cref="WhitespaceMode.Smart"/>: line-faithful word spacing, plus a
    /// blank line at detected paragraph breaks and preserved indentation for
    /// bullet/number list items. Wrapped lines are NOT reflowed. The heuristics
    /// and their failure modes are documented and measured in
    /// <c>docs/copy-whitespace-reliability.md</c>.
    /// </summary>
    internal static string JoinSmart(IReadOnlyList<Letter> letters, IReadOnlyList<Letter> pageLetters)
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
    internal static void AppendLine(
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
    internal static List<JoinLine> BuildLines(IReadOnlyList<Letter> letters)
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
        var isLeftToRight = !letters.Any(l => LetterGeometry.ContainsStrongRtl(l.Value));
        for (int i = 0; i < letters.Count; i++)
        {
            var cur = LetterGeometry.Frame(letters[i]);
            var curCy = (cur.Bottom + cur.Top) * 0.5;
            var curH = cur.Top - cur.Bottom;
            if (i > 0)
            {
                var prev = LetterGeometry.Frame(letters[i - 1]);
                var lineHeight = Math.Min(prev.Top - prev.Bottom, cur.Top - cur.Bottom);
                if (LetterGeometry.WritingModeChanges(letters[i - 1], letters[i]) || !LetterGeometry.SameLine(prev, cur)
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
    internal static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(v => v).ToList();
        return sorted[sorted.Count / 2];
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
