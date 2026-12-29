using System.Text.RegularExpressions;

namespace Excise.RenderTools.CopyBench;

internal enum CopyMeasure { Words, Order, Paragraphs, Whole, Lists, Tables, Emphasis, Links }

/// <summary>
/// How much of what the source has was <paramref name="Found"/> in the copy, and how much of what the
/// copy has is <paramref name="Right"/>. Counts, so that documents can be added up.
/// </summary>
internal readonly record struct CopyCount(int Expected, int Found, int Given, int Right)
{
    /// <summary>The F1 score from 0 to 1, or null when neither the source nor the copy has any.</summary>
    public double? Score
    {
        get
        {
            if (Expected + Given == 0) return null;
            var recall = Expected == 0 ? 0 : (double)Found / Expected;
            var precision = Given == 0 ? 0 : (double)Right / Given;
            return recall + precision == 0 ? 0 : 2 * recall * precision / (recall + precision);
        }
    }

    public static CopyCount operator +(CopyCount a, CopyCount b) =>
        new(a.Expected + b.Expected, a.Found + b.Found, a.Given + b.Given, a.Right + b.Right);
}

/// <summary>
/// Scores a copy against the source it came from (#2767). Words are paired first; every other measure
/// looks only at paired words, so that a missing word costs its place under Words and nothing else.
/// </summary>
internal sealed partial class CopyScore
{
    private readonly IReadOnlyList<CopiedWord> _source, _copy;
    private readonly int[] _inCopy, _inSource; // the partner of each word, or -1
    private readonly Dictionary<CopyMeasure, CopyCount> _counts = [];
    private readonly List<(CopyMeasure Measure, string What)> _faults = [];

    public IReadOnlyDictionary<CopyMeasure, CopyCount> Counts => _counts;

    /// <summary>What was wrong, in words, for the person who has to find the cause.</summary>
    public IReadOnlyList<(CopyMeasure Measure, string What)> Faults => _faults;

    /// <param name="hasFormatting">False for plain text, which cannot hold lists, tables, bold or links.</param>
    public static CopyScore Of(CopiedDocument source, CopiedDocument copy, bool hasFormatting) => new(source, copy, hasFormatting);

    private CopyScore(CopiedDocument source, CopiedDocument copy, bool hasFormatting)
    {
        (_source, _copy) = (source.Words, copy.Words);
        _inCopy = Enumerable.Repeat(-1, _source.Count).ToArray();
        _inSource = Enumerable.Repeat(-1, _copy.Count).ToArray();
        PairWords();
        CountWords();
        CountParagraphs();
        CountWholeParagraphs();
        if (!hasFormatting) return;
        CountLists();
        CountTables(source, copy);
        CountEmphasis();
        CountLinks();
    }

    // ── Pairing ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Pairs the longest run of words that both have in the same order, then the longest among those
    /// left over, until nothing equal is left. The share of the first run is the score for the order.
    /// Footnotes stand elsewhere in the source than on the page, so they are left out of it.
    /// </summary>
    private void PairWords()
    {
        var sourceLeft = Enumerable.Range(0, _source.Count).Where(i => !_source[i].InNote).ToList();
        var copyLeft = Enumerable.Range(0, _copy.Count).ToList();
        var inOrder = PairInOrder(sourceLeft, copyLeft);
        var outOfOrder = sourceLeft.Where(i => _inCopy[i] < 0).ToHashSet();

        sourceLeft = Enumerable.Range(0, _source.Count).ToList();
        do
        {
            sourceLeft.RemoveAll(i => _inCopy[i] >= 0);
            copyLeft.RemoveAll(i => _inSource[i] >= 0);
        }
        while (PairInOrder(sourceLeft, copyLeft) > 0);

        var paired = Enumerable.Range(0, _source.Count).Count(i => !_source[i].InNote && _inCopy[i] >= 0);
        _counts[CopyMeasure.Order] = new CopyCount(paired, inOrder, paired, inOrder);
        AddRuns(CopyMeasure.Order, "out of place", _source, i => outOfOrder.Contains(i) && _inCopy[i] >= 0);
    }

