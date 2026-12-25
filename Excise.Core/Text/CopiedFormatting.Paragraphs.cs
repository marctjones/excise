using System.Globalization;
using System.Text.RegularExpressions;
using Excise.Core.Document;

namespace Excise.Core.Text;

/// <summary>Which lines of a page make one paragraph (#2771), also over the end of a column or page (#2772).</summary>
internal static partial class CopiedFormatting
{
    /// <summary>The end of the last paragraph written, which the top of the next column or page may carry on.</summary>
    /// <param name="Lines">The lines of its page; its block is <paramref name="Count"/> of them from <paramref name="First"/>.</param>
    private sealed record OpenEnd(Paragraph Paragraph, string Text, Style[] Styles, Line Last, List<Line> Lines, int First, int Count);

    // The dots of a table of contents, up to the page number, or a blank to fill in that ends the
    // line: the next line is an entry of its own, or the label under the blank.
    [GeneratedRegex(@"(\.\s?){5}|_{3}$")]
    private static partial Regex Leader();

    // "(a)" and "2.1", which are no list items: a list would write them differently.
    [GeneratedRegex(@"^(\((?<own>\d{1,3}|[A-Za-z]{1,2}|[ivxlcIVXLC]{1,6})\)\s*|(?<above>(\d{1,3}\.)+)(?<own>\d{1,3})\.?\s+)(?=\S)")]
    private static partial Regex ClauseNumber();

    [GeneratedRegex(@"[.!?:;—–][""'”’)\]]*$|; (and|or)$")]
    private static partial Regex SentenceEnd();

    // The number of a footnote, where it is not raised: "2Counted by hand", "2 Counted by hand", "(2) OJ C 204".
    [GeneratedRegex(@"^(?:(?<note>\d{1,3})\s?|\((?<note>\d{1,3})\s?\)\s?)(?=[^\d\s.,:;)%])")]
    private static partial Regex NoteNumber();

    // "twenty-four", which contracts write out, keeps its hyphen.
    [GeneratedRegex(@"(?i)\b(twen|thir|for|fif|six|seven|eigh|nine)ty-\n(one|two|three|four|five|six|seven|eight|nine)\b")]
    private static partial Regex BrokenNumber();

    // "non-exclusive" and "nonexclusive" are both in use, so what the page writes elsewhere decides.
    [GeneratedRegex(@"\bnon-\p{Ll}", RegexOptions.IgnoreCase)]
    private static partial Regex HyphenatedNon();

    [GeneratedRegex(@"\bnon(?!etheless)\p{Ll}{4,}", RegexOptions.IgnoreCase)]
    private static partial Regex SolidNon();

    [GeneratedRegex(@"-\n[0-9]{1,2} ")]
    private static partial Regex NumberAfterBreak();

    [GeneratedRegex(@"\p{L}+-\n\p{Ll}+")]
    private static partial Regex BrokenWord();

    [GeneratedRegex(@"\p{L}\u00AD\p{L}")]
    private static partial Regex SoftHyphenInLine();

