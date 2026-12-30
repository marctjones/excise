using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction.Recovery;

/// <summary>One page of a document, compared with the same page of another release of it.</summary>
internal sealed class ReleasePageComparison
{
    /// <summary>With a larger share of different words, it isn't the same page.</summary>
    private const double MostDifferentWords = 0.2;

    /// <summary>With more empty places than this, the other page simply has more on it.</summary>
    private const double MostExtraWords = 0.5;

    /// <summary>Words before and after the hidden text that both pages must have.</summary>
    private const int WordsAround = 2;

    /// <summary>How far to look for them past other hidden words.</summary>
    private const int FarthestWordAround = 8;

    /// <summary>The widest space around removed words, in letter heights. A blank to fill in is wider.</summary>
    private const double WidestSpace = 1.0;

    private readonly IReadOnlyList<Word> _otherWords;
    private readonly PageAlignment _alignment;
    private readonly IReadOnlyList<RedactionMark> _marks;
    private readonly LetterGrid _letters;
    private readonly PdfRectangle _pageBox;
    private readonly List<ReadWord> _words = [];

    private enum LetterState { Same, Different, Marked, Labelled, Blank }

    /// <summary>A word of the other release, and what this page has in the place of each letter.</summary>
    private sealed record ReadWord(Word Word, LetterState[] States, int?[] Marks)
    {
        /// <summary>The other release hides something here itself, so the two pages can't be compared in this place.</summary>
        public bool IsLabel { get; } = RemovedTextLabel.Matches(Word.Text);
        public bool IsSame => !IsLabel && States.All(state => state == LetterState.Same);
        public bool IsDifferent => !IsLabel && States.Contains(LetterState.Different);
        public bool IsHidden => !IsLabel && !IsSame && !IsDifferent;
        public bool IsBlank => IsHidden && !States.Any(state => state is LetterState.Marked or LetterState.Labelled);
    }

    /// <summary>Hidden letters that stand next to each other on one line.</summary>
    private sealed record Run(List<(ReadWord Word, List<int> Letters)> Parts, int? Mark)
    {
        public string Text => string.Join(' ', Parts.Select(part =>
            string.Concat(part.Letters.Select(i => part.Word.Word.Letters[i].Value)).Trim()));
        public IEnumerable<Letter> Letters => Parts.SelectMany(part => part.Letters.Select(i => part.Word.Word.Letters[i]));
        public int Count(LetterState state) => Parts.Sum(part => part.Letters.Count(i => part.Word.States[i] == state));
    }

    /// <summary>Why the two pages could not be compared, or null.</summary>
    public string? NotCompared { get; private set; }

    /// <summary>Words that both pages show in the same place.</summary>
    public int SameWords { get; private set; }

    /// <summary>Words of the other page where this one shows something else and has no mark. Stamps in the margins don't count.</summary>
    public int DifferentWords { get; private set; }

    /// <summary>What was found. A page can have findings and still count as not compared, for a passage that has no place.</summary>
    public IReadOnlyList<OtherReleaseText> Findings { get; private set; } = [];

    /// <summary>Only the header and footer show that the two pages belong together.</summary>
    public bool IsPlacedByMargin { get; }

    private ReleasePageComparison(PdfPage page, int pageNumber, IReadOnlyList<Word> otherWords, PageAlignment alignment)
    {
        _otherWords = otherWords;
        _alignment = alignment;
        _marks = RedactionMarkDetector.DetectPage(page, pageNumber);
        _letters = new LetterGrid(page.GetWords());
        _pageBox = page.CropBox.Normalize();
    }

    private ReleasePageComparison(string notCompared)
    {
        _otherWords = [];
        _marks = [];
        _letters = new LetterGrid([]);
        NotCompared = notCompared;
    }

    private ReleasePageComparison(ReleaseWordOrder order)
        : this("")
    {
        SameWords = order.SameWords;
        DifferentWords = order.DifferentWords;
        Findings = order.Findings;
        NotCompared = order.HasUnplacedPassage ? ReleaseScan.Unplaced : null;
    }

    private ReleasePageComparison(ReleaseScan scan)
        : this("")
    {
        NotCompared = scan.NotCompared;
        SameWords = scan.SameWords;
        DifferentWords = scan.DifferentWords;
        Findings = scan.Findings;
        IsPlacedByMargin = scan.IsPlacedByMargin;
    }

    /// <summary>
    /// Compares by the place of the letters, and by the order of the words where the pages are laid out differently or
    /// where that explains more: a program that closes up a gap moves the rest of the line.
    /// </summary>
    public static ReleasePageComparison Compare(PdfDocument document, int pageNumber, PdfDocument other, int otherNumber)
    {
        if (ReleaseScan.IsScan(document.GetPage(pageNumber)) || ReleaseScan.IsScan(other.GetPage(otherNumber)))
            return new ReleasePageComparison(ReleaseScan.Compare(document, pageNumber, other, otherNumber));

        var byPlace = CompareByPlace(document, pageNumber, other, otherNumber);
        if (byPlace.NotCompared == null && byPlace.DifferentWords == 0) return byPlace;
        var byOrder = ReleaseWordOrder.Compare(document, pageNumber, other, otherNumber);
        return byOrder.IsSameText && (byPlace.NotCompared != null || byOrder.DifferentWords < byPlace.DifferentWords)
            ? new ReleasePageComparison(byOrder)
            : byPlace;
    }

