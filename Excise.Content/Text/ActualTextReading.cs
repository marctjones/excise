using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Text;

/// <summary>
/// One marked-content span with an <c>/ActualText</c> (ISO 32000-2 §14.9.4), shared by
/// every <see cref="Letter"/> it encloses (#2607). The instance identifies the span.
/// </summary>
internal sealed class ActualTextSpan(string text, PdfDictionary? widget)
{
    /// <summary>What the span's glyphs really say.</summary>
    public string Text { get; } = text;

    /// <summary>The widget whose appearance the span is in (<see cref="Letter.SourceWidget"/>).</summary>
    public PdfDictionary? Widget { get; } = widget;

    /// <summary>How many letters the span encloses.</summary>
    public int LetterCount { get; set; }
}

/// <summary>
/// A page's letters read through <c>/ActualText</c> (#2607): the second of the two
/// readings of a page. <see cref="PdfPage.Letters"/> is the first, what the glyphs
/// themselves say. Page text, words, search and copy read this one, as MuPDF and
/// Poppler do; redaction searches both, because an <c>/ActualText</c> that says
/// something harmless must not hide the glyphs a person sees (#1191).
/// </summary>
/// <remarks>
/// <para>Where a span's glyphs already read as its text, its letters are used as they
/// are. Glyphs that agree at either end of the span keep their own letters too. What is
/// left between them is one letter whose value is the rest of the text: which of those
/// glyphs draws which character is not known, only that together they draw all of them.
/// Rest that is more than one word gets a letter per word, each over its share of the
/// glyphs, so that word search works; that share is a guess, and
/// <see cref="Located"/> says so.</para>
///
/// <para>In a right-to-left line, punctuation drawn after the rest of the line is read where
/// it stands (<see cref="PlaceLateMarks"/>), and so is a word (<see cref="PlaceLateRuns"/>). In any other
/// line, the parts of one word are read together (<see cref="WordParts"/>).</para>
///
/// <para>A span only partly present in the letters given (a selection that starts inside
/// it) and a span with an empty text are read as their glyphs.</para>
/// </remarks>
internal sealed class ActualTextReading
{
    private readonly List<IReadOnlyList<Letter>> _sources = new();
    private readonly List<bool> _located = new();
    private readonly List<Letter> _letters = new();

    /// <summary>The letters of this reading, in the order of the letters it was made from.</summary>
    public IReadOnlyList<Letter> Letters => _letters;

    /// <summary>The page letters that letter <paramref name="index"/> of <see cref="Letters"/> stands for.</summary>
    public IReadOnlyList<Letter> Sources(int index) => _sources[index];

    /// <summary>Whether <see cref="Sources"/> are known to draw that letter's text, all of it and nothing else.</summary>
    public bool Located(int index) => _located[index];

    private ActualTextReading() { }

    /// <summary>The letters of the second reading; the same list when it changes nothing.</summary>
    public static IReadOnlyList<Letter> Read(IReadOnlyList<Letter> letters) => Of(letters)?.Letters ?? letters;

    /// <summary>The second reading of <paramref name="letters"/>, or null when it is the glyphs' own.</summary>
    public static ActualTextReading? Of(IReadOnlyList<Letter> letters)
    {
        Dictionary<ActualTextSpan, List<Letter>>? members = null;
        foreach (var letter in letters)
        {
            if (letter.ActualText is not { Text.Length: > 0 } span) continue;
            members ??= new Dictionary<ActualTextSpan, List<Letter>>();
            if (!members.TryGetValue(span, out var list)) members[span] = list = new List<Letter>();
            list.Add(letter);
        }
        members ??= new Dictionary<ActualTextSpan, List<Letter>>();
        foreach (var (span, list) in members.ToList())
            if (list.Count != span.LetterCount || string.Concat(list.Select(l => l.Value)) == span.Text)
                members.Remove(span);
        if (members.Count == 0 && !letters.Any(l => RightToLeftLetters.AreIn(l.Value)) && WordParts.Order(letters) == null) return null;

        var reading = new ActualTextReading();
        var done = new HashSet<ActualTextSpan>();
        foreach (var letter in letters)
        {
            if (letter.ActualText is not { } span || !members.TryGetValue(span, out var list))
                reading.Keep(letter);
            else if (done.Add(span))   // the whole span reads where its first letter is
                reading.Replace(list, span.Text);
        }
        var joined = WordParts.Order(reading._letters);
        if (joined != null) reading.Rearrange(0, joined);
        return reading.PlaceLateMarks() || members.Count > 0 || joined != null ? reading : null;
    }