    /// <summary>
    /// Whether <paramref name="lines"/>[<paramref name="at"/>] cannot belong to the paragraph that starts at
    /// <paramref name="first"/> and holds every line in between.
    /// </summary>
    private static bool StartsBlock(string text, Style[] styles, List<Line> lines, int first, int at)
    {
        var (start, previous, line) = (lines[first], lines[at - 1], lines[at]);
        if (line.IsMidWord) return IsTopOfColumn(previous, line);
        if (line.IsRunning || previous.IsRunning) return true;
        // Beside the text, as a note in the margin is. A selection can start with the end of a line.
        if (line.Upright && previous.Upright && ((at > 1 && line.Right < previous.Left) || line.Left > previous.Right)) return true;
        if (line.AfterTable || line.InTable != previous.InTable || line.Item != null || line.StartsWithNote || IsTopOfColumn(previous, line)) return true;
        // Three digits are a page or section number that a wrapped line happens to start with ("at / 708. Because"),
        // and a letter that is not part of a list is a name ("Smith / v. Jones", "by / J. Smith").
        if (TextSelectionEngine.TryGetListMarker(text[line.Start..line.End], out var marker)
            && marker.Count(char.IsDigit) < 3 && !(marker.EndsWith('.') && char.IsLetter(marker[0]))) return true;
        if (!SameSize(previous, line)) return true;
        // A heading that fills its line (#2799).
        if (IsBold(previous) && !IsBold(line) && !IsBoldAt(line.Start) && !RunsOn(text, previous, text[line.Start])) return true;
        // Text back at the margin after the indented lines of a list item, unless only its first line is set in (#2797).
        if (start.Item != null && !IsFirstLineSetIn() && line.Left < start.Left + (previous.Left > start.Left + 0.5 * start.Size ? 0.3 : -0.5) * start.Size) return true;
        if (line.InTable || !previous.Upright || !line.Upright) return line.AfterGap;
        // Set in the middle, as a heading is. Words selected from inside a line start further right too.
        if (Math.Abs(line.Left - previous.Left) > 10 * line.Size && (at > 1 || line.Left > previous.Left)) return true;
        if (Mark(start) is { } mark && mark == Mark(line)) return true;
        if (NoteOf(text, start) is { } note && NoteOf(text, line) == note + 1 && EndsSentence(text, previous)) return true;

        var isFull = ReachesMargin(lines, at - 1, line);
        // "(2)" also starts a wrapped line that refers to a clause ("set forth in paragraph / (2) are met").
        if (HasClauseNumber(text, line)
            && (!isFull || EndsSentence(text, previous)
                || (at - 1 > first && line.Left > previous.Left + 0.5 * line.Size)
                || (FollowsClause(text, start, line) && Math.Abs(line.Left - start.Left) < 0.3 * line.Size))) return true;

        // More room above than between the lines beside it.
        var room = previous.Baseline - line.Baseline;
        var usual = double.PositiveInfinity;
        if (at - 1 > first) usual = lines[at - 2].Baseline - previous.Baseline;
        if (at + 1 < lines.Count && lines[at + 1].Upright && SameSize(line, lines[at + 1]) && !IsTopOfColumn(line, lines[at + 1]))
            usual = Math.Min(usual, line.Baseline - lines[at + 1].Baseline);
        var extra = line.HasRaised || (isFull && RunsOn(text, previous, text[line.Start])) ? 0.5 : 0.25;
        if (room > usual + extra * line.Size) return true;
        // Wide line spacing all through is no gap.
        if (line.AfterGap && !(isFull && usual < 3 * line.Size)) return true;

        return isFull && IsIndented(text, lines, first, at);

        bool IsFirstLineSetIn() => start.Left - line.Left > 0.8 * line.Size && (at - 1 == first
            ? ReachesMargin(lines, first, line) && !EndsSentence(text, start)
            : Math.Abs(line.Left - previous.Left) < 0.3 * line.Size);

        bool IsBoldAt(int c) => styles[c].Font?.Bold == true;

        bool IsBold(Line of) => Enumerable.Range(of.Start, of.End - of.Start).All(c => char.IsWhiteSpace(text[c]) || IsBoldAt(c));

        // A sign before each of several entries, such as the x of a ticked box.
        char? Mark(Line of) => of.End - of.Start > 2 && text[of.Start + 1] == ' ' && !(char.IsLetterOrDigit(text[of.Start]) && text[of.Start] is not ('x' or 'X'))
            ? text[of.Start] : null;
    }

    /// <summary>A first line set in from the margin, in text without room between its paragraphs.</summary>
    private static bool IsIndented(string text, List<Line> lines, int first, int at)
    {
        var (previous, line) = (lines[at - 1], lines[at]);
        var by = (line.Left - previous.Left) / line.Size;
        if (by is < 0.8 or > 8 || (lines[first].Item != null && previous.Left > lines[first].Left - 0.8 * line.Size) || (at - 1 == first && (HasClauseNumber(text, lines[first]) || NoteOf(text, lines[first]) != null))) return false;
        // Two lines at the margin before it: no hanging indent, where only the first line of an entry stands out.
        var afterMargin = at - 2 >= first && Math.Abs(lines[at - 2].Left - previous.Left) < 0.3 * line.Size;
        if (afterMargin) return true;
        // The last line of a hanging entry ends early; the first line of a paragraph does not.
        return at + 1 < lines.Count && !IsTopOfColumn(line, lines[at + 1])
            && Math.Abs(lines[at + 1].Left - previous.Left) < 0.3 * line.Size && ReachesMargin(lines, at, lines[at + 1]);
    }

    private static bool HasClauseNumber(string text, Line line) => !line.IsMidWord && ClauseNumber().IsMatch(text[line.Start..line.End]);

