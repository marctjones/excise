using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Excise.Core.Graphics;

namespace Excise.Core.Text;

/// <summary>
/// Restores LOGICAL character order for right-to-left (Arabic/Hebrew/Syriac)
/// runs in the extracted letter sequence. See issue #632.
/// </summary>
/// <remarks>
/// <para>
/// PDF content streams carry RTL text in one of two orders, and only geometry
/// says which:
/// </para>
/// <list type="bullet">
///   <item><b>Visual order</b> (the overwhelmingly common case — single
///   <c>Tj</c>/<c>TJ</c> per line): glyphs are emitted left-to-right with
///   positive advances, so the byte sequence is the REVERSE of the logical
///   character order. Raw stream-order extraction yields reversed text, which
///   a user's logical-order search string can never match — and
///   <c>RedactText</c> then silently removes nothing (the #637 failure mode:
///   reports success, leaves the name in the file).</item>
///   <item><b>Logical order</b> (producers that position every glyph
///   explicitly): codes appear in logical order and successive X positions
///   DECREASE. Stream order is already correct and must not be touched.</item>
/// </list>
/// <para>
/// The base rule: find each maximal same-line run of strong-RTL letters
/// (neutrals such as spaces and punctuation join a run only between two
/// members), and reverse the run when its X positions ascend — i.e. when
/// stream order is visual order. Descending-X runs are already logical and
/// pass through unchanged.
/// </para>
/// <para>
/// <b>Digit islands (UAX #9 weak types, #632 second slice).</b> Digits are
/// bidi-WEAK: inside an RTL line a number renders left-to-right while the
/// words around it run right-to-left, so a visual-order stream carries the
/// line's segments in reverse logical order but each number's digits in
/// logical order. On lines whose strong characters are all RTL (the UAX #9
/// P2/P3 first-strong rule collapses to "no strong-LTR present"), digit
/// islands — including single common/European separators between digits,
/// rule W4 — therefore JOIN the reversible run as order-preserving blocks:
/// the run's segments reverse, the number's digits do not. Without this,
/// logical "عمر 30 سنة" extracted as "سنة 30 عمر" and a phrase needle
/// spanning the number (ID lines, dates, phone numbers) silently evaded
/// <c>RedactText</c>. When a strong-LTR character shares the line, digits
/// bind to the LTR context (rule W7) and the pre-existing conservative rule
/// (digits terminate runs) applies unchanged. Expected orderings are
/// spec-derived and verified against the python-bidi UAX #9 reference
/// implementation; NOTE mutool 1.27 is NOT an oracle for digit placement —
/// its bidi is a per-run heuristic that leaves digit islands in stream
/// position and reverses Arabic-Indic digit pairs.
/// </para>
/// <para>
/// This is still deliberately NOT a full Unicode Bidirectional Algorithm:
/// lines mixing strong-LTR and strong-RTL words fall back to per-run
/// reversal, and explicit bidi controls (LRE/RLE/LRI/RLI/PDF) are not
/// honoured. Full UBA remains scoped under #632.
/// </para>
/// </remarks>
internal static class BidiReorderer
{
    /// <summary>
    /// Same-line tolerance in points; matches the line-break heuristic in
    /// <see cref="TextExtractor.BuildWords"/>.
    /// </summary>
    private const double SameLineToleranceY = 5.0;

    /// <summary>
    /// UAX #9 bidi character classes, collapsed to what the reorderer needs.
    /// </summary>
    private enum BidiClass : byte
    {
        /// <summary>Strong RTL (bidi classes R and AL).</summary>
        StrongRtl,
        /// <summary>Digits (bidi classes EN and AN).</summary>
        Digit,
        /// <summary>Whitespace, punctuation, symbols (neutral/weak).</summary>
        Neutral,
        /// <summary>Everything else — strong-LTR letters, CJK, unclassified.</summary>
        Other,
    }