    /// <summary>
    /// #2607: put punctuation and numbers of a right-to-left line where they stand on the page.
    /// LibreOffice draws the ones its font lacks after the rest of the line, so in the order of
    /// the file every comma of a Hebrew line comes at its end. Typst draws the line from left
    /// to right, so its full stop comes first (<see cref="ClosingMarks"/>).
    /// </summary>
    /// <remarks>
    /// Otherwise only a mark that lies to the right of what it follows, and fits a gap between two
    /// consecutive letters of its line, touching one of them. A line with Latin or other
    /// left-to-right letters is left alone, as in <see cref="BidiReorderer"/>. The page's own
    /// letters keep their order: redaction finds an operator's text in them as one run.
    /// </remarks>
    private bool PlaceLateMarks()
    {
        var moved = false;
        for (int start = 0, end; start < _letters.Count; start = end)
        {
            for (end = start + 1; end < _letters.Count && OnLineOf(_letters[end - 1], _letters[end]);) end++;
            var line = _letters.GetRange(start, end - start);
            if (!line.Exists(l => RightToLeftLetters.AreIn(l.Value))
                || line.Exists(l => !BidiReorderer.IsCombiningMark(l)
                    && l.Value.Any(char.IsLetter) && !RightToLeftLetters.AreIn(l.Value)))
                continue;

            moved |= PlaceLateRuns(start, end);
            for (var at = start + 1; at < end;)
            {
                var count = MarkLength(at, end);
                if (count > 0 && Home(start, at, count) is { } home)
                {
                    Move(_letters, at, count, home);
                    Move(_sources, at, count, home);
                    Move(_located, at, count, home);
                    moved = true;
                }
                at += Math.Max(count, 1);
            }

            // A bullet drawn before the line stays first.
            var head = start;
            while (head < end - 1 && !IsClosing(_letters[head].Value)
                   && !RightToLeftLetters.AreIn(_letters[head].Value) && Box(head).Left > Box(end - 1).Right) head++;
            var closing = ClosingMarks(head, end);
            if (closing > 0)
            {
                // Drawn left to right, so what stands farthest left is read last.
                _letters.Reverse(head, closing);
                _sources.Reverse(head, closing);
                _located.Reverse(head, closing);
                Move(_letters, head, closing, end - closing);
                Move(_sources, head, closing, end - closing);
                Move(_located, head, closing, end - closing);
                moved = true;
            }
        }
        return moved;

        static void Move<T>(List<T> list, int from, int count, int to)
        {
            var items = list.GetRange(from, count);
            list.RemoveRange(from, count);
            list.InsertRange(to, items);
        }
    }

    /// <summary>
    /// #2611: put the parts of a right-to-left line that are drawn after the rest where they stand. LibreOffice
    /// draws a word with an accent last, and the line's first word then reads after its last one, so a phrase
    /// that runs over the line's end or start was neither found nor reported. Returns whether anything moved.
    /// </summary>
    /// <remarks>
    /// The parts keep the order of their own letters where they lie side by side on one line of text. Parts that
    /// overlap, such as a word drawn in pieces (#2803), or that stand farther apart than words do are read letter
    /// by letter, by place.
    /// </remarks>
    private bool PlaceLateRuns(int start, int end)
    {
        var runs = new List<(int Start, int Count, double Left, double Right)>();
        for (var i = start; i < end; i++)
        {
            var box = Box(i);
            if (i > start && Continues(i))
            {
                var run = runs[^1];
                runs[^1] = (run.Start, run.Count + 1, Math.Min(run.Left, box.Left), Math.Max(run.Right, box.Right));
            }
            else runs.Add((i, 1, box.Left, box.Right));
        }
        if (runs.Count == 1) return false;

        var size = Size(start);
        var placed = runs.OrderByDescending(r => r.Right).ToList();
        var gaps = placed.Zip(placed.Skip(1), (right, left) => right.Left - left.Right).ToList();
        if (gaps.Exists(gap => gap < -0.2 * size)) return PlaceEachLetter(start, end);
        if (placed.SequenceEqual(runs)) return false;
        if (gaps.Exists(gap => gap > 2 * size))
            // A sign that far off says nothing about where it is read.
            return runs.TrueForAll(r => _letters.GetRange(r.Start, r.Count).Exists(l => l.Value.Any(char.IsLetterOrDigit)))
                && PlaceEachLetter(start, end);

        Rearrange(start, placed.SelectMany(r => Enumerable.Range(r.Start, r.Count)).ToList());
        return true;

        // The next letter stands left of the last one, or is a mark over it. Figures run the other way.
        bool Continues(int i)
        {
            var (last, next, em) = (Box(i - 1), Box(i), Size(i));
            if (next.Right <= last.Right + 0.1 * em) return last.Left - next.Right < em;
            return !RightToLeftLetters.AreIn(_letters[i].Value) && !string.IsNullOrWhiteSpace(_letters[i].Value)
                && !RightToLeftLetters.AreIn(_letters[i - 1].Value) && !string.IsNullOrWhiteSpace(_letters[i - 1].Value)
                && Math.Abs(next.Left - last.Right) < 0.1 * em;
        }
    }