    /// <summary>"(b)" after "(a)", or "2.4" after "2.3".</summary>
    private static bool FollowsClause(string text, Line clause, Line line)
    {
        var (first, second) = (ClauseNumber().Match(text[clause.Start..clause.End]), ClauseNumber().Match(text[line.Start..line.End]));
        if (!first.Success || !second.Success || first.Groups["above"].Value != second.Groups["above"].Value) return false;
        return Read(second).Any(b => Read(first).Any(a => a.Kind == b.Kind && a.Number + 1 == b.Number));

        static List<ListItem> Read(Match number) =>
            Marker().Match(number.Groups["own"].Value + ". .") is { Success: true } marker ? Readings(marker, 0, Style.None, Style.None) : [];
    }

    private static int? NoteOf(string text, Line line) =>
        NoteNumber().Match(text[line.Start..line.End]) is { Success: true } match
            ? int.Parse(match.Groups["note"].Value, CultureInfo.InvariantCulture) : null;

    /// <summary>A footnote below text that ends with <paramref name="body"/>.</summary>
    private static bool IsNote(string text, Line line, Line body) =>
        line.Upright && line.Tallest < 0.95 * body.Tallest && line.Baseline < body.Baseline
        && (line.StartsWithNote || NoteOf(text, line) != null);

    private static bool SameSize(Line a, Line b) =>
        Math.Max(a.Size, b.Size) <= 1.15 * Math.Min(a.Size, b.Size) || Math.Max(a.Tallest, b.Tallest) <= 1.15 * Math.Min(a.Tallest, b.Tallest);

    private static bool IsTopOfColumn(Line previous, Line line) => line.Baseline >= previous.Baseline;

    private static bool EndsSentence(string text, Line line) => SentenceEnd().IsMatch(text[line.Start..line.End]);

    /// <summary>The words go on in the middle of a sentence, or of a word in capitals.</summary>
    private static bool RunsOn(string text, Line line, char next) =>
        (char.IsLower(next) && !EndsSentence(text, line))
        || (char.IsLetter(next) && text[line.End - 1] == SoftHyphen)
        || (char.IsUpper(next) && line.End - line.Start > 1 && text[line.End - 1] == '-' && char.IsUpper(text[line.End - 2]));

    /// <summary>
    /// Whether the first word of <paramref name="next"/> had no room left on a line, judged by the
    /// lines near it: one ends at about the same place, or none goes further.
    /// </summary>
    private static bool ReachesMargin(List<Line> lines, int at, Line next)
    {
        var line = lines[at];
        var room = Room(line, next);
        const int near = 100; // a map or drawing can have thousands of short lines
        var others = lines.Skip(at - near).Take(2 * near)
            .Where(other => other != line && other.Upright && SameSize(line, other) && other.Right > line.Left).ToList();
        return others.Any(other => other.Right >= line.Right - 0.3 * line.Size && other.Right < line.Right + room)
            || others.All(other => other.Right < line.Right + room);
    }

    /// <summary>How far before the margin a line can end because <paramref name="next"/> starts with a longer word.</summary>
    private static double Room(Line line, Line next) => next.FirstWord + 0.3 * line.Size;

    private const double MinimumWidthInEms = 18;

