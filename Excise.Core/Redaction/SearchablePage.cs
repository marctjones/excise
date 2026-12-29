using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>One occurrence of a term on a page, by the numbers of the page's letters.</summary>
/// <param name="Letters">The letters that spell it, every overprinted copy included.</param>
/// <param name="Lines">The same letters, line by line (#1791).</param>
/// <param name="Text">The text it was found in.</param>
/// <param name="From">Its first character there.</param>
/// <param name="To">Its last character there.</param>
internal sealed record PageMatch(List<int> Letters, List<List<int>> Lines, PageSearchText Text, int From, int To);

/// <summary>
/// The text of one page as it is searched, and the one search over it. Find, redaction, the check after it and the
/// list a reviewer sees all search here, so what Find shows is what redaction removes.
/// </summary>
/// <remarks>
/// It names the page's letters by number and holds none of them, so Find can keep it for every page (#1485).
/// </remarks>
internal sealed class SearchablePage
{
    private readonly Reading _painted;

    // Other ways to read the page, which can add a match and never hide one (#1191).
    private readonly Lazy<Reading[]> _others;

    /// <param name="letters">The letters to search, in the order the page is read.</param>
    /// <param name="painted">The line model of <paramref name="letters"/>.</param>
    /// <param name="actualText">#2607: the page as its <c>/ActualText</c> reads, when it has any.</param>
    public SearchablePage(
        IReadOnlyList<Letter> letters, PageLines painted, Func<(ActualTextReading Text, PageLines Lines)?> actualText)
    {
        _painted = new Reading(painted, SourcesIn(painted));
        _others = new(() => [.. OthersOf(letters, actualText())]);
    }

    private static IEnumerable<Reading> OthersOf(
        IReadOnlyList<Letter> letters, (ActualTextReading Text, PageLines Lines)? actualText)
    {
        // #2613: Hebrew and Arabic lines the page draws out of order.
        if (RightToLeftLines.OrderOf(letters) is { } order)
        {
            var lines = new PageLines([.. order.Select(number => letters[number])]);
            yield return new Reading(lines, [.. lines.View.Select((_, v) => order[lines.SpanStart[v]..(lines.SpanEnd[v] + 1)])]);
        }
        if (actualText is { } reading)
            yield return new Reading(reading.Lines, SourcesIn(reading.Text, reading.Lines, letters), LocatedIn(reading.Text, reading.Lines));
    }

    /// <summary>Reads everything a search can need, after which the page's letters are no longer held.</summary>
    public void ReadAll()
    {
        _painted.ReadAll();
        foreach (var reading in _others.Value) reading.ReadAll();
    }

    /// <summary>What the page draws, as one string.</summary>
    public string Text => _painted.Text;

    /// <summary>
    /// Every occurrence of <paramref name="query"/>. The page is read in stream order. A match may wrap onto the next
    /// line of its block (#1791). A block whose lines the stream does not draw one after the other (two columns drawn
    /// row by row) is searched line after line as well (#1883); only a match across such a wrap is taken from that
    /// search. Matches are non-overlapping, greedy left-to-right.
    /// </summary>
    public List<PageMatch> Find(TermQuery query)
    {
        if (string.IsNullOrEmpty(query.Text)) return new List<PageMatch>();
        var matches = _painted.Find(query).ConvertAll(_painted.MatchOf);
        foreach (var reading in _others.Value) AddMatches(matches, reading, query);
        return matches;
    }

    /// <summary>
    /// The matches only this reading spells, as the glyphs that stand for them (#2607). The page as it is
    /// drawn is searched first and all of it is kept.
    /// </summary>
    /// <remarks>
    /// A match on text whose glyphs are not known (<see cref="ActualTextReading.Located"/>: one
    /// <c>/ActualText</c> of several words over glyphs that read otherwise) is not taken. Removing
    /// a guess would take glyphs nobody asked to remove; the term still leaves the
    /// <c>/ActualText</c> itself with the marked-content carrier (#1854).
    /// </remarks>
    private static void AddMatches(List<PageMatch> matches, Reading reading, TermQuery query)
    {
        var found = reading.Find(query);
        if (found.Count == 0) return;

        var taken = matches.SelectMany(m => m.Letters).ToHashSet();
        foreach (var place in found)
        {
            if (!reading.IsLocated(place)) continue;
            var match = reading.MatchOf(place);
            if (match.Letters.TrueForAll(taken.Contains)) continue;
            // The same occurrence, read short by the glyphs alone, is one match.
            var whole = match.Letters.ToHashSet();
            matches.RemoveAll(m => m.Letters.TrueForAll(whole.Contains));
            matches.Add(match);
            taken.UnionWith(whole);
        }
    }

    /// <summary>Per view letter, the numbers of the letters it stands for; null when each stands for the one with its own number.</summary>
    private static int[][]? SourcesIn(PageLines lines) =>
        lines.View.Count == lines.Letters.Count
            ? null
            : lines.View.Select((_, v) => Enumerable.Range(lines.SpanStart[v], lines.SpanEnd[v] - lines.SpanStart[v] + 1).ToArray()).ToArray();