    /// <summary>
    /// Reorder, in place, every maximal same-line strong-RTL run whose X
    /// positions ascend (stream order = visual order), producing logical
    /// order. Runs whose X positions descend are already logical and are
    /// left untouched. On lines with no strong-LTR content, digit islands
    /// join the run as order-preserving blocks (see class remarks).
    /// </summary>
    internal static void ReorderVisualRtlRuns(List<Letter> letters) => ReorderRuns(letters, ascending: true);

    /// <summary>
    /// The letters as a producer that draws right-to-left text from left to right drew them:
    /// <see cref="ReorderVisualRtlRuns"/> undone (#2607). Turning a run round twice gives it
    /// back. A run drawn in logical order comes out turned too, because the letters do not say
    /// which it was, so this is a second order to look in and not the file's own.
    /// </summary>
    internal static List<Letter> InVisualOrder(IReadOnlyList<Letter> letters)
    {
        var copy = new List<Letter>(letters);
        ReorderRuns(copy, ascending: false);
        return copy;
    }

    /// <summary>
    /// <see cref="ReorderVisualRtlRuns"/> for a reader of the page: a line without left-to-right letters is
    /// read from right to left by where its letters stand, in whatever pieces and order it was drawn.
    /// Redaction can't pair an operator with letters in this order; <see cref="ActualTextReading"/> is
    /// where Find and redaction get it.
    /// </summary>
    internal static void ReorderByPlace(List<Letter> letters)
    {
        ReorderRuns(letters, ascending: true, byPlace: true);
        AttachCombiningMarks(letters);
    }

    /// <summary><see cref="ReorderByPlace"/> for the letters of one line. False, and nothing changed, when their
    /// places don't give an order.</summary>
    internal static bool TryReorderLineByPlace(List<Letter> line)
    {
        if (!TryReadByPlace(line, line.ConvertAll(Classify).ToArray(), 0, line.Count - 1)) return false;
        AttachCombiningMarks(line);
        return true;
    }

    /// <summary>Turn round the runs whose X positions ascend, or those whose X positions descend.</summary>
    private static void ReorderRuns(List<Letter> letters, bool ascending, bool byPlace = false)
    {
        int n = letters.Count;
        if (n == 0) return;

        var classes = new BidiClass[n];
        for (int i = 0; i < n; i++) classes[i] = Classify(letters[i]);

        // Process one line segment at a time: pairwise same-line chaining,
        // identical to the run-extension rule this replaces.
        int segStart = 0;
        for (int i = 1; i <= n; i++)
        {
            if (i == n || !IsSameLine(letters[i - 1], letters[i]))
            {
                if (!byPlace || !TryReadByPlace(letters, classes, segStart, i - 1))
                    ReorderLineSegment(letters, classes, segStart, i - 1, ascending);
                segStart = i;
            }
        }
    }

    /// <summary>False when the line has left-to-right letters or none from right to left, or when letters
    /// stand on each other (a shadow, a vowel mark), so that their places don't give an order.</summary>
    private static bool TryReadByPlace(List<Letter> letters, BidiClass[] classes, int start, int end)
    {
        var line = classes.AsSpan(start, end - start + 1);
        if (!line.Contains(BidiClass.StrongRtl) || line.Contains(BidiClass.Other)) return false;

        var fromLeft = letters.GetRange(start, line.Length).OrderBy(letter => 2 * letter.StartX + letter.Width).ToList();
        Letter? previous = null;
        foreach (var letter in fromLeft)
        {
            if (string.IsNullOrWhiteSpace(letter.Value) || IsZeroWidthMark(letter)) continue;
            if (previous is not null && previous.StartX + previous.Width - letter.StartX
                > Math.Min(previous.Width, letter.Width) / 2)
                return false;
            previous = letter;
        }

        var map = BuildRunReversalMap(
            0, fromLeft.Count - 1, k => Classify(fromLeft[k]), k => IsNumberSeparatorLetter(fromLeft[k]));
        for (int k = 0; k < fromLeft.Count; k++)
            letters[start + map[k]] = fromLeft[k];
        return true;
    }

