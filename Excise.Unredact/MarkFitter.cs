using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.HiddenContent;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Unredact;

/// <summary>
/// Measures the gap under each redaction mark and the words that could have filled it (#1589), by the font, size and
/// spacing of the text that is left on the mark's line.
/// </summary>
internal sealed class MarkFitter
{
    /// <summary>How much of an em lies between two words at least. Less is kerning.</summary>
    private const double SmallestWordSpace = 0.1;

    /// <summary>And at most. More is a column or a removed word.</summary>
    private const double LargestWordSpace = 1;

    /// <summary>How much of an em a box may miss at the ends of its text, in all.</summary>
    private const double MissedByBox = 0.1;

    private readonly PdfDocument _document;
    private readonly IReadOnlyList<CandidateWord> _words;
    private readonly Lazy<HashSet<string>> _callersInCapitals;
    private readonly Dictionary<int, Page?> _pages = [];
    private readonly Dictionary<(object Font, Capitals Capitals), RedactionFitAnalyzer.WordMeasures> _measures = [];

    public MarkFitter(PdfDocument document, IReadOnlyList<CandidateWord> words)
    {
        _document = document;
        _words = words;
        _callersInCapitals = new(() => words.Where(IsCallers).Select(w => w.Text.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>What could have stood under <paramref name="mark"/>, or null when no text on the page says how to measure.</summary>
    public RedactionFitAnalyzer.FitReport? Analyse(RedactionMark mark, double tolerancePt = RedactionFitAnalyzer.DefaultTolerancePt)
    {
        if (PageOf(mark.PageNumber) is not { } page) return null;
        var box = mark.Rect.Normalize();
        if (NearestAnchor(page.Letters, box) is not { } anchor) return null;

        var (ruler, font) = page.RulerOf(anchor);
        var size = RecoveryGeometry.DrawnSizePt(anchor);
        var fromMark = RedactionFitAnalyzer.WidthBudget.FromMark(box.Width, size);
        if (ruler == null)
            return RedactionFitAnalyzer.Analyse(fromMark, page.BaseFontOf(anchor), size, []);

        var em = ruler.EmPt(anchor) ?? size;
        fromMark = fromMark with { OvershootPt = em * MissedByBox };
        var letters = LineOf(page.Letters, anchor, box);
        var gap = GapUnder(letters, box, ruler, em);
        var space = gap is { } hole ? WordSpace(SegmentAround(letters, hole, ruler, em), hole, ruler, em) : null;
        var line = new RedactionFitAnalyzer.LineMeasure(ruler, em, anchor.CharSpacingAfter, space);

        var budget = fromMark;
        if (gap != null && HasLetterUnder(letters, box))
        {
            budget = fromMark with { Basis = "mark width (text has moved under the mark)" };
        }
        else if (gap is { } found)
        {
            // Without a word space on the line or in the font, the bounds are all there is.
            budget = found.OpenSides == 0 || line.SpacePt > 0
                ? RedactionFitAnalyzer.WidthBudget.FromMeasuredGap(found.WidthPt, line.SpacePt, found.OpenSides, fromMark, em)
                : RedactionFitAnalyzer.WidthBudget.Intersect(fromMark,
                    RedactionFitAnalyzer.WidthBudget.FromNeighbourGap(found.WidthPt, em / 4, found.OpenSides));
        }

        return RedactionFitAnalyzer.Analyse(budget, line, MeasuresFor(ruler, font, IsInCapitals(letters) ? Capitals.Only : page.HasWordsInCapitals ? Capitals.Too : Capitals.No), tolerancePt);
    }

    private RedactionFitAnalyzer.WordMeasures MeasuresFor(FontRuler ruler, PdfDictionary? font, Capitals capitals)
    {
        var key = (font ?? (object)ruler.BaseFont, capitals);
        // Keyed by the font in the file. A page learns its own kerning, but a word list is measured once in each font.
        if (_measures.TryGetValue(key, out var known)) return known;
        var words = capitals switch
        {
            Capitals.Only => InCapitals(_words),
            Capitals.Too => WithNamesInCapitals(),
            _ => _words,
        };
        return _measures[key] = new RedactionFitAnalyzer.WordMeasures(ruler, words);
    }

    /// <summary>Whether to test the words in capitals as well, for a list that says Jane Doe.</summary>
    private enum Capitals
    {
        No,
        /// <summary>The page sets some words in capitals: "Mr. DOE said".</summary>
        Too,
        /// <summary>The line is all in capitals: "JANE DOE, Plaintiff".</summary>
        Only,
    }

    /// <summary>
    /// The words, and the names in capitals too. A name of the caller's list that the page itself has in capitals is
    /// still the caller's.
    /// </summary>
    private IEnumerable<CandidateWord> WithNamesInCapitals()
    {
        var capitals = InCapitals(_words.Where(w => w.IsName)).ToDictionary(w => w.Text, StringComparer.Ordinal);
        foreach (var word in _words)
        {
            var isCallers = capitals.Remove(word.Text) && !IsCallers(word)
                            && _callersInCapitals.Value.Contains(word.Text);
            yield return isCallers ? word with { Sources = [CandidateWords.CallersList, .. word.Sources] } : word;
        }
        foreach (var name in capitals.Values) yield return name;
    }

    private static bool IsCallers(CandidateWord word) => word.Sources.Contains(CandidateWords.CallersList);

    private static IEnumerable<CandidateWord> InCapitals(IEnumerable<CandidateWord> words) =>
        words.GroupBy(w => w.Text.ToUpperInvariant(), StringComparer.Ordinal)
            .Select(same => same.MaxBy(w => (IsCallers(w), w.SourceCount, w.Mentions))! with { Text = same.Key, IsName = same.Any(w => w.IsName) });

    private static bool IsInCapitals(List<Letter> line)
    {
        const int Enough = 4;
        var cased = line.SelectMany(l => l.Value).Where(c => char.IsUpper(c) || char.IsLower(c)).ToList();
        return cased.Count >= Enough && cased.All(char.IsUpper);
    }

    /// <summary>
    /// The surviving glyph nearest the mark on roughly its baseline. Vertical
    /// proximity first: a glyph on the same line is the one whose font the
    /// removed run shared, even if a closer glyph sits on the line above.
    /// </summary>
    private static Letter? NearestAnchor(IReadOnlyList<Letter> letters, PdfRectangle mark)
    {
        var midY = (mark.Bottom + mark.Top) / 2.0;
        // A tall box touches the lines above and below as well. The line it covers is the one it covers most of.
        var onMark = letters
            .Where(l => l.GlyphRectangle.Bottom <= mark.Top && l.GlyphRectangle.Top >= mark.Bottom && !IsBlank(l))
            .ToList();
        if (onMark.Count > 0)
        {
            var baseline = onMark.GroupBy(l => Math.Round(l.StartY, 1))
                .MaxBy(line => line.Max(l => Math.Min(mark.Top, l.GlyphRectangle.Top) - Math.Max(mark.Bottom, l.GlyphRectangle.Bottom)))!;
            return baseline.MinBy(l => Math.Min(
                Math.Abs(l.GlyphRectangle.Right - mark.Left), Math.Abs(l.GlyphRectangle.Left - mark.Right)));
        }
        return letters.Where(l => !IsBlank(l)).MinBy(l => Math.Abs((l.GlyphRectangle.Bottom + l.GlyphRectangle.Top) / 2.0 - midY));
    }

    /// <summary>The letters on the anchor's baseline, from left to right, or none when the anchor isn't on the mark's line.</summary>
    private static List<Letter> LineOf(IReadOnlyList<Letter> letters, Letter anchor, PdfRectangle mark)
    {
        if (anchor.GlyphRectangle.Bottom > mark.Top || anchor.GlyphRectangle.Top < mark.Bottom) return [];
        var reach = anchor.GlyphRectangle.Height * 0.2;
        return letters
            .Where(l => Math.Abs(l.StartY - anchor.StartY) <= reach && l.BaselineAngle == 0 && !l.IsVerticalWriting)
            .OrderBy(l => l.GlyphRectangle.Left)
            .ToList();
    }

    /// <summary>
    /// #1589 — the hole in the line under the mark, from where the pen stood after one letter to where the next begins.
    /// <paramref name="OpenSides"/> is how many of the two sides end at a letter and not at a blank, which is still there:
    /// the word space on such a side may have gone with the text.
    /// </summary>
    private readonly record struct Gap(double Left, double Right, int OpenSides)
    {
        public double WidthPt => Right - Left;
    }

    /// <summary>
    /// The widest hole that the mark covers most of. Null unless there is a letter on both sides: a mark at the start or
    /// end of a line has only one neighbour, and taking the page edge for the other would look like a measurement.
    /// </summary>
    private static Gap? GapUnder(List<Letter> line, PdfRectangle mark, FontRuler ruler, double em)
    {
        var at = -1;
        Gap widest = default;
        for (var i = 0; i + 1 < line.Count; i++)
        {
            Letter before = line[i], after = line[i + 1];
            double left = PenAfter(before, ruler), right = after.GlyphRectangle.Left;
            var covered = Math.Min(right, mark.Right) - Math.Max(left, mark.Left);
            if (covered < Math.Min(right - left, mark.Width) / 2 || right <= left) continue;
            if (at >= 0 && widest.WidthPt >= right - left) continue;
            at = i;
            widest = new Gap(left, right, (IsBlank(before) ? 0 : 1) + (IsBlank(after) ? 0 : 1));
        }
        if (at < 0) return null;

        // A program that justifies by moving the pen beside each blank did so beside the blanks of the removed words too.
        var (beforeBlank, afterBlank) = ShiftsBesideBlanks(SegmentAround(line, widest, ruler, em), ruler, em);
        var moved = widest with
        {
            Left = widest.Left + (IsBlank(line[at]) ? afterBlank : 0),
            Right = widest.Right - (IsBlank(line[at + 1]) ? beforeBlank : 0),
        };
        return moved.WidthPt > 0 ? moved : widest;
    }

    /// <summary>
    /// Whether the mark covers most of a letter that is left on its line. A redaction takes out what it covers, so the
    /// letter got there afterwards: MuPDF closes part of the gap, which then says less than the box does.
    /// </summary>
    private static bool HasLetterUnder(List<Letter> line, PdfRectangle mark) => line.Any(letter =>
    {
        var glyph = letter.GlyphRectangle;
        return !IsBlank(letter) && Math.Min(glyph.Right, mark.Right) - Math.Max(glyph.Left, mark.Left) > (glyph.Right - glyph.Left) / 2;
    });

    /// <summary>
    /// The letters of the line without those of another column or table cell, which has its own word space: up to the
    /// first hole on each side that is wider than a word space.
    /// </summary>
    private static List<Letter> SegmentAround(List<Letter> line, Gap removed, FontRuler ruler, double em)
    {
        var before = line.Where(l => l.GlyphRectangle.Left < removed.Left).ToList();
        var after = line.Skip(before.Count).ToList();
        for (var i = before.Count - 1; i > 0; i--)
            if (IsHole(before[i - 1], before[i])) { before.RemoveRange(0, i); break; }
        for (var i = 0; i + 1 < after.Count; i++)
            if (IsHole(after[i], after[i + 1])) { after.RemoveRange(i + 1, after.Count - i - 1); break; }
        return [.. before, .. after];

        bool IsHole(Letter a, Letter b) => b.GlyphRectangle.Left - PenAfter(a, ruler) > em * LargestWordSpace;
    }

    /// <summary>How far the pen moves before a blank and after one, beyond the blank's own width: the middle case of each.</summary>
    private static (double Before, double After) ShiftsBesideBlanks(List<Letter> segment, FontRuler ruler, double em)
    {
        List<double> before = [], after = [];
        for (var i = 0; i + 1 < segment.Count; i++)
        {
            var (a, b) = (segment[i], segment[i + 1]);
            if (IsBlank(a) == IsBlank(b)) continue;
            var shift = b.GlyphRectangle.Left - PenAfter(a, ruler);
            if (Math.Abs(shift) < em * LargestWordSpace) (IsBlank(b) ? before : after).Add(shift);
        }
        return (Middle(before) ?? 0, Middle(after) ?? 0);
    }

    private static double? Middle(List<double> values)
    {
        if (values.Count == 0) return null;
        values.Sort();
        return values[(values.Count - 1) / 2];
    }

    /// <summary>Where the pen stands after a letter: its width and the letter and word spacing that go with it.</summary>
    private static double PenAfter(Letter letter, FontRuler ruler) =>
        ruler.EmPt(letter) is { } em
            ? letter.GlyphRectangle.Left + letter.DisplacementThousandths * em / 1000
            : letter.GlyphRectangle.Right + letter.CharSpacingAfter;

    /// <summary>
    /// The space between words on this line, which a justified line stretches: the middle one of those that are left.
    /// Null when no other two words are left on it.
    /// </summary>
    private static double? WordSpace(List<Letter> line, Gap removed, FontRuler ruler, double em)
    {
        var spaces = new List<double>();
        Letter? last = null;
        foreach (var letter in line)
        {
            if (IsBlank(letter)) continue;
            if (last != null)
            {
                double left = PenAfter(last, ruler), right = letter.GlyphRectangle.Left;
                var isRemoved = right > removed.Left && left < removed.Right;
                // The dots that lead to a page number are no words.
                var isLeader = IsMark(last) && IsMark(letter);
                if (!isRemoved && !isLeader && right - left > em * SmallestWordSpace && right - left < em * LargestWordSpace) spaces.Add(right - left);
            }
            last = letter;
        }
        return Middle(spaces);
    }

    private static bool IsMark(Letter letter) => !letter.Value.Any(char.IsLetterOrDigit);

    private static bool IsBlank(Letter letter) => string.IsNullOrWhiteSpace(letter.Value);

    private Page? PageOf(int number)
    {
        if (_pages.TryGetValue(number, out var known)) return known;
        Page? page = null;
        try
        {
            var source = _document.GetPage(number);
            if (source.Letters.Count > 0) page = new Page(source);
        }
        // A fit is a hint about a mark, never a finding: a page with no
        // readable neighbours only gets no hint.
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { /* no hint */ }
        return _pages[number] = page;
    }

    /// <summary>A page's letters and the rulers of its fonts.</summary>
    private sealed class Page(PdfPage page)
    {
        private readonly Dictionary<string, (FontRuler? Ruler, PdfDictionary? Font)> _rulers = new(StringComparer.Ordinal);

        /// <summary>Different words in capitals that make them a habit of the page and not an abbreviation or two.</summary>
        private const int EnoughInCapitals = 3;

        private bool? _hasWordsInCapitals;

        public IReadOnlyList<Letter> Letters { get; } = page.Letters;

        /// <summary>Whether lines with small letters also have words of four or more capitals.</summary>
        public bool HasWordsInCapitals => _hasWordsInCapitals ??= page.Text.Split('\n')
            .Where(line => line.Any(char.IsLower))
            .SelectMany(line => line.Split(' '))
            .Select(word => word.Trim('.', ',', ';', ':', '(', ')'))
            .Where(word => word.Length >= 4 && word.All(char.IsUpper))
            .Distinct(StringComparer.Ordinal).Take(EnoughInCapitals).Count() == EnoughInCapitals;

        public (FontRuler? Ruler, PdfDictionary? Font) RulerOf(Letter letter)
        {
            if (_rulers.TryGetValue(letter.FontName, out var known)) return known;
            return _rulers[letter.FontName] = FindRuler(page, Letters, letter);
        }

        public string BaseFontOf(Letter letter) => MarkFitter.BaseFontOf(page, letter);
    }

    /// <summary>The widths of the font that <paramref name="letter"/> is set in, or null when nothing says them.</summary>
    internal static FontRuler? RulerOf(PdfPage page, IReadOnlyList<Letter> letters, Letter letter) => FindRuler(page, letters, letter).Ruler;

    private static (FontRuler? Ruler, PdfDictionary? Font) FindRuler(PdfPage page, IReadOnlyList<Letter> letters, Letter letter)
    {
        try
        {
            var inFont = letters.Where(l => l.FontName == letter.FontName).ToList();
            // The name is the resource's (/F1), which a form on the page can give to another font.
            foreach (var font in FontsNamed(page, letter.FontName))
                if (FontRuler.Of(page, font, inFont) is { } ruler && ruler.WidthOf(letter) != null) return (ruler, font);
        }
        // A damaged font leaves the words unmeasured, which the report says.
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { /* the standard faces are left */ }
        return (FontRuler.Standard(BaseFontOf(page, letter)), null);
    }

    private static string BaseFontOf(PdfPage page, Letter letter) =>
        FontsNamed(page, letter.FontName).Select(f => f.ResolveName(page.Document, "BaseFont")).FirstOrDefault(n => !string.IsNullOrEmpty(n))
        ?? letter.FontName;

    /// <summary>The fonts a page calls <paramref name="name"/>: its own, then those of the forms drawn on it.</summary>
    internal static IEnumerable<PdfDictionary> FontsNamed(PdfPage page, string name)
    {
        const int Deepest = 4;
        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        return page.Resources == null ? [] : In(page.Resources, Deepest);

        IEnumerable<PdfDictionary> In(PdfDictionary resources, int depth)
        {
            var document = page.Document;
            if (!seen.Add(resources)) yield break;
            if (resources.ResolveDictionary(document, "Font")?.GetOptional(name) is { } own && document.Resolve(own) is PdfDictionary font)
                yield return font;
            if (depth == 0 || resources.ResolveDictionary(document, "XObject") is not { } objects) yield break;
            foreach (var entry in objects)
                if (document.Resolve(entry.Value) is PdfStream form && form.ResolveName(document, "Subtype") == "Form"
                    && form.ResolveDictionary(document, "Resources") is { } nested)
                    foreach (var inner in In(nested, depth - 1)) yield return inner;
        }
    }
}
