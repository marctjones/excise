using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Graphics;
using Excise.Core.Document;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>A term to look for, and the rules it is matched by.</summary>
/// <param name="Text">The term.</param>
/// <param name="Rules">The rules.</param>
internal readonly record struct TermQuery(string Text, MatchRules Rules)
{
    /// <summary><paramref name="text"/> under the rules <paramref name="options"/> asks for.</summary>
    public static TermQuery From(string text, RedactionOptions options) =>
        new(text, options.Rules);

    /// <summary>Whether <paramref name="value"/> holds the term.</summary>
    public bool IsIn(string value) => TermMatch.Holds(value, [Text], Rules);

    /// <summary><paramref name="value"/> without the term, or null when it does not hold it.</summary>
    public string? CutFrom(string value) => TermMatch.Mask(value, [Text], Rules);
}

/// <summary>One occurrence of a term: the letters that spell it, and the same letters line by line (#1791).</summary>
internal sealed record PageTermMatch(List<Letter> Letters, List<List<Letter>> Lines);

/// <summary>
/// Finds a term in one page's letters. The removal, the check after it, the list the reviewer sees
/// and the report of what a line break hides all search through here, so they cannot disagree about
/// what a match is: the letters a term is found on are the letters removed (#2824).
/// </summary>
internal sealed class PageTermSearch
{
    private readonly IReadOnlyList<Letter> _letters;
    private readonly Lazy<PageLines> _lines;
    private readonly Lazy<(ActualTextReading Text, PageLines Lines)?> _reading;

    /// <param name="letters">The letters to search, in the order the page is read.</param>
    public PageTermSearch(IReadOnlyList<Letter> letters)
    {
        _letters = letters;
        _lines = new(() => new PageLines(letters));
        _reading = new(() => ActualTextReading.Of(letters) is { } reading ? (reading, new PageLines(reading.Letters)) : null);
    }

    private PageLines Lines => _lines.Value;

    /// <summary>#2607: the page as its <c>/ActualText</c> reads, when it has any.</summary>
    private (ActualTextReading Text, PageLines Lines)? Reading => _reading.Value;

    /// <summary><see cref="FindMatches"/> for one search of <paramref name="letters"/>, as the letters of each match.</summary>
    public static List<List<Letter>> FindTextMatches(
        IReadOnlyList<Letter> letters, string searchText, MatchRules rules) =>
        new PageTermSearch(letters).FindMatches(new TermQuery(searchText, rules))
            .ConvertAll(m => m.Letters);

    /// <summary>
    /// Find every occurrence of <paramref name="query"/> in the
    /// concatenated letter sequence of the page and return the letter-slices
    /// that spell each match, with the lines each is split into for removal
    /// by the same line model that matched it.
    /// </summary>
    /// <remarks>
    /// The letter sequence is already in reading order (rotation-aware via
    /// <c>TextExtractor</c>). Text is normalized (curly→straight quotes,
    /// en/em dash→hyphen, whitespace collapse) before comparison so
    /// typographic variation doesn't block a match. Matches are
    /// non-overlapping — greedy left-to-right. A match may wrap onto the next
    /// line of its block (#1791); <see cref="PageLines.LinesOf"/> splits it for removal.
    /// A block whose lines the stream does not draw one after the other (two
    /// columns drawn row by row) is searched line after line as well (#1883);
    /// only a match across such a wrap is taken from that search.
    /// </remarks>
    public List<PageTermMatch> FindMatches(TermQuery query)
    {
        if (string.IsNullOrEmpty(query.Text) || _letters.Count == 0)
            return new List<PageTermMatch>();
        var matches = MatchesOn(Lines, query)
            .Select(m => new PageTermMatch(m, Lines.LinesOf(m))).ToList();
        if (Reading is { } reading)
            AddActualTextMatches(matches, reading.Text, reading.Lines, query);
        return matches;
    }

    /// <summary>
    /// #2607: the matches only the page's <c>/ActualText</c> reading spells, as the glyphs that
    /// stand for them. The glyphs' own reading is searched first and all of it is kept, so an
    /// <c>/ActualText</c> can add a match and never hide one (#1191).
    /// </summary>
    /// <remarks>
    /// A match on text whose glyphs are not known (<see cref="ActualTextReading.Located"/>: one
    /// <c>/ActualText</c> of several words over glyphs that read otherwise) is not taken. Removing
    /// a guess would take glyphs nobody asked to remove; the term still leaves the
    /// <c>/ActualText</c> itself with the marked-content carrier (#1854).
    /// </remarks>
    private static void AddActualTextMatches(
        List<PageTermMatch> matches, ActualTextReading reading, PageLines lines, TermQuery query)
    {
        var found = MatchesOn(lines, query);
        if (found.Count == 0) return;

        var indexOf = new Dictionary<Letter, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < reading.Letters.Count; i++) indexOf[reading.Letters[i]] = i;
        List<Letter> Glyphs(List<Letter> read) => read.SelectMany(l => reading.Sources(indexOf[l])).ToList();