    private static void ReorderLineSegment(
        List<Letter> letters, BidiClass[] classes, int segStart, int segEnd, bool ascending)
    {
        bool anyRtl = false;
        bool joinDigits = true;
        for (int k = segStart; k <= segEnd; k++)
        {
            if (classes[k] == BidiClass.StrongRtl) anyRtl = true;
            else if (classes[k] == BidiClass.Other) joinDigits = false;
        }
        if (!anyRtl) return;

        int i = segStart;
        while (i <= segEnd)
        {
            var c = classes[i];
            bool starter = c == BidiClass.StrongRtl ||
                           (joinDigits && c == BidiClass.Digit);
            if (!starter)
            {
                i++;
                continue;
            }

            // Extend the run: strong-RTL letters (and digits, when joining),
            // plus neutrals strictly BETWEEN two members (end stays on the
            // last member, so trailing neutrals never join). Any other
            // character terminates the run.
            int start = i, end = i;
            bool hasRtl = c == BidiClass.StrongRtl;
            int j = i + 1;
            while (j <= segEnd)
            {
                var cj = classes[j];
                if (cj == BidiClass.StrongRtl) { end = j; hasRtl = true; j++; }
                else if (joinDigits && cj == BidiClass.Digit) { end = j; j++; }
                else if (cj == BidiClass.Neutral) { j++; }
                else break;
            }

            // Ascending X ⇒ the stream painted the run left-to-right, i.e.
            // visual order; reordering yields logical order. Descending X ⇒
            // already logical (glyphs positioned right-to-left explicitly).
            // Digit-only stretches (hasRtl false) are never touched.
            if (hasRtl && end > start && (ascending
                    ? letters[end].StartX > letters[start].StartX
                    : letters[end].StartX < letters[start].StartX))
            {
                var map = BuildRunReversalMap(
                    start, end,
                    k => classes[k],
                    k => IsNumberSeparatorLetter(letters[k]));
                var copy = letters.GetRange(start, end - start + 1);
                for (int k = start; k <= end; k++)
                    letters[map[k - start]] = copy[k - start];
            }

            i = end + 1;
        }
    }

    /// <summary>
    /// Apply the same run reordering to a plain string (no geometry
    /// available, so ascending X — the visual-order case — is assumed, and
    /// the whole string is treated as one line). Used to bridge between raw
    /// content-stream operator text (visual order) and the logically-ordered
    /// page letter sequence: applying this to an operator's decoded text
    /// reproduces what <see cref="ReorderVisualRtlRuns"/> did to its letters.
    /// </summary>
    internal static string ReverseRtlRunsInString(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        return ApplyPermutation(text, BuildRtlRunPermutation(text));
    }

    /// <summary>
    /// Like <see cref="ReverseRtlRunsInString(string)"/> but with the
    /// pre-digit-island rule: digits always terminate runs. The letter-side
    /// reorder decides digit joining from the WHOLE line's content, which a
    /// single operator's text cannot see (strong-LTR text elsewhere on the
    /// line, split operators), so callers matching operator text should try
    /// the primary form first and fall back to this one.
    /// </summary>
    internal static string ReverseRtlRunsInStringWithoutDigitJoining(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        return ApplyPermutation(text, BuildRtlRunPermutationWithoutDigitJoining(text));
    }

    /// <summary>
    /// Permutation for <see cref="ReverseRtlRunsInString(string)"/>: element
    /// <c>i</c> is the index the character at <c>i</c> moves to. Characters
    /// outside RTL runs map to themselves. Digit islands join the runs as
    /// order-preserving blocks unless the text contains strong-LTR content
    /// (mirroring the line-level rule in <see cref="ReorderVisualRtlRuns"/>).
    /// </summary>
    internal static int[] BuildRtlRunPermutation(string text) =>
        BuildStringPermutation(text, joinDigits: !ContainsOther(text));