    /// <summary>
    /// Which lines of a block carry on into the next one, or null when it is not running text. A line
    /// was wrapped when the next word had no room left on it. Verse, addresses and forms break
    /// earlier than that or are narrow, and keep their line ends.
    /// </summary>
    private static bool[]? WrappedLines(string text, List<Line> page, int first, int count)
    {
        var block = page.GetRange(first, count);
        var (left, right) = (block.Min(l => l.Left), block.Max(l => l.Right));
        if (count < 2 || block.Any(l => !l.Upright)) return null;
        var isNarrow = right - left < MinimumWidthInEms * block[0].Size;
        if (isNarrow && (block.Skip(1).Any(l => l.AfterGap) || right - left < 0.6 * MinimumWidthInEms * block[0].Size
                         || block.Skip(1).Where((line, i) => !line.IsMidWord && !RunsOn(text, block[i], text[line.Start])).Any())) return null;
        var wrapped = new bool[count - 1];
        for (var i = 0; i < wrapped.Length; i++)
            wrapped[i] = block[i + 1].IsMidWord || (text[block[i].End - 1] == SoftHyphen && char.IsLetter(text[block[i + 1].Start])) || (!block[i].EndsHere && right - block[i].Right < Room(block[i], block[i + 1])
                && !MayBreakKoreanWord(text, block[i].End, block[i + 1].Start));
        // File names, addresses and codes below each other: text has more than one word on a line (#2798).
        for (var i = 0; i < wrapped.Length; i++)
            wrapped[i] &= block[i + 1].IsMidWord || text[block[i].End - 1] == SoftHyphen || !IsOneWord(block[i]) || !IsOneWord(block[i + 1]);
        // Of two lines the longer one is always "full", so the rest of the page or the words have to agree.
        if (count == 2 && !block[1].IsMidWord && !ReachesMargin(page, first, block[1]) && !RunsOn(text, block[0], text[block[1].Start])) return null;
        return wrapped.Count(w => w) * (isNarrow ? 1 : 2) >= wrapped.Length ? wrapped : null;

        // Chinese, Japanese and Thai have no spaces between words.
        bool IsOneWord(Line line) => !text.AsSpan(line.Start, line.End - line.Start).ContainsAnyExceptInRange('!', '\u024F');
    }

    /// <summary>
    /// Whether the last line of a column or page was wrapped into the next one. In justified text only a
    /// wrapped line ends exactly at the margin.
    /// </summary>
    private static bool IsFullAtEnd(List<Line> page, int first, int count, Line next)
    {
        var last = page[first + count - 1];
        if (!last.Upright || last.EndsHere || last.InTable) return false;
        var block = page.GetRange(first, count);
        var right = block.Max(l => l.Right);
        if (count >= 4 && block.SkipLast(1).Count(l => right - l.Right < 0.2 * l.Size) >= count - 2)
            return right - last.Right < 0.3 * last.Size;
        return right - last.Right < Room(last, next) && ReachesMargin(page, first + count - 1, next);
    }

    /// <summary>Whether the first line of a column or page carries on the paragraph before it.</summary>
    private static bool Continues(OpenEnd end, string text, Style[] styles, List<Line> lines, int first)
    {
        var line = lines[first];
        if (line.IsMidWord) return end.Text == text && end.Last.End == line.Start;
        if (line.IsRunning || end.Last.IsRunning) return false;
        // The next column is to the right. To the left there is a note in the margin.
        if (ReferenceEquals(end.Lines, lines) && line.Right < end.Last.Left) return false;
        if (!line.Upright || line.InTable || line.Item != null || line.StartsWithNote || !SameSize(end.Last, line)) return false;
        if (!IsFullAtEnd(end.Lines, end.First, end.Count, line)) return false;
        if (RunsOn(end.Text, end.Last, text[line.Start])) return true;
        if (styles[line.Start].Font?.Bold != end.Styles[end.Last.End - 1].Font?.Bold) return false;
        // A few words alone can be a heading.
        if (end.Last.Right - end.Last.Left < 0.6 * MinimumWidthInEms * end.Last.Size) return false;
        if (!EndsSentence(end.Text, end.Last)) return true;
        // A sentence ended with the line. A new paragraph would be set in, or have a number.
        var isIndented = first + 1 < lines.Count && !IsTopOfColumn(line, lines[first + 1])
            && line.Left > lines[first + 1].Left + 0.8 * line.Size;
        return !isIndented && !HasClauseNumber(text, line)
            && !TextSelectionEngine.TryGetListMarker(text[line.Start..line.End], out _);
    }

    private readonly record struct PlacedLine(string Text, Style[] Styles, Line Line)
    {
        public string Words => Text[Line.Start..Line.End];
    }

    /// <summary>Puts what belongs between two lines of a paragraph after the first one's runs: a space, or nothing in a broken word.</summary>
    private static void JoinLines(List<Run> runs, PlacedLine before, PlacedLine after)
    {
        if (after.Line.IsMidWord)
        {
            if (after.Line.AfterLostHyphen) Append(runs, '-', before.Styles[before.Line.End - 1]);
            return;
        }
        if (EndsWithAddedHyphen(before, after))
        {
            runs[^1].Text.Length--;
            return;
        }
        var (last, first) = (before.Line.End - 1, after.Line.Start);
        AppendJoin(runs, before.Text[last], before.Styles[last], after.Text[first], after.Styles[first]);
    }

