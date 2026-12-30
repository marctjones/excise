using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Unredact;

/// <summary>
/// Compares a page with another release that has other line breaks, by the order of the words. Text can have moved to the
/// page before or after, so three pages of the other release are read.
/// </summary>
/// <remarks>
/// The place of a word proves nothing here, so everything found is a guess. More words around the hidden text have to
/// match than on pages that are laid out alike.
/// </remarks>
internal sealed class ReleaseWordOrder
{
    private const string OnlyWordOrder = "the pages are laid out differently, so only the order of the words shows where it belongs";

    /// <summary>With fewer words in common, two pages are not the same text.</summary>
    private const int FewestSameWords = 15;

    private const double SmallestSameShare = 0.5;

    /// <summary>Words before and after the hidden text that both must have.</summary>
    private const int WordsAround = 4;

    /// <summary>Longer text without a mark in its place was added to the other release, not removed from this one.</summary>
    private const int LongestWithoutMark = 60;

    /// <summary>A longer stretch of different text is left alone, since lining it up word by word takes too long.</summary>
    private const int LongestStretch = 400;

    private readonly record struct Place(Word Word, int Page, bool InMargin);

    private readonly PdfPage _page;
    private readonly int _pageNumber;
    private readonly List<Place> _words;
    private readonly List<Place> _other;

    /// <summary>Every three words in a row on this page, and on the ones beside it.</summary>
    private readonly HashSet<(string, string, string)> _phrasesHere;

    /// <summary>For each word of the page, the same word of the other release, or -1.</summary>
    private readonly int[] _same;

    /// <summary>Whether enough of the page is in the other release to say anything.</summary>
    public bool IsSameText { get; private set; }

    public int SameWords { get; private set; }

    public int DifferentWords { get; private set; }

    /// <summary>Whether the other release has a long passage that is neither reported nor on this page in other words.</summary>
    public bool HasUnplacedPassage { get; private set; }

    public List<OtherReleaseText> Findings { get; } = [];

    private ReleaseWordOrder(PdfDocument document, int pageNumber, PdfDocument other, int otherNumber)
    {
        _page = document.GetPage(pageNumber);
        _pageNumber = pageNumber;
        _words = Read(document, pageNumber).ToList();
        _other = Enumerable.Range(otherNumber - 1, 3)
            .Where(number => number >= 1 && number <= other.PageCount)
            .SelectMany(number => Read(other, number))
            .ToList();
        _phrasesHere = Enumerable.Range(pageNumber - 1, 3)
            .Where(number => number >= 1 && number <= document.PageCount)
            .SelectMany(number => Phrases(number == pageNumber ? _words : Read(document, number).ToList()))
            .ToHashSet();
        _same = new int[_words.Count];
        Array.Fill(_same, -1);
    }

    public static ReleaseWordOrder Compare(PdfDocument document, int pageNumber, PdfDocument other, int otherNumber)
    {
        var comparison = new ReleaseWordOrder(document, pageNumber, other, otherNumber);
        comparison.MatchPhrases();
        comparison.MatchBetween();
        comparison.SameWords = comparison._same.Count(index => index >= 0);
        comparison.IsSameText = comparison.SameWords >= FewestSameWords
            && comparison.SameWords >= comparison._words.Count * SmallestSameShare;
        if (comparison.IsSameText) comparison.FindHiddenText();
        return comparison;
    }

    /// <summary>The words of a page, without what is written in place of removed ones.</summary>
    private static IEnumerable<Place> Read(PdfDocument document, int pageNumber)
    {
        var page = document.GetPage(pageNumber);
        return page.GetWords()
            .Where(word => word.Text.Any(char.IsLetterOrDigit) && !RemovedTextLabel.Matches(word.Text))
            .Select(word => new Place(word, pageNumber, RemovedTextLabel.IsInStampMargin(word.BoundingBox, page.CropBox.Normalize())));
    }

    /// <summary>Matches every three words in a row that both have exactly once, where they come in the same order.</summary>
    private void MatchPhrases()
    {
        var there = PhrasesOnce(_other);
        var pairs = PhrasesOnce(_words)
            .Where(phrase => there.ContainsKey(phrase.Key))
            .Select(phrase => (Here: phrase.Value, There: there[phrase.Key]))
            .OrderBy(pair => pair.Here)
            .ToList();
        foreach (var (here, other) in LongestRising(pairs))
        {
            for (var i = 0; i < 3; i++) _same[here + i] = other + i;
        }
    }

