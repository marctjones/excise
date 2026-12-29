using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>One match Find shows: its boxes, one for each line it is on, and the text around it.</summary>
/// <param name="Boxes">In page points.</param>
/// <param name="Before">The text before it, up to <see cref="PageFind.ContextLength"/> characters.</param>
/// <param name="Text">What the page reads there.</param>
/// <param name="After">The text after it.</param>
/// <param name="StartsPage">Nothing on the page comes before <paramref name="Before"/>.</param>
/// <param name="EndsPage">Nothing on the page comes after <paramref name="After"/>.</param>
internal sealed record PageFindMatch(
    IReadOnlyList<PdfRectangle> Boxes, string Before, string Text, string After, bool StartsPage, bool EndsPage);

/// <summary>
/// What Find keeps of a page: its text as redaction searches it (<see cref="SearchablePage"/>) and where each letter
/// stands, but not the letters (#1485).
/// </summary>
internal sealed class PageFind
{
    /// <summary>Characters of context on each side of a match.</summary>
    internal const int ContextLength = 30;

    private readonly SearchablePage _page;
    private readonly Box[] _boxes;

    private readonly record struct Box(float Left, float Bottom, float Right, float Top);

    /// <param name="letters">The page's letters, in the order the page is read.</param>
    public PageFind(IReadOnlyList<Letter> letters)
    {
        _page = PageTermSearch.PageOf(letters);
        _page.ReadAll();
        _boxes = new Box[letters.Count];
        for (var i = 0; i < _boxes.Length; i++)
        {
            var box = letters[i].GlyphRectangle.Normalize();
            _boxes[i] = new Box((float)box.Left, (float)box.Bottom, (float)box.Right, (float)box.Top);
        }
    }

    /// <summary>
    /// The matches of <paramref name="query"/> in reading order. A word drawn several times in one place is one match,
    /// as it is for redaction (#1101).
    /// </summary>
    public List<PageFindMatch> Find(TermQuery query)
    {
        var matches = _page.Find(query);
        matches.Sort((a, b) => a.Letters[0].CompareTo(b.Letters[0]));
        var found = new List<PageFindMatch>(matches.Count);
        var places = new SamePlace();
        foreach (var match in matches)
        {
            var boxes = match.Lines.ConvertAll(BoxOf);
            if (boxes.Count == 0 || !places.Add(PdfDocumentRedactionExtensions.CentreOf(boxes[0]), boxes.Count)) continue;
            var (before, startsPage) = Around(match.Text, match.From, -1);
            var (after, endsPage) = Around(match.Text, match.To, 1);
            found.Add(new PageFindMatch(
                boxes, before, MatchingNormalization.Fold(match.Text.Text[match.From..(match.To + 1)]), after, startsPage, endsPage));
        }
        return found;
    }

    /// <summary>
    /// The matches of <paramref name="pattern"/> in the page as it reads (<see cref="MatchingNormalization.Fold"/>),
    /// with one space between words and at the end of a line. A match of blanks alone is left out.
    /// </summary>
    public List<PageFindMatch> FindPattern(Regex pattern)
    {
        var (text, sources) = Running();
        var found = new List<PageFindMatch>();
        foreach (Match match in pattern.Matches(text))
        {
            var (from, to) = (match.Index, match.Index + match.Length - 1);
            while (from <= to && sources[from] < 0) from++;
            while (from <= to && sources[to] < 0) to--;
            if (from > to) continue;
            var (start, end) = (Math.Max(0, match.Index - ContextLength), Math.Min(text.Length, match.Index + match.Length + ContextLength));
            found.Add(new PageFindMatch(
                _page.LinesOf(sources[from], sources[to]).ConvertAll(BoxOf),
                text[start..match.Index], match.Value, text[(match.Index + match.Length)..end], start == 0, end == text.Length));
        }
        return found;
    }