    /// <summary>
    /// The selected text has no added hyphens left inside a page, except in capitals. The other words of
    /// the pages decide whether a hyphen belongs to the word.
    /// </summary>
    private static bool EndsWithAddedHyphen(PlacedLine before, PlacedLine after)
    {
        if (before.Words.Length < 2) return false;
        if (before.Words[^1] == SoftHyphen) return IsAddedSoftHyphen(before.Words, after.Words, before.Text);
        if (before.Words[^1] != '-') return false;
        var (last, first) = (before.Words[^2], after.Words[0]);
        if (!char.IsLetter(last) || char.IsUpper(last) != char.IsUpper(first)) return false;
        var broken = (before.Words + "\n" + after.Words).ToLowerInvariant();
        return !BelongsToWord(broken, before.Words.Length - 1, PageText)
            && LineEndHyphens.Join(broken, () => PageText().ToLowerInvariant()).Length == broken.Length - 2;

        // The number of the next line would hide that a word is broken there.
        string PageText() => NumberAfterBreak().Replace(before.Text + "\n" + after.Text, "-\n");
    }

    private const char SoftHyphen = '\u00AD';

    /// <summary>
    /// A soft hyphen only marks where a word was broken (#2788). Some fonts write every hyphen as one: it
    /// then also stands inside lines, and is judged as any hyphen is.
    /// </summary>
    private static bool IsAddedSoftHyphen(string before, string after, string text) =>
        char.IsLetter(after[0]) && (!SoftHyphenInLine().IsMatch(text)
            || !LineEndHyphens.Join(before[..^1] + "-\n" + after, () => text.Replace(SoftHyphen, '-')).Contains("-" + after, StringComparison.Ordinal));

    /// <summary>
    /// Marks the lines before which the selected text dropped a hyphen of the word itself. Search and
    /// redaction read that text and find the word either way, so only the copy puts the hyphen back.
    /// </summary>
    private static void FindLostHyphens(PdfPage page, string text, List<Line> lines)
    {
        string? pageText = null;
        foreach (var line in lines)
        {
            if (!line.IsMidWord || !char.IsLetter(text[line.Start - 1])) continue;
            var start = line.Start;
            while (start > 0 && !char.IsWhiteSpace(text[start - 1])) start--;
            var broken = text[start..line.Start] + "-\n" + text[line.Start..line.End];
            line.AfterLostHyphen = BelongsToWord(broken, line.Start - start, () => pageText ??= TextSelectionEngine.JoinLineFaithful(page.Letters));
        }
    }

    /// <summary>
    /// Whether the hyphen at <paramref name="hyphen"/>, before a line end, is one that <see cref="LineEndHyphens"/>
    /// takes for the typesetter's although the word has it: "twenty-four", and "non-exclusive" where the page
    /// writes such words with a hyphen, or breaks no other word.
    /// </summary>
    private static bool BelongsToWord(string text, int hyphen, Func<string> pageText)
    {
        if (BrokenNumber().Matches(text).Any(m => m.Index < hyphen && hyphen < m.Index + m.Length)) return true;
        if (hyphen < 3 || !text.AsSpan(hyphen - 3, 3).Equals("non", StringComparison.OrdinalIgnoreCase)
            || (hyphen > 3 && char.IsLetter(text[hyphen - 4]))) return false;
        var rest = hyphen + 2;
        while (rest < text.Length && char.IsLetter(text[rest])) rest++;
        var page = pageText();
        if (page.Contains(string.Concat(text.AsSpan(hyphen - 3, 3), text.AsSpan(hyphen + 2, rest - hyphen - 2)), StringComparison.OrdinalIgnoreCase)) return false;
        if (HyphenatedNon().IsMatch(page)) return true;
        return !SolidNon().IsMatch(page) && !BrokenWord().Matches(page).Any(m =>
            !m.Value.StartsWith("non-", StringComparison.OrdinalIgnoreCase) && !LineEndHyphens.Join(m.Value, () => page).Contains('-', StringComparison.Ordinal));
    }

    /// <summary>
    /// Korean has spaces between words and also wraps inside them. Without a space at the line end
    /// the page does not say which it was.
    /// </summary>
    private static bool MayBreakKoreanWord(string text, int end, int next) =>
        IsHangul(text[end - 1]) && IsHangul(text[next]) && text[end] == '\n';

    private static bool IsHangul(char c) => c is >= '\uAC00' and <= '\uD7A3';
}