    private static IEnumerable<(string, string, string)> Phrases(List<Place> words) =>
        Enumerable.Range(0, Math.Max(0, words.Count - 2)).Select(i => (words[i].Word.Text, words[i + 1].Word.Text, words[i + 2].Word.Text));

    private static Dictionary<(string, string, string), int> PhrasesOnce(List<Place> words)
    {
        var phrases = new Dictionary<(string, string, string), int>();
        for (var i = 0; i + 2 < words.Count; i++)
        {
            var phrase = (words[i].Word.Text, words[i + 1].Word.Text, words[i + 2].Word.Text);
            phrases[phrase] = phrases.ContainsKey(phrase) ? -1 : i;
        }
        return phrases.Where(phrase => phrase.Value >= 0).ToDictionary();
    }

    /// <summary>The most pairs that rise on both sides.</summary>
    private static IEnumerable<(int Here, int There)> LongestRising(List<(int Here, int There)> pairs)
    {
        var ends = new List<int>();
        var before = new int[pairs.Count];
        for (var i = 0; i < pairs.Count; i++)
        {
            var at = 0;
            while (at < ends.Count && pairs[ends[at]].There < pairs[i].There) at++;
            before[i] = at == 0 ? -1 : ends[at - 1];
            if (at == ends.Count) ends.Add(i);
            else ends[at] = i;
        }

        var rising = new List<(int, int)>();
        for (var i = ends.Count == 0 ? -1 : ends[^1]; i >= 0; i = before[i]) rising.Add(pairs[i]);
        rising.Reverse();
        return rising;
    }

    /// <summary>Lines up the single words between the matched phrases.</summary>
    private void MatchBetween()
    {
        var here = 0;
        var there = 0;
        var isFirst = true;
        for (var i = 0; i <= _words.Count; i++)
        {
            if (i < _words.Count && _same[i] < 0) continue;
            var end = i < _words.Count ? _same[i] : _other.Count;
            // Before the first phrase and after the last one the other release goes on with other pages.
            if (!isFirst && i < _words.Count) Match(here, i, there, end);
            isFirst = false;
            here = i + 1;
            there = end + 1;
        }
    }

    private void Match(int here, int hereEnd, int there, int thereEnd)
    {
        var (rows, columns) = (hereEnd - here, thereEnd - there);
        if (rows <= 0 || columns <= 0 || rows > LongestStretch || columns > LongestStretch) return;
        var longest = new int[rows + 1, columns + 1];
        for (var r = rows - 1; r >= 0; r--)
        {
            for (var c = columns - 1; c >= 0; c--)
                longest[r, c] = IsSame(here + r, there + c) ? longest[r + 1, c + 1] + 1 : Math.Max(longest[r + 1, c], longest[r, c + 1]);
        }
        for (int r = 0, c = 0; r < rows && c < columns;)
        {
            if (IsSame(here + r, there + c)) _same[here + r++] = there + c++;
            else if (longest[r + 1, c] >= longest[r, c + 1]) r++;
            else c++;
        }
    }

    private bool IsSame(int here, int there) => _words[here].Word.Text == _other[there].Word.Text;

    private void FindHiddenText()
    {
        var marks = RedactionMarkDetector.DetectPage(_page, _pageNumber);
        var labels = _page.GetWords().Where(word => RemovedTextLabel.Matches(word.Text)).ToList();
        var last = -1;
        HasUnplacedPassage = IsMissingBeside(_same.First(index => index >= 0), -1) || IsMissingBeside(_same.Last(index => index >= 0), 1);
        for (var i = 0; i < _words.Count; i++)
        {
            if (_same[i] < 0) continue;
            if (last >= 0)
            {
                var onlyHere = Enumerable.Range(last + 1, i - last - 1).Count(index => !_words[index].InMargin);
                var onlyThere = _other.GetRange(_same[last] + 1, _same[i] - _same[last] - 1).Where(place => !place.InMargin).ToList();
                if (onlyHere > 0 && onlyThere.Count > 0) DifferentWords += Math.Min(onlyHere, onlyThere.Count);
                if (onlyHere > 0 && onlyThere.Count - onlyHere >= ReleaseScan.LongPassage) HasUnplacedPassage = true;
                else if (onlyThere.Count > 0 && i == last + 1) Add(last, i, onlyThere, marks, labels);
            }
            last = i;
        }
    }