    /// <summary>The page as one folded string, and for each character its place in the page's text; -1 for a space.</summary>
    private (string Text, List<int> Sources) Running()
    {
        var page = _page.Text;
        var (running, sources) = (new StringBuilder(page.Text.Length), new List<int>(page.Text.Length));
        for (int start = 0, end; start < page.Text.Length; start = end)
        {
            end = start + 1;
            if (char.IsWhiteSpace(page.Text[start])) continue;
            while (end < page.Text.Length && !char.IsWhiteSpace(page.Text[end]) && page.IsInsideWord(end - 1)) end++;

            var word = page.Text[start..end];
            var folded = MatchingNormalization.Fold(word);
            if (folded.Length == 0) continue;
            if (running.Length > 0)
            {
                running.Append(' ');
                sources.Add(-1);
            }
            running.Append(folded);
            if (folded.Length == word.Length)
            {
                sources.AddRange(Enumerable.Range(start, word.Length));
                continue;
            }
            var characters = word.EnumerateRunes().Select(rune => rune.ToString()).ToList();
            var parts = MatchingNormalization.FoldAll(characters);
            for (int i = 0, at = start; i < parts.Length; at += characters[i++].Length)
                sources.AddRange(Enumerable.Repeat(at, parts[i].Length));
            while (sources.Count < running.Length) sources.Add(end - 1);
            sources.RemoveRange(running.Length, sources.Count - running.Length);
        }
        return (running.ToString(), sources);
    }

    private PdfRectangle BoxOf(List<int> letters)
    {
        var box = _boxes[letters[0]];
        var (left, bottom, right, top) = (box.Left, box.Bottom, box.Right, box.Top);
        foreach (var number in letters)
        {
            box = _boxes[number];
            (left, bottom) = (Math.Min(left, box.Left), Math.Min(bottom, box.Bottom));
            (right, top) = (Math.Max(right, box.Right), Math.Max(top, box.Top));
        }
        return new PdfRectangle(left, bottom, right, top);
    }

    /// <summary>The text beside character <paramref name="at"/>, with a space where the line changes; and whether that is all there is.</summary>
    private static (string Text, bool IsAll) Around(PageSearchText text, int at, int step)
    {
        var around = new StringBuilder(ContextLength + 1);
        for (at += step; at >= 0 && at < text.Text.Length && around.Length < ContextLength; at += step)
        {
            var between = step > 0 ? at - 1 : at;
            if (!text.IsInsideWord(between) && !char.IsWhiteSpace(text.Text[between]) && !char.IsWhiteSpace(text.Text[between + 1])) around.Append(' ');
            around.Append(text.Text[at]);
        }
        var chars = around.ToString().ToCharArray();
        if (step < 0) Array.Reverse(chars);
        return (MatchingNormalization.Fold(new string(chars)), at < 0 || at >= text.Text.Length);
    }

    /// <summary>The places matches have been found at, to know a word drawn twice in one place.</summary>
    private sealed class SamePlace
    {
        private const double Tolerance = PdfDocumentRedactionExtensions.OverprintTolerance;
        private readonly Dictionary<(long, long), List<((double X, double Y) Centre, int Lines)>> _cells = [];

        /// <summary>Whether no match with as many lines has been added here yet.</summary>
        public bool Add((double X, double Y) centre, int lines)
        {
            var (x, y) = ((long)Math.Floor(centre.X / Tolerance), (long)Math.Floor(centre.Y / Tolerance));
            for (var dx = -1; dx <= 1; dx++)
                for (var dy = -1; dy <= 1; dy++)
                    if (_cells.TryGetValue((x + dx, y + dy), out var near)
                        && near.Exists(m => m.Lines == lines && PdfDocumentRedactionExtensions.Near(m.Centre, centre, Tolerance)))
                        return false;
            if (!_cells.TryGetValue((x, y), out var cell)) _cells[(x, y)] = cell = [];
            cell.Add((centre, lines));
            return true;
        }
    }
}