    private static ReleasePageComparison CompareByPlace(PdfDocument document, int pageNumber, PdfDocument other, int otherNumber)
    {
        var page = document.GetPage(pageNumber);
        var otherWords = other.GetPage(otherNumber).GetWords();
        if (PageAlignment.Find(otherWords, page.GetWords(), out var enoughWords) is not { } alignment)
            return new ReleasePageComparison(enoughWords
                ? "the two pages are laid out differently"
                : "the two pages have too little text in common");

        var comparison = new ReleasePageComparison(page, pageNumber, otherWords, alignment);
        comparison.ReadWords();
        if (comparison.NotCompared == null) comparison.FindHiddenText(pageNumber, otherNumber);
        return comparison;
    }

    private void ReadWords()
    {
        foreach (var word in _otherWords)
        {
            var states = new LetterState[word.Letters.Count];
            var marks = new int?[word.Letters.Count];
            for (var i = 0; i < states.Length; i++) (states[i], marks[i]) = Read(word.Letters[i]);
            _words.Add(new ReadWord(word, states, marks));
        }

        SameWords = _words.Count(word => word.IsSame);
        DifferentWords = _words.Count(word => word.IsDifferent && !IsInStampMargin(word.Word.BoundingBox));
        var blank = Enumerable.Range(0, _words.Count).Count(IsAmongBlanks);
        if (DifferentWords > (SameWords + DifferentWords) * MostDifferentWords || blank > _words.Count * MostExtraWords)
            NotCompared = "the two pages say different things";
    }

    /// <summary>Whether this word and the ones beside it are missing without a trace.</summary>
    private bool IsAmongBlanks(int index) =>
        _words[index].IsBlank
        && (index == 0 || _words[index - 1].IsBlank)
        && (index == _words.Count - 1 || _words[index + 1].IsBlank);

    private (LetterState State, int? Mark) Read(Letter letter)
    {
        var (x, y) = _alignment.Apply(letter.StartX, letter.StartY);
        if (string.IsNullOrWhiteSpace(letter.Value) || _letters.Has(letter.Value, x, y)) return (LetterState.Same, null);

        var place = _alignment.Apply(letter.GlyphRectangle);
        var middleX = (place.Left + place.Right) / 2;
        var middleY = (place.Bottom + place.Top) / 2;
        for (var i = 0; i < _marks.Count; i++)
        {
            if (_marks[i].Rect.Contains(middleX, middleY)) return (LetterState.Marked, i);
        }

        return _letters.At(place) switch
        {
            null => (LetterState.Blank, null),
            { } word when RemovedTextLabel.Matches(word.Text) => (LetterState.Labelled, null),
            _ => (LetterState.Different, null),
        };
    }

    private void FindHiddenText(int pageNumber, int otherNumber)
    {
        var findings = new List<OtherReleaseText>();
        for (var start = 0; start < _words.Count; start++)
        {
            if (!_words[start].IsHidden) continue;
            var end = start;
            while (end + 1 < _words.Count && _words[end + 1].IsHidden) end++;

            var before = HasSameWords(start - 1, -1);
            var after = HasSameWords(end + 1, 1);
            var isInText = Adjoins(start - 1, start) && Adjoins(end, end + 1);
            foreach (var run in Runs(start, end))
            {
                if (!run.Text.Any(char.IsLetterOrDigit)) continue;
                var place = run.Count(LetterState.Marked) * 2 >= run.Letters.Count() ? HiddenPlace.Mark
                    : isInText || run.Count(LetterState.Labelled) > 0 ? HiddenPlace.Gap
                    : HiddenPlace.Blank;
                var box = new Word(run.Letters.ToList()).BoundingBox;
                if (place == HiddenPlace.Blank && IsInStampMargin(box) && !(before && after)) continue;

                var doubts = new List<string>();
                if (!before || !after)
                    doubts.Add(before ? "the words after it don't match"
                        : after ? "the words before it don't match"
                        : "the words around it don't match");
                if (place == HiddenPlace.Blank) doubts.Add("nothing shows that text was removed here");
                if (run.Letters.Any(letter => letter.IsInvisible))
                    doubts.Add("it comes from the invisible text of a scan, which can be misread");
                findings.Add(new OtherReleaseText(pageNumber, _alignment.Apply(box), run.Text, otherNumber, place, doubts));
            }
            start = end;
        }
        Findings = findings;
    }

    /// <summary>Whether the nearest words in this direction that aren't hidden themselves are the same on both pages.</summary>
    private bool HasSameWords(int index, int step)
    {
        var same = 0;
        for (var looked = 0; looked < FarthestWordAround && index >= 0 && index < _words.Count; looked++, index += step)
        {
            if (_words[index].IsHidden || _words[index].IsLabel) continue;
            if (!_words[index].IsSame) return false;
            if (++same == WordsAround) return true;
        }
        return false;
    }