    /// <summary>
    /// Whether the other release goes on, before the first matching word or after the last one, with a long passage that
    /// neither this page nor the ones beside it have. It can't be said which of them hides it.
    /// </summary>
    private bool IsMissingBeside(int index, int step)
    {
        var passage = new List<Place>();
        for (var i = index + step; i >= 0 && i < _other.Count && _other[i].Page == _other[index].Page && passage.Count < ReleaseScan.LongPassage; i += step)
        {
            if (!_other[i].InMargin) passage.Add(_other[i]);
        }
        if (step < 0) passage.Reverse();
        return passage.Count == ReleaseScan.LongPassage && !Phrases(passage).Any(_phrasesHere.Contains);
    }

    private void Add(int before, int after, List<Place> hidden, IReadOnlyList<RedactionMark> marks, List<Word> labels)
    {
        var column = Column(before, after);
        var (place, rect) = PlaceBetween(_words[before].Word.BoundingBox, _words[after].Word.BoundingBox, column, marks, labels);
        var hasWordsAround = HasSameWords(before, -1) && HasSameWords(after, 1);
        if (place == HiddenPlace.Blank && (!hasWordsAround || hidden.Count > LongestWithoutMark))
        {
            HasUnplacedPassage |= hidden.Count >= ReleaseScan.LongPassage;
            return;
        }

        var doubts = new List<string> { OnlyWordOrder };
        if (!hasWordsAround) doubts.Add("too few words around it match");
        if (place == HiddenPlace.Blank) doubts.Add("nothing shows that text was removed here");
        Findings.Add(new OtherReleaseText(
            _pageNumber, rect, string.Join(' ', hidden.Select(word => word.Word.Text)), hidden[0].Page, place, doubts));
    }

    private bool HasSameWords(int index, int step)
    {
        for (var i = 0; i < WordsAround; i++, index += step)
        {
            if (index < 0 || index >= _words.Count || _same[index] < 0) return false;
        }
        return true;
    }

    /// <summary>How far the text around the place reaches to the left and right, so that marks in another column don't count.</summary>
    private (double Left, double Right) Column(int before, int after)
    {
        const int Around = 15;
        var first = Math.Max(0, before - Around);
        var boxes = _words.GetRange(first, Math.Min(_words.Count, after + Around + 1) - first).Select(place => place.Word.BoundingBox).ToList();
        return (boxes.Min(box => box.Left), boxes.Max(box => box.Right));
    }

    /// <summary>What the page shows between two words that follow each other, and where.</summary>
    private static (HiddenPlace Place, PdfRectangle Rect) PlaceBetween(
        PdfRectangle before, PdfRectangle after, (double Left, double Right) column, IReadOnlyList<RedactionMark> marks, List<Word> labels)
    {
        bool IsBetween(PdfRectangle rect)
        {
            var middle = (rect.Bottom + rect.Top) / 2;
            var isAfter = IsBeside(rect, before) ? rect.Left >= before.Right - 2 : middle < before.Bottom;
            var isBefore = IsBeside(rect, after) ? rect.Right <= after.Left + 2 : middle > after.Top;
            return isAfter && isBefore && rect.Right > column.Left - 2 && rect.Left < column.Right + 2;
        }

        var covered = marks.Select(mark => mark.Rect).Where(IsBetween).ToList();
        if (covered.Count > 0) return (HiddenPlace.Mark, covered[0]);
        var label = labels.Find(word => IsBetween(word.BoundingBox));
        if (label != null) return (HiddenPlace.Gap, label.BoundingBox);

        var height = Math.Max(1, before.Height);
        if (!IsBeside(before, after) || after.Left <= before.Right)
            return (HiddenPlace.Blank, new PdfRectangle(before.Right, before.Bottom, before.Right + height, before.Top));
        var hole = new PdfRectangle(before.Right, before.Bottom, after.Left, before.Top);
        return (hole.Width > 1.5 * height ? HiddenPlace.Gap : HiddenPlace.Blank, hole);
    }

    private static bool IsBeside(PdfRectangle a, PdfRectangle b) =>
        Math.Min(a.Top, b.Top) - Math.Max(a.Bottom, b.Bottom) > 0.3 * Math.Min(a.Height, b.Height);
}