    /// <summary>
    /// Permutation with the pre-digit-island rule (digits terminate runs);
    /// see <see cref="ReverseRtlRunsInStringWithoutDigitJoining"/>.
    /// </summary>
    internal static int[] BuildRtlRunPermutationWithoutDigitJoining(string text) =>
        BuildStringPermutation(text, joinDigits: false);

    private static int[] BuildStringPermutation(string text, bool joinDigits)
    {
        var map = new int[text.Length];
        for (int k = 0; k < text.Length; k++) map[k] = k;

        int i = 0;
        while (i < text.Length)
        {
            var c = Classify(text[i]);
            bool starter = c == BidiClass.StrongRtl ||
                           (joinDigits && c == BidiClass.Digit);
            if (!starter)
            {
                i++;
                continue;
            }

            int start = i, end = i;
            bool hasRtl = c == BidiClass.StrongRtl;
            int j = i + 1;
            while (j < text.Length)
            {
                var cj = Classify(text[j]);
                if (cj == BidiClass.StrongRtl) { end = j; hasRtl = true; j++; }
                else if (joinDigits && cj == BidiClass.Digit) { end = j; j++; }
                else if (cj == BidiClass.Neutral) { j++; }
                else break;
            }

            if (hasRtl && end > start)
            {
                var runMap = BuildRunReversalMap(
                    start, end,
                    k => Classify(text[k]),
                    k => IsNumberSeparatorChar(text[k]));
                for (int k = start; k <= end; k++)
                    map[k] = runMap[k - start];
            }

            i = end + 1;
        }

        return map;
    }

    /// <summary>
    /// Destination map for one visual-order run [<paramref name="start"/>..
    /// <paramref name="end"/>]: the run is mirrored, except that each digit
    /// island — a maximal stretch of digits, absorbing a single number
    /// separator flanked by digits (UAX #9 rule W4) — moves as a block with
    /// its internal order preserved. Element <c>k - start</c> is the absolute
    /// index the element at <c>k</c> moves to. With no digits present this is
    /// a pure mirror, i.e. exactly the old whole-run reversal.
    /// </summary>
    private static int[] BuildRunReversalMap(
        int start, int end, Func<int, BidiClass> classAt, Func<int, bool> isSeparatorAt)
    {
        var map = new int[end - start + 1];
        int k = start;
        while (k <= end)
        {
            if (classAt(k) == BidiClass.Digit)
            {
                int islandStart = k, islandEnd = k;
                int j = k + 1;
                while (j <= end)
                {
                    if (classAt(j) == BidiClass.Digit) { islandEnd = j; j++; }
                    else if (isSeparatorAt(j) && j + 1 <= end && classAt(j + 1) == BidiClass.Digit)
                    {
                        islandEnd = j + 1;
                        j += 2;
                    }
                    else break;
                }

                int destStart = start + end - islandEnd;
                for (int m = islandStart; m <= islandEnd; m++)
                    map[m - start] = destStart + (m - islandStart);
                k = islandEnd + 1;
            }
            else
            {
                map[k - start] = start + end - k;
                k++;
            }
        }

        return map;
    }

    private static string ApplyPermutation(string text, int[] map)
    {
        var result = new char[text.Length];
        for (int i = 0; i < text.Length; i++)
            result[map[i]] = text[i];
        return new string(result);
    }