    /// <summary>Whether the second of two words follows the first on its line, no more than a space away.</summary>
    private bool Adjoins(int first, int second)
    {
        if (first < 0 || second >= _words.Count) return false;
        var last = _words[first].Word.Letters[^1];
        var next = _words[second].Word.Letters[0];
        return IsOnLine(last, next) && Distance(last, next) <= WidestSpace * LetterHeight(last);
    }

    /// <summary>The hidden letters of these words, cut where a line, a wide space or another mark begins.</summary>
    private List<Run> Runs(int start, int end)
    {
        var runs = new List<Run>();
        Letter? last = null;
        for (var w = start; w <= end; w++)
        {
            var word = _words[w];
            for (var i = 0; i < word.States.Length; i++)
            {
                if (word.States[i] == LetterState.Same) continue;
                var letter = word.Word.Letters[i];
                var run = runs.Count > 0 ? runs[^1] : null;
                if (run == null || last == null || !IsOnLine(last, letter)
                    || Distance(last, letter) > 3 * LetterHeight(last)
                    || run.Mark is { } mark && word.Marks[i] is { } other && mark != other)
                {
                    runs.Add(run = new Run([], word.Marks[i]));
                }
                else if (run.Mark == null && word.Marks[i] is { } first)
                {
                    runs[^1] = run = run with { Mark = first };
                }

                if (run.Parts.Count == 0 || run.Parts[^1].Word != word) run.Parts.Add((word, []));
                run.Parts[^1].Letters.Add(i);
                last = letter;
            }
        }
        return runs;
    }

    private bool IsInStampMargin(PdfRectangle otherPlace) =>
        RemovedTextLabel.IsInStampMargin(_alignment.Apply(otherPlace), _pageBox);

    private static bool IsOnLine(Letter a, Letter b)
    {
        if (Math.Abs(a.BaselineAngle - b.BaselineAngle) > 0.01) return false;
        var (dx, dy) = (b.StartX - a.StartX, b.StartY - a.StartY);
        var across = -dx * Math.Sin(a.BaselineAngle) + dy * Math.Cos(a.BaselineAngle);
        var along = dx * Math.Cos(a.BaselineAngle) + dy * Math.Sin(a.BaselineAngle);
        return Math.Abs(across) < LetterHeight(a) / 2 && along > -LetterHeight(a) / 2;
    }

    /// <summary>The space between two letters of one line.</summary>
    private static double Distance(Letter a, Letter b) =>
        (b.StartX - a.StartX) * Math.Cos(a.BaselineAngle) + (b.StartY - a.StartY) * Math.Sin(a.BaselineAngle) - a.Width;

    private static double LetterHeight(Letter letter) => RecoveryGeometry.DrawnSizePt(letter);

    /// <summary>The letters of the page, found by their place.</summary>
    private sealed class LetterGrid
    {
        private const double Cell = 12;
        private readonly Dictionary<(int, int), List<(Letter Letter, Word Word)>> _cells = [];

        public LetterGrid(IReadOnlyList<Word> words)
        {
            foreach (var word in words)
            {
                foreach (var letter in word.Letters)
                {
                    var key = Key(letter.StartX, letter.StartY);
                    if (!_cells.TryGetValue(key, out var cell)) _cells[key] = cell = [];
                    cell.Add((letter, word));
                }
            }
        }

        public bool Has(string value, double x, double y) =>
            Near(x - PageAlignment.Tolerance, y - PageAlignment.Tolerance, x + PageAlignment.Tolerance, y + PageAlignment.Tolerance)
                .Any(near => near.Letter.Value == value
                    && Math.Abs(near.Letter.StartX - x) <= PageAlignment.Tolerance
                    && Math.Abs(near.Letter.StartY - y) <= PageAlignment.Tolerance);

        /// <summary>A word with a letter that takes up a good part of this place, or null.</summary>
        public Word? At(PdfRectangle place)
        {
            // A letter reaches out from its starting point, so the search begins a letter's size further out.
            var reach = Math.Max(place.Width, place.Height) + Cell;
            return Near(place.Left - reach, place.Bottom - reach, place.Right + reach, place.Top + reach)
                .Where(near => !string.IsNullOrWhiteSpace(near.Letter.Value)
                    && RecoveryReportBuilder.OverlapFraction(place, near.Letter.GlyphRectangle) > 0.2)
                .Select(near => near.Word)
                .FirstOrDefault();
        }

        private IEnumerable<(Letter Letter, Word Word)> Near(double left, double bottom, double right, double top)
        {
            var (firstX, firstY) = Key(left, bottom);
            var (lastX, lastY) = Key(right, top);
            for (var x = firstX; x <= lastX; x++)
            {
                for (var y = firstY; y <= lastY; y++)
                {
                    if (!_cells.TryGetValue((x, y), out var cell)) continue;
                    foreach (var letter in cell) yield return letter;
                }
            }
        }

        private static (int, int) Key(double x, double y) => ((int)Math.Floor(x / Cell), (int)Math.Floor(y / Cell));
    }
}