    private static int[][] SourcesIn(ActualTextReading reading, PageLines lines, IReadOnlyList<Letter> letters)
    {
        var numberOf = new Dictionary<Letter, int>(letters.Count, ReferenceEqualityComparer.Instance);
        for (var i = 0; i < letters.Count; i++) numberOf[letters[i]] = i;
        return lines.View.Select((_, v) => Enumerable.Range(lines.SpanStart[v], lines.SpanEnd[v] - lines.SpanStart[v] + 1)
            .SelectMany(reading.Sources).Select(letter => numberOf[letter]).ToArray()).ToArray();
    }

    private static bool[] LocatedIn(ActualTextReading reading, PageLines lines) =>
        lines.View.Select((_, v) => Enumerable.Range(lines.SpanStart[v], lines.SpanEnd[v] - lines.SpanStart[v] + 1)
            .All(reading.Located)).ToArray();

    /// <summary>An occurrence in one of the texts of a reading.</summary>
    private readonly record struct Place(PageSearchText Text, int From, int To);

    /// <summary>One reading of the page's letters: as they are drawn, or one of the others.</summary>
    private sealed class Reading
    {
        private readonly int[][]? _sources;
        private readonly bool[]? _located;
        private readonly Lazy<PageSearchText> _stream;
        private readonly Lazy<PageSearchText[]> _blocks;
        private readonly Lazy<PageSearchText?> _looseStream;
        private readonly Lazy<PageSearchText[]> _looseBlocks;

        public Reading(PageLines lines, int[][]? sources, bool[]? located = null)
        {
            _sources = sources;
            _located = located;
            _stream = new(() => PageSearchText.Of(lines, lines.StreamOrder, joinEveryLineChange: false));
            _blocks = new(() => [.. lines.OffStreamBlocks.Select(block => PageSearchText.Of(lines, block, joinEveryLineChange: false))]);
            _looseStream = new(() => Loose(_stream.Value, lines.StreamOrder));
            _looseBlocks = new(() => [.. lines.OffStreamBlocks.Select((block, i) => Loose(_blocks.Value[i], block)).OfType<PageSearchText>()]);

            // Null when it reads the same, which finds nothing new.
            PageSearchText? Loose(PageSearchText strict, int[] order) =>
                PageSearchText.Of(lines, order, joinEveryLineChange: false, looseWordGaps: true) is var loose && loose.Text != strict.Text
                    ? loose : null;
        }

        public string Text => _stream.Value.Text;

        public void ReadAll() => _ = (_stream.Value, _blocks.Value, _looseStream.Value, _looseBlocks.Value);

        public List<Place> Find(TermQuery query)
        {
            var places = _stream.Value.Matches(query).Select(m => new Place(_stream.Value, m.From, m.To)).ToList();
            // #2067: a form is a whole word, so a word glued to its neighbour by a kerned
            // gap (#2242) would hide it; under word forms the loose pass runs for every term.
            var looseGaps = query.Text.Any(char.IsWhiteSpace) || query.Rules.Separators.WordForms;
            if (_blocks.Value.Length == 0 && !looseGaps) return places;

            var taken = places.SelectMany(ViewLetters).ToHashSet();
            void Add(PageSearchText text, bool overOffStreamWrap)
            {
                foreach (var (from, to) in text.Matches(query, overOffStreamWrap))
                {
                    var place = new Place(text, from, to);
                    if (ViewLetters(place).Any(taken.Contains)) continue;
                    places.Add(place);
                    taken.UnionWith(ViewLetters(place));
                }
            }

            foreach (var block in _blocks.Value) Add(block, overOffStreamWrap: true);

            // #2242: a term with a space in it is searched again with a space at every
            // gap the independent extractors read as a word break (pdfTeX sets word
            // space as TJ kerning of about 0.2-0.3 em, below the strict bar). The pass
            // only adds: a term without a space never reaches it, and every match
            // above is kept.
            if (!looseGaps) return places;
            if (_looseStream.Value is { } looseStream) Add(looseStream, overOffStreamWrap: false);
            foreach (var block in _looseBlocks.Value) Add(block, overOffStreamWrap: true);
            return places;
        }

        private static IEnumerable<int> ViewLetters(Place place)
        {
            var last = place.Text.CharToLetter[place.To];
            for (var at = place.Text.CharToLetter[place.From]; at <= last; at++) yield return place.Text.ViewLetter(at);
        }

        /// <summary>Whether the glyphs that draw this text are known.</summary>
        public bool IsLocated(Place place) => _located == null || ViewLetters(place).All(v => _located[v]);

        public PageMatch MatchOf(Place place) => new(
            [.. ViewLetters(place).SelectMany(Sources)],
            place.Text.LinesOf(place.From, place.To)
                .ConvertAll(line => line.SelectMany(at => Sources(place.Text.ViewLetter(at))).ToList()),
            place.Text, place.From, place.To);

        private IEnumerable<int> Sources(int viewLetter) => _sources?[viewLetter] ?? [viewLetter];
    }
}