    /// <summary>True when any character of <paramref name="text"/> is a strong-RTL character.</summary>
    internal static bool ContainsStrongRtl(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var c in text)
            if (IsStrongRtlChar(c)) return true;
        return false;
    }

    private static bool ContainsOther(string text)
    {
        foreach (var c in text)
            if (Classify(c) == BidiClass.Other) return true;
        return false;
    }

    private static BidiClass Classify(char c)
    {
        if (IsDigitChar(c)) return BidiClass.Digit;
        if (IsStrongRtlChar(c)) return BidiClass.StrongRtl;
        if (IsNeutralChar(c)) return BidiClass.Neutral;
        return BidiClass.Other;
    }

    /// <summary>
    /// A glyph with no width, drawn on the letter it belongs to. LibreOffice maps such a
    /// mark to a Latin letter, which would otherwise make the line mixed and leave the
    /// pieces in the order they were drawn (#2611). A right-to-left letter of no width is
    /// still a letter: XeLaTeX draws some Arabic forms that way.
    /// </summary>
    internal static bool IsCombiningMark(Letter letter)
    {
        if (!string.IsNullOrEmpty(letter.Value))
        {
            foreach (var c in letter.Value)
                if (MatchingNormalization.IsCombiningMark(c)) return true;
        }
        if (letter.Width > 0.05) return false;
        return string.IsNullOrEmpty(letter.Value)
            || !TextSelectionEngine.ContainsStrongRtl(letter.Value);
    }

    /// <summary>
    /// A combining mark drawn on its letter with no advance. Marks that take their own
    /// width stay in place order: attaching those by nearest start moves a Hebrew point
    /// onto the next letter and splits the word (#725).
    /// </summary>
    internal static bool IsZeroWidthMark(Letter letter)
    {
        if (letter.Width > 0.05 || string.IsNullOrEmpty(letter.Value)) return false;
        foreach (var c in letter.Value)
            if (MatchingNormalization.IsCombiningMark(c)) return true;
        return false;
    }

    /// <summary>
    /// Put each combining mark immediately after the letter it stands on, in reading order.
    /// Place order sorts by where a glyph starts, so a mark at the same place as its letter
    /// can come out in front of it.
    /// </summary>
    private static void AttachCombiningMarks(List<Letter> letters)
    {
        for (int start = 0, end; start < letters.Count; start = end)
        {
            for (end = start + 1; end < letters.Count && IsSameLine(letters[end - 1], letters[end]);) end++;
            // Only a line with right-to-left letters was sorted by place. Any other, Thai for one,
            // still has its marks where its producer drew them.
            if (!HasRightToLeft(letters, start, end)) continue;
            var marks = new List<(Letter Mark, Letter? Host)>();
            for (var at = end - 1; at >= start; at--)
            {
                if (!IsZeroWidthMark(letters[at])) continue;
                var hostIndex = HostOf(letters, start, end, at);
                marks.Add((letters[at], hostIndex >= 0 ? letters[hostIndex] : null));
                letters.RemoveAt(at);
                end--;
            }
            marks.Reverse();
            foreach (var (mark, host) in marks)
            {
                var hostAt = host is null ? -1 : letters.IndexOf(host, start);
                if (hostAt < 0 || hostAt >= end)
                {
                    letters.Insert(end, mark);
                    end++;
                    continue;
                }
                var insert = hostAt + 1;
                while (insert < end && IsZeroWidthMark(letters[insert])) insert++;
                letters.Insert(insert, mark);
                end++;
            }
        }
    }

    private static bool HasRightToLeft(List<Letter> letters, int start, int end)
    {
        for (var i = start; i < end; i++)
            if (LetterGeometry.ContainsStrongRtl(letters[i].Value)) return true;
        return false;
    }

    private static int HostOf(List<Letter> letters, int start, int end, int mark)
    {
        var x = letters[mark].StartX;

        // A mark drawn where two letters meet touches both. It belongs to the one it follows.
        var before = mark - 1;
        while (before >= start && IsZeroWidthMark(letters[before])) before--;
        if (before >= start && !string.IsNullOrWhiteSpace(letters[before].Value)
            && x >= letters[before].StartX - 0.05
            && x <= letters[before].StartX + Math.Max(letters[before].Width, 0) + 0.05)
            return before;

        var best = -1;
        var bestDistance = double.MaxValue;
        for (var i = start; i < end; i++)
        {
            if (i == mark || IsZeroWidthMark(letters[i]) || string.IsNullOrWhiteSpace(letters[i].Value))
                continue;
            var left = letters[i].StartX;
            var right = left + Math.Max(letters[i].Width, 0);
            var distance = x < left ? left - x : x > right ? x - right : 0;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }
        return bestDistance <= 2 ? best : -1;
    }

    private static BidiClass Classify(Letter letter)
    {
        if (IsZeroWidthMark(letter)) return BidiClass.Neutral;
        var value = letter.Value;
        if (string.IsNullOrEmpty(value)) return BidiClass.Other;

        // Any strong-RTL scalar makes the letter strong-RTL (multi-char
        // values come from ligature ToUnicode expansions).
        foreach (var c in value)
            if (IsStrongRtlChar(c)) return BidiClass.StrongRtl;

        bool allDigits = true;
        bool allNeutral = true;
        foreach (var c in value)
        {
            if (!IsDigitChar(c)) allDigits = false;
            if (!IsNeutralChar(c)) allNeutral = false;
        }
        if (allDigits) return BidiClass.Digit;
        if (allNeutral) return BidiClass.Neutral;
        return BidiClass.Other;
    }

    /// <summary>
    /// Strong-RTL scalar: the U+0590–U+08FF stretch (Hebrew, Arabic, Syriac,
    /// Arabic Supplement, Thaana, NKo, Samaritan, Mandaic, Arabic Extended)
    /// minus the Arabic-Indic digit ranges (bidi class AN, not R/AL), plus
    /// the Hebrew and Arabic presentation-form blocks.
    /// </summary>
    internal static bool IsStrongRtlChar(char c)
    {
        if (c >= '\u0660' && c <= '\u0669') return false; // Arabic-Indic digits (bidi AN)
        if (c >= '\u06F0' && c <= '\u06F9') return false; // Extended Arabic-Indic digits (bidi AN)
        if (c >= '\u0590' && c <= '\u08FF') return true;  // Hebrew ... Arabic Extended
        if (c >= '\uFB1D' && c <= '\uFB4F') return true;  // Hebrew presentation forms
        if (c >= '\uFB50' && c <= '\uFDFF') return true;  // Arabic presentation forms A
        if (c >= '\uFE70' && c <= '\uFEFF') return true;  // Arabic presentation forms B
        return false;
    }

    /// <summary>
    /// Shared Arabic/Hebrew editor paragraph direction (#1959). Skip digits,
    /// marks and punctuation before the first letter; do not infer direction
    /// from an RTL word appearing later in an otherwise LTR paragraph.
    /// </summary>
    internal static bool FirstStrongLetterIsRtl(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var rune in text.EnumerateRunes())
            if (Rune.IsLetter(rune))
                return rune.Value <= char.MaxValue && IsStrongRtlChar((char)rune.Value);
        return false;
    }

    /// <summary>Digits: European (bidi EN) and Arabic-Indic (bidi AN).</summary>
    private static bool IsDigitChar(char c) =>
        (c >= '0' && c <= '9') ||
        (c >= '\u0660' && c <= '\u0669') ||
        (c >= '\u06F0' && c <= '\u06F9');

    /// <summary>
    /// UAX #9 number separators (classes CS and ES): a single one between
    /// two digits is part of the number (rule W4) and travels with it.
    /// </summary>
    private static bool IsNumberSeparatorChar(char c) =>
        c == '.' || c == ',' || c == ':' || c == '/' || c == '+' || c == '-';

    private static bool IsNumberSeparatorLetter(Letter letter) =>
        letter.Value is { Length: 1 } v && IsNumberSeparatorChar(v[0]);

    /// <summary>
    /// U+FFFE and U+FFFF count too (#2608): they are not characters. XeLaTeX maps a glyph its
    /// font lacks to U+FFFF, and read as a left-to-right letter it cut the line in two.
    /// </summary>
    private static bool IsNeutralChar(char c) =>
        char.IsWhiteSpace(c) || char.IsPunctuation(c) || char.IsSymbol(c) || c >= '\uFFFE';

    private static bool IsSameLine(Letter a, Letter b) =>
        Math.Abs(a.StartY - b.StartY) <= SameLineToleranceY;
}
