using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction.Recovery;

/// <summary>
/// Compares two releases of a page by the searchable text of a scan. Scans of the same paper are turned and stretched a
/// little, and each was read with its own mistakes, so whole words are compared and may differ in a few letters.
/// </summary>
/// <remarks>Everything found is a guess: the text can be misread, and a word missing from a scan's text may still be in its picture.</remarks>
internal sealed partial class ReleaseScan
{
    private const string Misread = "it comes from the searchable text of a scan, which can be misread";
    private const string MayBeMissed = "this page is a scan, and its searchable text can lack words that the picture shows";

    /// <summary>With a larger share of different words, it isn't the same page.</summary>
    private const double MostDifferentWords = 0.3;

    /// <summary>Two readings of one page differ in this share of the words or less.</summary>
    private const double OrdinaryMistakes = 0.05;

    private const int WordsAround = 2;

    /// <summary>
    /// Text recognition reads a black box as a few wide letters, such as "MM", "HEE" or "[i". So this share of the letters
    /// of the other reading, over the same width, is a box and not another word.
    /// </summary>
    private const double LettersOfBox = 0.6;

    /// <summary>The widest space around removed words, in letter heights.</summary>
    private const double WidestSpace = 1.5;

    /// <summary>Labelled is a label or the reading of a box, Ignored a place that the other release hides itself.</summary>
    private enum State { Same, Different, Marked, Labelled, Missing, Ignored }

    private readonly List<Word> _words;
    private readonly List<PdfRectangle> _places;
    private readonly List<State> _states;

    public string? NotCompared { get; private set; }
    public int SameWords { get; private set; }

    /// <summary>Words that the two pages read differently. Stamps in the margins don't count.</summary>
    public int DifferentWords { get; private set; }
    public List<OtherReleaseText> Findings { get; } = [];

    /// <summary>Only the header and footer show where the pages lie on each other, and files of one court share those.</summary>
    public bool IsPlacedByMargin { get; }

    private ReleaseScan(PdfPage page, int pageNumber, PdfPage other, int otherNumber)
    {
        _words = other.GetWords().Where(IsReadable).ToList();
        _places = [];
        _states = [];
        var here = page.GetWords().Where(IsReadable).ToList();
        if (ScanAlignment.Find(_words, here, other.CropBox.Normalize(), page.CropBox.Normalize()) is not { } alignment)
        {
            NotCompared = "the text of the two scans doesn't line up";
            return;
        }

        IsPlacedByMargin = alignment.IsByMargin;
        var matched = new HashSet<Word>();
        var marks = RedactionMarkDetector.DetectPage(page, pageNumber);
        foreach (var word in _words)
        {
            var place = alignment.Apply(word.BoundingBox);
            _places.Add(place);
            _states.Add(Read(word, place, here, marks, matched));
        }

        SameWords = _states.Count(state => state == State.Same);
        var otherBox = other.CropBox.Normalize();
        var different = Enumerable.Range(0, _words.Count).Count(index =>
            _states[index] == State.Different && !RemovedTextLabel.IsInStampMargin(_words[index].BoundingBox, otherBox));
        if (different > (SameWords + different) * MostDifferentWords)
            NotCompared = "the two pages say different things";
        else
        {
            var doubts = new List<string>();
            if (IsScan(other)) doubts.Add(Misread);
            if (IsScan(page)) doubts.Add(MayBeMissed);
            if (IsPlacedByMargin) doubts.Add("only the header and footer of the two pages match");
            var passages = FindPassages(pageNumber, otherNumber, doubts, here.Where(word => !matched.Contains(word)).ToList());
            FindHiddenText(pageNumber, otherNumber, doubts, passages);
        }
        DifferentWords = different > (SameWords + different) * OrdinaryMistakes ? different : 0;
    }

    /// <summary>Whether most of the page's text is the invisible text that makes a scan searchable.</summary>
    public static bool IsScan(PdfPage page)
    {
        var letters = page.Letters;
        return letters.Count(letter => letter.IsInvisible) * 2 > letters.Count;
    }

    public static ReleaseScan Compare(PdfDocument document, int pageNumber, PdfDocument other, int otherNumber) =>
        new(document.GetPage(pageNumber), pageNumber, other.GetPage(otherNumber), otherNumber);

    /// <summary>Specks and lines on the paper are read as single signs.</summary>
    private static bool IsReadable(Word word) =>
        RemovedTextLabel.Matches(word.Text) || word.Text.Count(char.IsLetterOrDigit) * 2 >= Math.Max(1, word.Text.Length);

    private static State Read(Word word, PdfRectangle place, List<Word> here, IReadOnlyList<RedactionMark> marks, HashSet<Word> matched)
    {
        if (RemovedTextLabel.Matches(word.Text)) return State.Ignored;

        // One reading can split a word that the other has whole.
        var found = here
            .Where(other => IsBeside(other.BoundingBox, place)
                && Math.Min(other.BoundingBox.Right, place.Right) - Math.Max(other.BoundingBox.Left, place.Left)
                    > 0.4 * Math.Min(other.BoundingBox.Width, place.Width))
            .OrderBy(other => other.BoundingBox.Left)
            .ToList();
        if (found.Any(other => IsSimilar(word.Text, other.Text)) || IsSimilar(word.Text, string.Concat(found.Select(other => other.Text))))
        {
            matched.UnionWith(found);
            return State.Same;
        }
        if (marks.Any(mark => RecoveryReportBuilder.OverlapFraction(place, mark.Rect) >= 0.5)) return State.Marked;
        if (found.Count == 0) return State.Missing;
        if (IsBox(found, word.Text, place)) return State.Labelled;
        if (found.Any(other => IsBox([word], other.Text, other.BoundingBox))) return State.Ignored;
        return found.Any(other => RemovedTextLabel.Matches(other.Text)) ? State.Labelled : State.Different;
    }

