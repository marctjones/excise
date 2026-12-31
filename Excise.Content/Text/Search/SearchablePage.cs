using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Content.Text.Search;

/// <summary>One occurrence of a term on a page, by the numbers of the page's letters.</summary>
/// <param name="Letters">The letters that spell it, every overprinted copy included.</param>
/// <param name="Lines">The same letters, line by line (#1791).</param>
/// <param name="Text">The text it was found in, with a space between words.</param>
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

    // A pattern is searched in one text only: the page as it is best read.
    private Reading Best => _others.Value is [.., var last] ? last : _painted;

    /// <summary>The page as it reads, with a space between words. A change of line is only in its steps.</summary>
    public PageSearchText Text => Best.Text;

    /// <summary>The numbers of the letters from one character of <see cref="Text"/> to another, line by line.</summary>
    public List<List<int>> LinesOf(int from, int to) => Best.LinesOf(Text, from, to);

    /// <summary>
    /// Every occurrence of <paramref name="query"/>. The page is read in stream order. A match may wrap onto the next
    /// line of its block (#1791). A block whose lines the stream does not draw one after the other (two columns drawn
    /// row by row) is searched line after line as well (#1883); only a match across such a wrap is taken from that
    /// search. A word split by a hyphen where a line wraps is found whole and with its hyphen. Matches are
    /// non-overlapping, greedy left-to-right.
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

    /// <summary>An occurrence in one of the texts of a run.</summary>
    private readonly record struct Place(Run Run, PageSearchText Text, int From, int To);

    /// <summary>
    /// Letters read one after the other: the page in stream order, or a block line after line. The text of each
    /// spacing; null when it reads as one before it, which finds nothing new.
    /// </summary>
    private sealed class Run
    {
        private readonly Lazy<PageSearchText?> _words;
        private readonly Lazy<PageSearchText?> _most;
        private readonly Lazy<Run?> _joined;

        public Run(PageLines lines, int[] order, bool overOffStreamWrap)
            : this(lines, PageSearchText.Of(lines, order, LineEnds.AsDrawn), overOffStreamWrap)
        {
            _joined = new(() => Fewest.WithWordsJoined(lines) is { } joined ? new Run(lines, joined, overOffStreamWrap) : null);
        }

        private Run(PageLines lines, PageSearchText fewest, bool overOffStreamWrap)
        {
            OverOffStreamWrap = overOffStreamWrap;
            Fewest = fewest;
            _words = new(() => Fewest.With(lines, WordSpacing.Words));
            _most = new(() => Fewest.With(lines, WordSpacing.Most) is { } text && text.Text != Words?.Text ? text : null);
            _joined = new((Run?)null);
        }

        public PageSearchText Fewest { get; }
        public PageSearchText? Words => _words.Value;
        public PageSearchText? Most => _most.Value;

        /// <summary>The same letters without the hyphens that split words at line ends; null when there are none.</summary>
        public Run? Joined => _joined.Value;

        /// <summary>The text to show a person.</summary>
        public PageSearchText InWords => Words ?? Fewest;

        /// <summary>Take from it only a match over a wrap between lines the stream does not draw one after the other.</summary>
        public bool OverOffStreamWrap { get; }

        public void ReadAll()
        {
            _ = (Words, Most);
            Joined?.ReadAll();
        }
    }

    /// <summary>One reading of the page's letters: as they are drawn, or one of the others.</summary>
    private sealed class Reading
    {
        private readonly int[][]? _sources;
        private readonly bool[]? _located;
        private readonly Lazy<Run> _stream;
        private readonly Lazy<Run[]> _blocks;

        public Reading(PageLines lines, int[][]? sources, bool[]? located = null)
        {
            _sources = sources;
            _located = located;
            _stream = new(() => new Run(lines, lines.StreamOrder, overOffStreamWrap: false));
            _blocks = new(() => [.. lines.OffStreamBlocks.Select(block => new Run(lines, block, overOffStreamWrap: true))]);
        }

        public PageSearchText Text => _stream.Value.InWords;

        public void ReadAll()
        {
            foreach (var run in _blocks.Value.Prepend(_stream.Value)) run.ReadAll();
        }

        public List<Place> Find(TermQuery query)
        {
            var (stream, blocks) = (_stream.Value, _blocks.Value);
            var places = PlacesIn(stream, stream.Fewest).ToList();
            HashSet<int>? taken = null;

            // Each search after the first only adds: a match in letters that are already in one is left out.
            foreach (var block in blocks) Add(block, block.Fewest);

            // #2242: a term with a space in it is searched with a space at every gap other programs read as a word
            // break too (pdfTeX sets a word space as TJ kerning of about 0.2-0.3 em). #2067: a word form is a whole
            // word, so a word glued to its neighbour would hide it.
            if (query.Text.Any(char.IsWhiteSpace) || query.Rules.Separators.WordForms)
                foreach (var run in blocks.Prepend(stream)) Add(run, run.Most);

            // A whole word ends where a word ends on the page.
            foreach (var run in blocks.Prepend(stream)) Add(run, run.Words);

            // And the words that a hyphen splits at a line end (#1372).
            foreach (var run in blocks.Prepend(stream).Select(r => r.Joined).OfType<Run>())
            {
                Add(run, run.Fewest);
                Add(run, run.Most);
                Add(run, run.Words);
            }
            return places;

            IEnumerable<Place> PlacesIn(Run run, PageSearchText text) =>
                text.Matches(query, run.OverOffStreamWrap).Select(m => new Place(run, text, m.From, m.To));

            void Add(Run run, PageSearchText? text)
            {
                if (text == null) return;
                foreach (var place in PlacesIn(run, text))
                {
                    taken ??= places.SelectMany(ViewLetters).ToHashSet();
                    if (ViewLetters(place).Any(taken.Contains)) continue;
                    places.Add(place);
                    taken.UnionWith(ViewLetters(place));
                }
            }
        }

        private static IEnumerable<int> ViewLetters(Place place)
        {
            var last = place.Text.CharToLetter[place.To];
            for (var at = place.Text.CharToLetter[place.From]; at <= last; at++) yield return place.Text.ViewLetter(at);
        }

        /// <summary>Whether the glyphs that draw this text are known.</summary>
        public bool IsLocated(Place place) => _located == null || ViewLetters(place).All(v => _located[v]);

        public PageMatch MatchOf(Place place)
        {
            var (text, shown) = (place.Text, place.Run.InWords);
            return new PageMatch(
                [.. ViewLetters(place).SelectMany(Sources)], LinesOf(text, place.From, place.To),
                shown, text.PlaceIn(shown, place.From), text.PlaceIn(shown, place.To));
        }

        public List<List<int>> LinesOf(PageSearchText text, int from, int to) =>
            text.LinesOf(from, to).ConvertAll(line => line.SelectMany(at => Sources(text.ViewLetter(at))).ToList());

        private IEnumerable<int> Sources(int viewLetter) => _sources?[viewLetter] ?? [viewLetter];
    }
}