        var taken = new HashSet<Letter>(matches.SelectMany(m => m.Letters), ReferenceEqualityComparer.Instance);
        foreach (var match in found)
        {
            if (match.Exists(l => !reading.Located(indexOf[l]))) continue;
            var glyphs = Glyphs(match);
            if (glyphs.TrueForAll(taken.Contains)) continue;
            // The same occurrence, read short by the glyphs alone, is one match.
            var whole = new HashSet<Letter>(glyphs, ReferenceEqualityComparer.Instance);
            matches.RemoveAll(m => m.Letters.TrueForAll(whole.Contains));
            matches.Add(new PageTermMatch(glyphs, lines.LinesOf(match).Select(Glyphs).ToList()));
            taken.UnionWith(glyphs);
        }
    }

    private static List<List<Letter>> MatchesOn(PageLines lines, TermQuery query)
    {
        var matches = PageSearchText.Of(lines, lines.StreamOrder, joinEveryLineChange: false)
            .Locate(query, lines.IsSpatiallyCoherent)
            .Select(m => m.Letters).ToList();
        // #2067: a form is a whole word, so a word glued to its neighbour by a kerned
        // gap (#2242) would hide it; under word forms the loose pass runs for every term.
        var looseGaps = query.Text.Any(char.IsWhiteSpace) || query.Rules.Separators.WordForms;
        if (lines.OffStreamBlocks.Count == 0 && !looseGaps) return matches;

        var taken = new HashSet<Letter>(matches.SelectMany(m => m), ReferenceEqualityComparer.Instance);
        void Add(PageSearchText text, Func<List<Letter>, bool> accept)
        {
            foreach (var (slice, _, _) in text.Locate(query, accept))
            {
                if (slice.Exists(taken.Contains)) continue;
                matches.Add(slice);
                taken.UnionWith(slice);
            }
        }

        foreach (var block in lines.OffStreamBlocks)
            Add(PageSearchText.Of(lines, block, joinEveryLineChange: false),
                m => lines.IsSpatiallyCoherent(m) && lines.CrossesOffStreamWrap(m));

        // #2242: a term with a space in it is searched again with a space at every
        // gap the independent extractors read as a word break (pdfTeX sets word
        // space as TJ kerning of about 0.2-0.3 em, below the strict bar). The pass
        // only adds: a term without a space never reaches it, and every match
        // above is kept.
        if (looseGaps)
        {
            Add(PageSearchText.Of(lines, lines.StreamOrder, joinEveryLineChange: false, looseWordGaps: true),
                lines.IsSpatiallyCoherent);
            foreach (var block in lines.OffStreamBlocks)
                Add(PageSearchText.Of(lines, block, joinEveryLineChange: false, looseWordGaps: true),
                    m => lines.IsSpatiallyCoherent(m) && lines.CrossesOffStreamWrap(m));
        }
        return matches;
    }

    /// <summary>
    /// Report every occurrence of <paramref name="query"/> still on the
    /// page that a line break splits where <see cref="FindMatches"/> does
    /// not join it, so redaction cannot remove it: a line-end HYPHEN (#1372),
    /// or a continuation that is not the next line of the same block — the
    /// next column's first line, text to the right (#1750, #1791).
    /// </summary>
    /// <remarks>
    /// <para>The same search over the same text as <see cref="FindMatches"/>,
    /// with EVERY line change joined: an ordinary one by a space, a line-end
    /// hyphen by nothing. An occurrence that crosses a break the matcher does
    /// not bridge is a candidate; one whose every break it bridges was a match,
    /// removed or counted as surviving. So a phrase of any length, kerned or
    /// not, is seen here exactly as the matcher would see it.</para>
    ///
    /// <para>A hyphen is reported, never joined: it splits a word, not a phrase,
    /// and <c>well-</c> / <c>known</c> may be one hyphenated word. A hyphen
    /// INSIDE a line is content and never a break.</para>
    /// </remarks>
    public void FindWrapped(
        TermQuery query, int pageNumber,
        List<HyphenatedTermCandidate> hyphenated, List<WordWrapTermCandidate> wordWrapped)
    {
        FindWrappedIn(Lines, query, pageNumber, hyphenated, wordWrapped);
        FindDrawnApart(Reading?.Lines ?? Lines, query, pageNumber, wordWrapped);
        // #2607: and those only the page's /ActualText reading spells.
        if (Reading is not { } reading) return;
        var readHyphenated = new List<HyphenatedTermCandidate>();
        var readWrapped = new List<WordWrapTermCandidate>();
        FindWrappedIn(reading.Lines, query, pageNumber, readHyphenated, readWrapped);
        hyphenated.AddRange(readHyphenated.Where(c => !hyphenated.Contains(c)).ToList());
        wordWrapped.AddRange(readWrapped.Where(c => !wordWrapped.Contains(c)).ToList());
    }

    private static void FindWrappedIn(
        PageLines lines, TermQuery query, int pageNumber,
        List<HyphenatedTermCandidate> hyphenated, List<WordWrapTermCandidate> wordWrapped)
    {
        FindBroken(lines, query, pageNumber, hyphenated, wordWrapped);
        FindBrokenCompounds(lines, query, pageNumber, hyphenated);
        FindBeforeGaps(lines, query, pageNumber, wordWrapped);
    }

    /// <summary>
    /// Matches that only the places of the letters spell: the page draws them in pieces, in an order that
    /// <see cref="WordParts"/> does not put together.
    /// </summary>
    private static void FindDrawnApart(PageLines lines, TermQuery query, int pageNumber, List<WordWrapTermCandidate> wordWrapped)
    {
        if (lines.ByPlace() is not { } byPlace) return;
        var text = PageSearchText.Of(lines, byPlace, joinEveryLineChange: false);
        HashSet<Letter>? matched = null;
        foreach (var (letters, from, to) in text.Locate(query, lines.IsSpatiallyCoherent))
        {
            var broken = Enumerable.Range(text.CharToLetter[from], text.CharToLetter[to] - text.CharToLetter[from])
                .Cast<int?>().FirstOrDefault(v => byPlace[v!.Value + 1] != byPlace[v.Value] + 1);
            if (broken is not { } at || Split(text, from, to, at + 1) is not var (before, after)) continue;
            matched ??= new HashSet<Letter>(MatchesOn(lines, query).SelectMany(m => m), ReferenceEqualityComparer.Instance);
            if (!letters.Exists(matched.Contains)) wordWrapped.Add(new WordWrapTermCandidate(pageNumber, before, after));
        }
    }

    /// <summary>Matches with a line-end hyphen in them, or a break that is not a wrap.</summary>
    private static void FindBroken(PageLines lines, TermQuery query, int pageNumber,
        List<HyphenatedTermCandidate> hyphenated, List<WordWrapTermCandidate> wordWrapped)
    {
        var text = PageSearchText.Of(lines, lines.StreamOrder, joinEveryLineChange: true);
        foreach (var (_, from, to) in text.Locate(query, accept: _ => true, formsCrossLines: true))
        {
            var broken = LineBreaks(lines, text, from, to).FirstOrDefault(b => b.IsHyphen || !b.IsWrap);
            if (broken == null || Split(text, from, to, broken.Next) is not var (before, after)) continue;
            if (broken.IsHyphen) hyphenated.Add(new HyphenatedTermCandidate(pageNumber, before, after));
            else wordWrapped.Add(new WordWrapTermCandidate(pageNumber, before, after));
        }
    }

    /// <remarks>
    /// A term with a separator in it ('open source', 'open-source') reads a
    /// compound split by a line-end hyphen as 'open-' + 'source', not the
    /// 'opensource' that <see cref="FindBroken"/> joins. Where the matcher bridges the break
    /// (a wrap, which keeps the hyphen) it was matched; anywhere else (the next
    /// column's first line) search still finds it, so it is reported here
    /// rather than left neither removed nor reported.
    /// </remarks>
    private static void FindBrokenCompounds(PageLines lines, TermQuery query, int pageNumber,
        List<HyphenatedTermCandidate> hyphenated)
    {
        if (!TermMatch.IsFlexible(MatchingNormalization.Fold(query.Text).Trim(), query.Rules.Separators)) return;
        var text = PageSearchText.Of(lines, lines.StreamOrder, joinEveryLineChange: true, keepLineEndHyphen: true);
        foreach (var (_, from, to) in text.Locate(query, accept: _ => true, formsCrossLines: true))
        {
            // Any break without a hyphen was joined by a space in FindBroken, and reported there.
            if (LineBreaks(lines, text, from, to).FirstOrDefault(b => !b.IsWrap) is not { IsHyphen: true } broken
                || Split(text, from, to, broken.Next) is not var (before, after)) continue;
            if (before.EndsWith(broken.Previous.Value, StringComparison.Ordinal))
                before = before[..^broken.Previous.Value.Length];
            var candidate = new HyphenatedTermCandidate(pageNumber, before, after);
            if (!hyphenated.Contains(candidate)) hyphenated.Add(candidate);
        }
    }

    /// <remarks>
    /// #1883: a line with a wide gap inside it may end before the gap (a
    /// column of one line beside the block). Not a wrap excise can confirm,
    /// and not one to call clean.
    /// </remarks>
    private static void FindBeforeGaps(PageLines lines, TermQuery query, int pageNumber, List<WordWrapTermCandidate> wordWrapped)
    {
        foreach (var gap in lines.GapWraps)
        {
            if (GapTextToSearch(lines, gap, query) is not var (text, wrap)) continue;
            foreach (var (_, from, to) in text.Locate(query, accept: _ => true, formsCrossLines: true))
                if (Split(text, from, to, wrap) is var (before, after))
                    wordWrapped.Add(new WordWrapTermCandidate(pageNumber, before, after));
        }
    }

    /// <summary>A change of line inside a match.</summary>
    /// <param name="Previous">The last glyph before it.</param>
    /// <param name="Next">The view letter after it.</param>
    /// <param name="IsWrap">The text goes on in the next line of the same block, which the matcher bridges.</param>
    private sealed record LineBreak(Letter Previous, int Next, bool IsWrap)
    {
        public bool IsHyphen => PageSearchText.IsHyphen(Previous.Value);
    }

    /// <summary>
    /// The changes of line in the match from character <paramref name="from"/> to <paramref name="to"/>. #1884: a
    /// break is judged between the glyphs either side of it. A blank glyph left at the end of the line does not
    /// bridge it, for the matcher or here.
    /// </summary>
    private static IEnumerable<LineBreak> LineBreaks(PageLines lines, PageSearchText text, int from, int to)
    {
        Letter? previous = null;
        for (var v = text.CharToLetter[from]; v <= text.CharToLetter[to]; v++)
        {
            var next = text.View[v];
            if (string.IsNullOrWhiteSpace(next.Value)) continue;
            if (previous != null && !lines.SameLine(previous, next))
                yield return new LineBreak(previous, v, lines.IsWrap(previous, next));
            previous = next;
        }
    }

    /// <summary>What a match reads before and from the view letter <paramref name="next"/>; null when that is not inside it.</summary>
    private static (string Before, string After)? Split(PageSearchText text, int from, int to, int next)
    {
        var at = text.CharToLetter.IndexOf(next, from);
        return at <= from || at > to ? null : (text.Text[from..at].TrimEnd(), text.Text[at..(to + 1)]);
    }

    /// <summary>
    /// The text a match across <paramref name="gap"/> is searched in, and the
    /// view letter the wrap starts at; null when no match can cross it (#2576).
    /// </summary>
    /// <remarks>
    /// A page can have thousands of gaps in one long block, and only the text
    /// around a gap can hold a match that crosses it. So a window around the gap
    /// is read first: as much as one match can span on either side
    /// (<see cref="TermMatch.LongestSpan"/>), and the whole of the words there.
    /// Only when some match in it crosses the gap is the line searched from its
    /// start, because matches do not overlap and an earlier one can take the
    /// letters of a later one. What follows the window never changes the answer.
    /// </remarks>
    private static (PageSearchText Text, int Wrap)? GapTextToSearch(PageLines lines, PageLines.GapWrap gap, TermQuery query)
    {
        var needle = TermMatch.Needle(query.Text, query.Rules);
        if (needle.Length == 0) return null;
        var reach = TermMatch.LongestSpan(needle) + 2;
        var lineLength = gap.End - gap.Start + 1;
        for (int before = reach, after = reach + gap.Lead; ;)
        {
            before = Math.Min(before, lineLength);
            var rest = lines.LettersAfter(gap).Take(after).ToList();
            var text = PageSearchText.Of(lines, Enumerable.Range(gap.End - before + 1, before).Concat(rest).ToList(), joinEveryLineChange: true);
            var at = text.CharToLetter.IndexOf(before + gap.Lead);

            var word = at;
            while (word > 0 && TermMatch.IsWordChar(text.Text[word - 1])) word--;
            var wholeBefore = before == lineLength || word >= reach;
            // The last letter's own characters may still change: a line-end hyphen
            // is dropped once the next line is read.
            var wholeAfter = rest.Count < after;
            for (var c = at + reach; !wholeAfter && c < text.Text.Length && text.CharToLetter[c] < text.View.Count - 1; c++)
                wholeAfter = !TermMatch.IsWordChar(text.Text[c]);
            if (!wholeBefore) before *= 2;
            if (!wholeAfter) after *= 2;
            if (!wholeBefore || !wholeAfter) continue;

            var matchEnd = text.MatchEnds(query, formsCrossLines: true);
            if (!Enumerable.Range(0, at).Any(i => matchEnd(i) >= at)) return null;
            return before == lineLength
                ? (text, before + gap.Lead)
                : (PageSearchText.Of(lines, Enumerable.Range(gap.Start, lineLength).Concat(rest).ToList(), joinEveryLineChange: true), lineLength + gap.Lead);
        }
    }
}
