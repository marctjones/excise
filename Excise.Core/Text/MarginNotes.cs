using System.Text.RegularExpressions;
using Excise.Core.Graphics;

namespace Excise.Core.Text;

/// <summary>
/// Reading order for text with short notes in its margin, as US public laws have (#2794). A note stands
/// on the lines of the text beside it, so reading line by line puts it inside a sentence. Here a note in
/// the right margin comes before the paragraph it stands beside, and one in the left margin after it, so
/// that note and text never follow each other on one line. No note comes before or after the part of a
/// paragraph that goes on from or to another page.
/// Used for selection and copied text only: <c>PdfPage.Text</c>, which search and redaction by term read, and
/// the text a drawn redaction mark lists do not come through here.
/// </summary>
internal static partial class MarginNotes
{
    /// <summary>Lines of text a margin needs beside it.</summary>
    private const int MinimumTextLines = 8;

    /// <summary>The widest note, as a share of the text's width.</summary>
    private const double MaximumWidth = 0.35;

    /// <summary>Notes are set smaller than the text. Cells of a table and labels of a form are not.</summary>
    private const double MaximumSize = 0.9;

    // Not "(12)", "iv." or "(iii)".
    [GeneratedRegex(@"^(?!\W*[ivxlcIVXLC]+\W*$).*\p{L}{3}")]
    private static partial Regex Word();

    private sealed record Line(List<Letter> Letters, double Left, double Right, double Baseline, double Size);

    /// <summary><paramref name="letters"/> with the notes out of the sentences, or null when the page has none.</summary>
    /// <param name="letters">The page's letters.</param>
    /// <param name="sortText">Puts the letters without the notes in order.</param>
    public static List<Letter>? TrySort(IReadOnlyList<Letter> letters, Func<List<Letter>, List<Letter>> sortText)
    {
        if (letters.Any(l => TextSelectionEngine.ContainsStrongRtl(l.Value))) return null;
        var ink = letters.Where(l => !string.IsNullOrWhiteSpace(l.Value)).ToList();
        if (ink.Count == 0) return null;
        var size = Median(ink.Select(Size));

        // The text decides where the margins are: several lines start, or end, there.
        var lines = Lines(ink.Where(l => Size(l) > MaximumSize * size));
        if (lines.Count < MinimumTextLines) return null;
        var (left, right) = (Edge(lines.Select(l => l.Left).Order(), size), Edge(lines.Select(l => l.Right).OrderDescending(), size));
        if (left is not { } from || right is not { } to || to - from < 18 * size) return null;
        // Running text, not the parts of a chart or form.
        if (lines.Count(l => l.Right - l.Left > 0.6 * (to - from)) * 2 < lines.Count) return null;

        var notes = Lines(ink.Where(l => Size(l) <= MaximumSize * size && (l.GlyphRectangle.Left >= to || l.GlyphRectangle.Right <= from)))
            .Where(note => note.Right - note.Left <= MaximumWidth * (to - from)
                && note.Baseline < lines[0].Baseline + size && note.Baseline > lines[^1].Baseline - size)
            .ToList();
        // Text that runs into the margin on a note's line is a wide line, not text with a note.
        notes.RemoveAll(note => lines.Any(l => Math.Abs(l.Baseline - note.Baseline) < size
            && (note.Left >= to ? l.Right > note.Left : l.Left < note.Right)));
        if (notes.Count == 0 || notes.Count > lines.Count * 0.75) return null;

        var noteLetters = notes.SelectMany(n => n.Letters).ToHashSet<Letter>(ReferenceEqualityComparer.Instance);
        // The space after a note belongs to it.
        foreach (var space in letters.Where(l => string.IsNullOrWhiteSpace(l.Value)))
        {
            if (notes.Find(n => Math.Abs(n.Baseline - space.StartY) < 0.5 && space.GlyphRectangle.Left >= n.Left - 1
                    && space.GlyphRectangle.Left <= n.Right + size) is not { } note) continue;
            note.Letters.Add(space);
            noteLetters.Add(space);
        }

        var result = sortText(letters.Where(l => !noteLetters.Contains(l)).ToList());
        // All lines of a note go where its first line does.
        var places = new List<(int Key, Line Note)>();
        foreach (var side in notes.GroupBy(note => note.Right <= from))
        {
            var above = double.PositiveInfinity;
            foreach (var note in side)
            {
                var goesOn = above - note.Baseline < 1.3 * size;
                // The number of a paragraph or line stands in the margin too, and belongs where it is.
                if (!goesOn && !Word().IsMatch(string.Concat(note.Letters.Select(l => l.Value)))) return null;
                places.Add((goesOn ? places[^1].Key : PlaceOf(note, lines, to, size, side.Key), note));
                above = note.Baseline;
            }
        }
        // From the bottom up, so that an earlier place stays valid.
        foreach (var place in places.GroupBy(p => p.Key, p => p.Note).OrderByDescending(g => g.Key))
        {
            var at = place.Key == lines.Count ? result.FindIndex(l => ReferenceEquals(l, lines[^1].Letters[^1])) + 1
                : result.FindIndex(l => ReferenceEquals(l, lines[place.Key].Letters[0]));
            if (at < 0 || (at == 0 && place.Key == lines.Count)) return null;
            result.InsertRange(at, place.OrderByDescending(n => n.Baseline).SelectMany(n => n.Letters));
        }
        return result;
    }

    /// <summary>The line before which a note goes: the first of the paragraph beside it, or of the next one.</summary>
    private static int PlaceOf(Line note, List<Line> lines, double right, double size, bool isLeft)
    {
        var beside = Math.Max(0, lines.FindLastIndex(l => l.Baseline > note.Baseline - 0.6 * size));
        for (var i = beside + 1; i < lines.Count && isLeft; i++)
            if (StartsParagraph(i)) return i;
        for (var i = beside; i > 0; i--)
            if (StartsParagraph(i)) return i;
        // The page may start in the middle of a paragraph.
        if (lines.Count > 1 && lines[0].Left > lines[1].Left + 0.8 * size) return 0;
        for (var i = 1; i < lines.Count; i++)
            if (StartsParagraph(i)) return i;
        return lines.Count;

        bool StartsParagraph(int i) =>
            lines[i - 1].Right < right - 2 * size
            || lines[i].Left > lines[i - 1].Left + 0.8 * size
            || lines[i - 1].Baseline - lines[i].Baseline > 1.35 * Median(lines.Zip(lines.Skip(1), (a, b) => a.Baseline - b.Baseline));
    }

    private static List<Line> Lines(IEnumerable<Letter> letters) =>
        TextSelectionEngine.GroupIntoLines(letters, byDrawnSize: true)
            .Select(line =>
            {
                var ordered = line.OrderBy(l => l.GlyphRectangle.Left).ToList();
                return new Line(ordered, ordered[0].GlyphRectangle.Left, ordered.Max(l => l.GlyphRectangle.Right),
                    Median(ordered.Select(l => l.StartY)), Median(ordered.Select(Size)));
            })
            .OrderByDescending(line => line.Baseline).ToList();

    /// <summary>The first of <paramref name="places"/> that three or more lines share, or null.</summary>
    private static double? Edge(IEnumerable<double> places, double size)
    {
        var sorted = places.ToList();
        for (var i = 0; i + 2 < sorted.Count; i++)
            if (Math.Abs(sorted[i + 2] - sorted[i]) <= 0.3 * size) return sorted[i];
        return null;
    }

    private static double Size(Letter letter) => TextSelectionEngine.EmSize(letter);

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        return sorted.Count == 0 ? 0 : sorted[sorted.Count / 2];
    }
}