    private bool PlaceEachLetter(int start, int end)
    {
        var line = _letters.GetRange(start, end - start);
        if (!BidiReorderer.TryReorderLineByPlace(line)) return false;
        var indexOf = new Dictionary<Letter, int>(ReferenceEqualityComparer.Instance);
        for (var i = start; i < end; i++) indexOf[_letters[i]] = i;
        Rearrange(start, line.ConvertAll(letter => indexOf[letter]));
        return true;
    }

    /// <summary>Put the letters at <paramref name="order"/> one after the other from <paramref name="start"/>.</summary>
    private void Rearrange(int start, List<int> order)
    {
        Apply(_letters);
        Apply(_sources);
        Apply(_located);

        void Apply<T>(List<T> list)
        {
            var items = order.ConvertAll(i => list[i]);
            for (var i = 0; i < items.Count; i++) list[start + i] = items[i];
        }
    }

    /// <summary>
    /// How many letters at the start of a line are its closing punctuation: a line drawn from
    /// left to right, as Typst draws it, starts with the full stop at its left end.
    /// </summary>
    private int ClosingMarks(int start, int end)
    {
        var count = 0;
        var marks = false;
        for (; start + count < end && (string.IsNullOrWhiteSpace(_letters[start + count].Value) || IsClosing(_letters[start + count].Value)); count++)
            marks |= !string.IsNullOrWhiteSpace(_letters[start + count].Value);
        if (!marks || start + count >= end) return 0;

        var last = Box(end - 1);
        var gap = last.Left - Box(start + count - 1).Right;
        return end - start > count && Math.Abs(gap) < 0.1 * Size(end - 1)
            && RightToLeftLetters.AreIn(_letters[end - 1].Value) ? count : 0;
    }

    private static bool IsClosing(string value) => value is "." or "," or ";" or ":" or "!" or "?" or "\u060C" or "\u061B" or "\u061F" or "\u06D4";

    /// <summary>How many letters from <paramref name="at"/> are one mark or one number, drawn without a gap.</summary>
    private int MarkLength(int at, int end)
    {
        var count = 0;
        while (at + count < end && IsMark(_letters[at + count].Value)
               && (count == 0 || Math.Abs(Box(at + count).Left - Box(at + count - 1).Right) < 0.1 * Size(at)))
            count++;
        return count;

        static bool IsMark(string value) =>
            value.Length > 0 && value.All(c => char.IsDigit(c) || char.IsPunctuation(c) || char.IsSymbol(c));
    }

    /// <summary>The index the mark belongs at, or null when it is not out of place or fits nowhere.</summary>
    private int? Home(int start, int at, int count)
    {
        var (left, right, size) = (Box(at).Left, Box(at + count - 1).Right, Size(at));
        if (left < Box(at - 1).Right) return null;
        for (var i = start + 1; i < at; i++)
        {
            // The line runs right to left: the letter before lies to the right.
            var (before, after) = (Box(i - 1).Left - right, left - Box(i).Right);
            if (before > -0.1 * size && after > -0.1 * size && Math.Min(before, after) < 0.1 * size)
                return i;
        }
        return null;
    }

    private PdfRectangle Box(int index) => TextSelectionEngine.Frame(_letters[index]).Normalize();

    private double Size(int index) => Math.Max(_letters[index].FontSize, Box(index).Height);

    private void Keep(Letter letter) => Add(letter, new[] { letter }, located: true);

    private void Add(Letter letter, IReadOnlyList<Letter> sources, bool located)
    {
        _letters.Add(letter);
        _sources.Add(sources);
        _located.Add(located);
    }