    /// <summary>The longest common subsequence, as in a diff.</summary>
    private int PairInOrder(List<int> source, List<int> copy)
    {
        var length = new int[source.Count + 1, copy.Count + 1];
        for (var i = source.Count - 1; i >= 0; i--)
            for (var j = copy.Count - 1; j >= 0; j--)
                length[i, j] = _source[source[i]].Matches(_copy[copy[j]])
                    ? length[i + 1, j + 1] + 1
                    : Math.Max(length[i + 1, j], length[i, j + 1]);

        for (int i = 0, j = 0; i < source.Count && j < copy.Count;)
        {
            if (_source[source[i]].Matches(_copy[copy[j]]))
            {
                (_inCopy[source[i]], _inSource[copy[j]]) = (copy[j], source[i]);
                i++;
                j++;
            }
            else if (length[i + 1, j] >= length[i, j + 1]) i++;
            else j++;
        }
        return length[0, 0];
    }

    // ── Words ───────────────────────────────────────────────────────────────

    private void CountWords()
    {
        var ignored = new HashSet<int>();
        for (var i = 0; i < _copy.Count; i++)
            if (IsTypedMarker(i)) ignored.Add(i);
        for (var i = 0; i < _source.Count; i++)
            if (_source[i].IsFormula) IgnoreFormula(i, ignored);

        var expected = _source.Count(word => !word.IsFormula);
        var paired = _inCopy.Count(partner => partner >= 0);
        _counts[CopyMeasure.Words] = new CopyCount(expected, paired, _copy.Count - ignored.Count, paired);

        AddRuns(CopyMeasure.Words, "missing", _source, i => _inCopy[i] < 0 && !_source[i].IsFormula);
        AddRuns(CopyMeasure.Words, "added", _copy, i => _inSource[i] < 0 && !ignored.Contains(i));
    }

    /// <summary>
    /// "(a)" typed before the words of a list item, or the number before a footnote. It says the right
    /// thing, so it is no added word; that it is not a list any more is counted under Lists.
    /// </summary>
    private bool IsTypedMarker(int word)
    {
        if (_inSource[word] >= 0 || word + 1 == _copy.Count || _inSource[word + 1] < 0) return false;
        var next = _source[_inSource[word + 1]];
        return next.ItemStart != null && _copy[word].ItemStart == null && Marker().IsMatch(_copy[word].Text)
            || next.InNote && _copy[word].Text + next.Text == next.WithNoteNumber;
    }

    [GeneratedRegex(@"^(\(?(\d{1,3}|[a-zA-Z]|[ivxIVX]+)[.)]|\d{1,3}(\.\d{1,3})+[.)]?|[•◦▪‣–\-*o])$")]
    private static partial Regex Marker();

    private void IgnoreFormula(int formula, HashSet<int> ignored)
    {
        var before = formula - 1;
        while (before >= 0 && _inCopy[before] < 0) before--;
        var after = formula + 1;
        while (after < _source.Count && _inCopy[after] < 0) after++;
        var (first, last) = (before < 0 ? 0 : _inCopy[before] + 1, after == _source.Count ? _copy.Count : _inCopy[after]);
        for (var i = first; i < last; i++)
            if (_inSource[i] < 0) ignored.Add(i);
    }

    private void AddRuns(CopyMeasure measure, string what, IReadOnlyList<CopiedWord> words, Func<int, bool> isFault)
    {
        for (var i = 0; i < words.Count; i++)
        {
            if (!isFault(i)) continue;
            var start = i;
            while (i + 1 < words.Count && isFault(i + 1)) i++;
            _faults.Add((measure, $"{what}: {Quote(words, start, i)}"));
        }
    }

    // ── Paragraphs ──────────────────────────────────────────────────────────