    private static bool IsBox(List<Word> reading, string text, PdfRectangle place)
    {
        var width = reading.Max(word => word.BoundingBox.Right) - reading.Min(word => word.BoundingBox.Left);
        return (reading.Sum(word => word.Text.Count(char.IsLetterOrDigit)) <= LettersOfBox * LettersOf(text).Length
                || reading.All(word => WideLetters().IsMatch(word.Text)))
            && width > 0.5 * place.Width && width < 1.5 * place.Width;
    }

    private void FindHiddenText(int pageNumber, int otherNumber, List<string> pageDoubts, HashSet<int> passages)
    {
        for (var start = 0; start < _words.Count; start++)
        {
            if (!IsHidden(start) || passages.Contains(start)) continue;
            var end = start;
            while (end + 1 < _words.Count && IsHidden(end + 1)) end++;

            var hasWordsAround = HasSameWords(start - 1, -1) && HasSameWords(end + 1, 1);
            var (follows, isFollowed) = (Adjoins(start - 1, start), Adjoins(end, end + 1));
            var isInText = follows && isFollowed
                || follows && BeginsLine(end + 1, end)
                || isFollowed && BeginsLine(start, start - 1);
            for (var first = start; first <= end;)
            {
                var last = first;
                while (last < end && IsNext(last, last + 1)) last++;
                var states = _states.GetRange(first, last - first + 1);
                var place = states.Contains(State.Marked) ? HiddenPlace.Mark
                    : isInText || states.Contains(State.Labelled) ? HiddenPlace.Gap
                    : HiddenPlace.Blank;
                var rect = Union(_places.GetRange(first, last - first + 1));
                var text = string.Join(' ', _words.GetRange(first, last - first + 1).Select(word => word.Text));
                first = last + 1;
                // An empty place says nothing here: every reading misses some words, above all in drawings.
                if (place == HiddenPlace.Blank || place == HiddenPlace.Gap && !hasWordsAround) continue;
                if (!HasWord(text)) continue;

                var doubts = new List<string>(pageDoubts);
                if (!hasWordsAround) doubts.Add("the words around it don't match");
                Findings.Add(new OtherReleaseText(pageNumber, rect, text, otherNumber, place, doubts));
            }
            start = end;
        }
    }

    /// <summary>
    /// Whether a word has three letters or digits in a row and no odd signs among them. Other findings are mostly specks
    /// and lines that one reading took for letters.
    /// </summary>
    private static bool HasWord(string text) => PlainWord().IsMatch(text);

    private bool IsHidden(int index) => _states[index] is State.Marked or State.Labelled or State.Missing;

    private bool HasSameWords(int index, int step)
    {
        for (var same = 0; index >= 0 && index < _words.Count; index += step)
        {
            if (_states[index] == State.Ignored) continue;
            if (_states[index] != State.Same) return false;
            if (++same == WordsAround) return true;
        }
        return false;
    }

    private bool Adjoins(int first, int second) => first >= 0 && second < _words.Count && IsNext(first, second);

    /// <summary>Whether a word is on another line than the one before it.</summary>
    private bool BeginsLine(int word, int previous) =>
        previous >= 0 && word < _words.Count && !IsBeside(_places[previous], _places[word]);

    /// <summary>Whether the second word follows the first on its line, no more than a space away.</summary>
    private bool IsNext(int first, int second)
    {
        var (a, b) = (_places[first], _places[second]);
        var space = b.Left - a.Right;
        return IsBeside(a, b) && space > -0.5 * a.Height && space < WidestSpace * a.Height;
    }

    private static bool IsBeside(PdfRectangle a, PdfRectangle b) =>
        Math.Min(a.Top, b.Top) - Math.Max(a.Bottom, b.Bottom) > 0.5 * Math.Min(a.Height, b.Height);

    private static PdfRectangle Union(List<PdfRectangle> places) => new(
        places.Min(place => place.Left), places.Min(place => place.Bottom),
        places.Max(place => place.Right), places.Max(place => place.Top));

    /// <summary>
    /// Whether two readings can be of the same word: one letter in four is different at most. A number has to be the
    /// same, because another number is another fact.
    /// </summary>
    internal static bool IsSimilar(string word, string other)
    {
        var a = LettersOf(word);
        var b = LettersOf(other);
        if (a == b) return true;
        if (a.Length < 3 || a.All(char.IsDigit) || b.All(char.IsDigit)) return false;
        var most = Math.Max(1, a.Length / 4);
        return Math.Abs(a.Length - b.Length) <= most && Distance(a, b) <= most;
    }

    private static string LettersOf(string word) =>
        string.Concat(word.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>What a box is mostly read as.</summary>
    [GeneratedRegex(@"^\W*[MNHEJ]{2,}\W*$", RegexOptions.CultureInvariant)]
    private static partial Regex WideLetters();

    [GeneratedRegex(@"(?<!\S)[^\p{L}\p{Nd}\s]*(?=\S*[\p{L}\p{Nd}]{3})[\p{L}\p{Nd}'’.,:/&@()-]+[^\p{L}\p{Nd}\s]*(?!\S)", RegexOptions.CultureInvariant)]
    private static partial Regex PlainWord();

    /// <summary>The letters to change, add or leave out to get from one word to the other.</summary>
    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var changed = diagonal + (a[i - 1] == b[j - 1] ? 0 : 1);
                diagonal = row[j];
                row[j] = Math.Min(changed, Math.Min(row[j], row[j - 1]) + 1);
            }
        }
        return row[b.Length];
    }
}