    private void Replace(List<Letter> glyphs, string text)
    {
        // The glyphs that already say their part of the text, from each end.
        int head = 0, tail = 0, from = 0, to = text.Length;
        while (head < glyphs.Count && Agrees(glyphs[head].Value, from, atEnd: false))
            from += glyphs[head++].Value.Length;
        while (tail < glyphs.Count - head && Agrees(glyphs[^(tail + 1)].Value, to, atEnd: true))
            to -= glyphs[^(++tail)].Value.Length;

        // Glyphs with no text left, or text with no glyph left: the neighbour takes it.
        if (head + tail == glyphs.Count || from == to)
        {
            if (head > 0) from -= glyphs[--head].Value.Length;
            else to += glyphs[^(tail--)].Value.Length;
        }

        for (var i = 0; i < head; i++) Keep(glyphs[i]);
        ReplaceAll(glyphs.GetRange(head, glyphs.Count - head - tail), text[from..to]);
        for (var i = glyphs.Count - tail; i < glyphs.Count; i++) Keep(glyphs[i]);

        bool Agrees(string value, int at, bool atEnd) =>
            value.Length > 0 && value.Length <= to - from
            && string.CompareOrdinal(text, atEnd ? at - value.Length : at, value, 0, value.Length) == 0;
    }

    /// <summary>Glyphs of which none is known to draw a given character of <paramref name="text"/>.</summary>
    private void ReplaceAll(List<Letter> glyphs, string text)
    {
        var words = Words(text);
        if (words.Count == 1)
        {
            Add(Merged(glyphs, text), glyphs, located: !SpansLines(glyphs));
            return;
        }
        foreach (var (start, length) in words)
        {
            var first = Math.Min((int)((long)start * glyphs.Count / text.Length), glyphs.Count - 1);
            var end = Math.Clamp((int)((long)(start + length) * glyphs.Count / text.Length), first + 1, glyphs.Count);
            var share = glyphs.GetRange(first, end - first);
            Add(Merged(share, text.Substring(start, length)), share, located: false);
        }
    }

    /// <summary>The runs of blank and of non-blank characters of <paramref name="text"/>, blanks one by one.</summary>
    private static List<(int Start, int Length)> Words(string text)
    {
        var words = new List<(int, int)>();
        for (var i = 0; i < text.Length;)
        {
            var end = i + 1;
            if (!char.IsWhiteSpace(text[i]))
                while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
            words.Add((i, end - i));
            i = end;
        }
        return words;
    }

    private static bool SpansLines(List<Letter> glyphs) => glyphs.Exists(g => !OnLineOf(glyphs[0], g));

    private static bool OnLineOf(Letter a, Letter b)
    {
        if (TextSelectionEngine.WritingModeChanges(a, b)) return false;
        var (fa, fb) = (TextSelectionEngine.Frame(a).Normalize(), TextSelectionEngine.Frame(b).Normalize());
        return Math.Abs((fa.Bottom + fa.Top) - (fb.Bottom + fb.Top)) <= Math.Min(fa.Height, fb.Height);
    }

    /// <summary>One letter that says <paramref name="value"/> over the glyphs that share the first one's line.</summary>
    private static Letter Merged(List<Letter> glyphs, string value)
    {
        var first = glyphs[0];
        var line = glyphs.Where(g => OnLineOf(first, g)).ToList();
        // The glyph the pen reaches first along the line: a right-to-left span lists its last one first.
        var start = line.MinBy(g => TextSelectionEngine.Frame(g).Normalize().Left)!;
        var left = TextSelectionEngine.Frame(start).Normalize().Left;
        var last = line.MaxBy(g => TextSelectionEngine.Frame(g).Normalize().Right)!;
        var boxes = line.Select(g => g.GlyphRectangle.Normalize()).ToList();
        return new Letter(
            value,
            line.Count == 1 ? first.GlyphRectangle : new PdfRectangle(
                boxes.Min(b => b.Left), boxes.Min(b => b.Bottom), boxes.Max(b => b.Right), boxes.Max(b => b.Top)),
            first.FontSize, first.FontName, start.StartX, start.StartY,
            line.Count == 1 ? first.Width : TextSelectionEngine.Frame(last).Normalize().Right - left,
            first.CharacterCode, first.CodeByteLength)
        {
            IsCidFont = first.IsCidFont,
            IsVerticalWriting = first.IsVerticalWriting,
            IsInHiddenOptionalContent = first.IsInHiddenOptionalContent,
            TextRenderMode = first.TextRenderMode,
            MarkedContentId = first.MarkedContentId,
            BaselineAngle = first.BaselineAngle,
            CharSpacingAfter = last.CharSpacingAfter,
            SourceWidget = first.SourceWidget,
        };
    }
}