    /// <summary>
    /// Ends of paragraphs and lines, outside tables. Where the words on both sides of one are
    /// missing, it is left out.
    /// </summary>
    private void CountParagraphs()
    {
        var (expected, found) = Compare(_source, _copy, _inCopy, "joined");
        var (given, right) = Compare(_copy, _source, _inSource, "split");
        _counts[CopyMeasure.Paragraphs] = new CopyCount(expected, found, given, right);

        (int All, int Same) Compare(IReadOnlyList<CopiedWord> one, IReadOnlyList<CopiedWord> other, int[] partner, string fault)
        {
            var (all, same) = (0, 0);
            for (var i = 0; i + 1 < one.Count; i++)
            {
                var (before, after) = (partner[i], partner[i + 1]);
                if (one[i].Line == one[i + 1].Line || before < 0 && after < 0
                    || InTable(one[i]) || InTable(one[i + 1])
                    || before >= 0 && InTable(other[before]) || after >= 0 && InTable(other[after])) continue;
                all++;
                if (before >= 0 && EndsLine(other, before) || after >= 0 && EndsLine(other, after - 1)) same++;
                else _faults.Add((CopyMeasure.Paragraphs, $"{fault}: {Quote(one, i - 2, i)} | {Quote(one, i + 1, i + 3)}"));
            }
            return (all, same);
        }

        static bool InTable(CopiedWord word) => word.Cell != null;

        static bool EndsLine(IReadOnlyList<CopiedWord> words, int i) =>
            i < 0 || i + 1 >= words.Count || words[i].Line != words[i + 1].Line;
    }

    /// <summary>
    /// The share of paragraphs that came out as exactly one paragraph: not split, and not joined to another. Only those
    /// long enough to wrap on the page count, because a heading or a short line comes out whole in any reader.
    /// </summary>
    private void CountWholeParagraphs()
    {
        const int longEnoughToWrap = 15;
        var ownersOfLine = Enumerable.Range(0, _copy.Count).Where(i => _inSource[i] >= 0)
            .ToLookup(i => _copy[i].Line, i => _source[_inSource[i]].Line);
        var (all, whole) = (0, 0);
        foreach (var paragraph in Enumerable.Range(0, _source.Count).GroupBy(i => _source[i].Line))
        {
            var words = paragraph.Where(i => _source[i].Cell == null).ToList();
            if (words.Count < longEnoughToWrap) continue;
            all++;
            var lines = words.Where(i => _inCopy[i] >= 0).Select(i => _copy[_inCopy[i]].Line).Distinct().ToList();
            if (lines.Count == 1 && ownersOfLine[lines[0]].All(owner => owner == paragraph.Key)) whole++;
            else _faults.Add((CopyMeasure.Whole, $"{(lines.Count > 1 ? $"in {lines.Count} pieces" : "joined to another")}: {Quote(_source, words[0], words[0] + 5)}"));
        }
        _counts[CopyMeasure.Whole] = new CopyCount(all, whole, all, whole);
    }

    // ── Lists ───────────────────────────────────────────────────────────────

    /// <summary>An item is right when it starts with the same word, on the same level and with the same number.</summary>
    private void CountLists()
    {
        var (sourceTop, copyTop) = (TopLevel(_source), TopLevel(_copy));
        var right = 0;
        for (var i = 0; i < _source.Count; i++)
        {
            if (_source[i].ItemStart is not { } item) continue;
            var copied = _inCopy[i] >= 0 ? _copy[_inCopy[i]].ItemStart : null;
            if (copied != null && copied.Number == item.Number && copied.Level - copyTop == item.Level - sourceTop) right++;
            else _faults.Add((CopyMeasure.Lists, $"{Name(item, sourceTop)} became {(copied == null ? "text" : Name(copied, copyTop))}: {Quote(_source, i, i + 3)}"));
        }
        for (var i = 0; i < _copy.Count; i++)
            if (_copy[i].ItemStart is { } item && (_inSource[i] < 0 || _source[_inSource[i]].ItemStart == null))
                _faults.Add((CopyMeasure.Lists, $"text became {Name(item, copyTop)}: {Quote(_copy, i, i + 3)}"));
        _counts[CopyMeasure.Lists] = new CopyCount(
            _source.Count(word => word.ItemStart != null), right, _copy.Count(word => word.ItemStart != null), right);

        // A selection from inside a nested list starts at that list's own level.
        static int TopLevel(IReadOnlyList<CopiedWord> words) =>
            words.Select(word => word.ItemStart?.Level).Min() ?? 0;

        static string Name(ListMark mark, int top) => $"item {mark.Number} on level {mark.Level - top + 1}";
    }

    // ── Tables ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Compares pairs of neighbours, a cell and the one to its right or below it, as the ICDAR table
    /// competitions do: one lost row then costs that row and not every row after it.
    /// </summary>
    private void CountTables(CopiedDocument source, CopiedDocument copy)
    {
        var expected = Neighbours(source);
        var given = Neighbours(copy);
        var left = given.ToList();
        var right = 0;
        foreach (var pair in expected)
        {
            if (left.Remove(pair)) right++;
            else _faults.Add((CopyMeasure.Tables, $"lost: \"{pair.Cell}\" with \"{pair.Neighbour}\" {(pair.Below ? "below it" : "to its right")}"));
        }
        foreach (var pair in left)
            _faults.Add((CopyMeasure.Tables, $"wrong: \"{pair.Cell}\" with \"{pair.Neighbour}\" {(pair.Below ? "below it" : "to its right")}"));
        _counts[CopyMeasure.Tables] = new CopyCount(expected.Count, right, given.Count, right);
    }

    private static List<(string Cell, string Neighbour, bool Below)> Neighbours(CopiedDocument document)
    {
        var text = document.Cells.ToDictionary(cell => cell, _ => new List<string>());
        foreach (var word in document.Words)
            if (word.Cell != null && text.TryGetValue(word.Cell, out var words)) words.Add(word.Text);
        var grid = new Dictionary<(int Table, int Row, int Column), TableCell>();
        foreach (var cell in document.Cells)
            for (var row = 0; row < cell.RowSpan; row++)
                for (var column = 0; column < cell.ColumnSpan; column++)
                    grid[(cell.Table, cell.Row + row, cell.Column + column)] = cell;

        var pairs = new List<(string, string, bool)>();
        foreach (var cell in document.Cells)
        {
            Add(Enumerable.Range(cell.Row, cell.RowSpan).Select(row => (cell.Table, row, cell.Column + cell.ColumnSpan)), below: false);
            Add(Enumerable.Range(cell.Column, cell.ColumnSpan).Select(column => (cell.Table, cell.Row + cell.RowSpan, column)), below: true);

            void Add(IEnumerable<(int, int, int)> places, bool below)
            {
                foreach (var neighbour in places.Select(place => grid.GetValueOrDefault(place)).OfType<TableCell>().Distinct())
                    if (text[cell].Count + text[neighbour].Count > 0)
                        pairs.Add((string.Join(' ', text[cell]), string.Join(' ', text[neighbour]), below));
            }
        }
        return pairs;
    }

    // ── Bold, italic and links ──────────────────────────────────────────────

    /// <summary>
    /// Headings and captions are left out: their style makes them bold or italic, and the source does not say so.
    /// </summary>
    private void CountEmphasis() => CountLooks(CopyMeasure.Emphasis, (source, copy) => source.LooksFromStyle
        ? (false, false, true)
        : (source.Bold || source.Italic, copy.Bold || copy.Italic, (source.Bold, source.Italic) == (copy.Bold, copy.Italic)));

    private void CountLinks() => CountLooks(CopyMeasure.Links, (source, copy) =>
        (source.Link != null, copy.Link != null, source.Link?.TrimEnd('/') == copy.Link?.TrimEnd('/')));

    private void CountLooks(CopyMeasure measure, Func<CopiedWord, CopiedWord, (bool InSource, bool InCopy, bool Same)> look)
    {
        var count = default(CopyCount);
        for (var i = 0; i < _source.Count; i++)
        {
            if (_inCopy[i] < 0) continue;
            var (inSource, inCopy, same) = look(_source[i], _copy[_inCopy[i]]);
            var right = same && inSource ? 1 : 0;
            count += new CopyCount(inSource ? 1 : 0, right, inCopy ? 1 : 0, right);
            if (!same) _faults.Add((measure, $"{(inSource ? inCopy ? "changed" : "lost" : "added")}: {Quote(_source, i, i)}"));
        }
        _counts[measure] = count;
    }

    private static string Quote(IReadOnlyList<CopiedWord> words, int first, int last)
    {
        const int most = 12;
        (first, last) = (Math.Max(first, 0), Math.Min(last, words.Count - 1));
        var text = string.Join(' ', words.Skip(first).Take(Math.Min(last - first + 1, most)).Select(word => word.Text));
        return last - first >= most ? $"\"{text} …\" ({last - first + 1} words)" : $"\"{text}\"";
    }
}
