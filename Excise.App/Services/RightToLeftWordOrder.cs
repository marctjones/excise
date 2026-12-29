using System.Text;
using Excise.Core.Graphics;
using Excise.Core.Text;

namespace Excise.App.Services;

/// <summary>
/// Puts the words of a Hebrew or Arabic line in the order they are read, for Find (#2613).
/// </summary>
/// <remarks>
/// <para>Some programs draw parts of such a line out of order: LibreOffice draws the end of an
/// accented word after the rest of the line, and Typst can draw a closing full stop before it.
/// The page's words follow the file, so the last word of the line was then not next to the first
/// word of the line below, and a phrase over the break was not found.</para>
/// <para>Only Find reads this order. Copying and redaction read the page's letters.</para>
/// <para>A line that holds a left-to-right letter keeps its order, because its words do not all
/// run the same way. So does a line whose words already run from right to left.</para>
/// </remarks>
internal static class RightToLeftWordOrder
{
    // The line tolerance of TextExtractor.BuildWords, which cut these words.
    private const double SameLinePoints = 5.0;

    // A blank narrower than this fraction of the glyph size is not a word space.
    private const double WordGapEm = 0.15;

    internal static IReadOnlyList<Word> Apply(IReadOnlyList<Word> words)
    {
        List<Word>? result = null; // stays null while every line keeps its order
        for (var start = 0; start < words.Count;)
        {
            var end = start + 1;
            if (!MayStartRightToLeftLine(words[start].Text))
            {
                result?.Add(words[start]);
                start = end;
                continue;
            }

            while (end < words.Count && SameLine(words[end - 1], words[end]))
                end++;
            if (Reordered(words, start, end) is { } line)
            {
                result ??= [.. words.Take(start)];
                result.AddRange(line);
            }
            else if (result != null)
            {
                for (var i = start; i < end; i++)
                    result.Add(words[i]);
            }
            start = end;
        }
        return result ?? words;
    }

    /// <summary>A line drawn out of order can also start with its full stop, or with a number.</summary>
    private static bool MayStartRightToLeftLine(string text)
    {
        foreach (var rune in text.EnumerateRunes())
            if (Rune.IsLetter(rune))
                return RightToLeftLetters.Is(rune.Value);
        return true;
    }

    private static bool SameLine(Word a, Word b)
    {
        var (last, first) = (Anchor(a), Anchor(b));
        return !TextSelectionEngine.DirectionChanges(last, first)
            && Math.Abs(TextSelectionEngine.LineFrame(last).Baseline - TextSelectionEngine.LineFrame(first).Baseline) <= SameLinePoints;
    }

    /// <summary>A letter that stands on the line: an accent can be drawn above it.</summary>
    private static Letter Anchor(Word word) =>
        word.Letters.FirstOrDefault(l => l.Value.Any(char.IsLetterOrDigit)) ?? word.Letters[0];

    /// <summary>The line's words from right to left, or null when they are to stay as they are.</summary>
    private static List<Word>? Reordered(IReadOnlyList<Word> words, int start, int end)
    {
        var hasRightToLeft = false;
        for (var i = start; i < end; i++)
        {
            foreach (var rune in words[i].Text.EnumerateRunes())
            {
                if (RightToLeftLetters.Is(rune.Value)) hasRightToLeft = true;
                else if (Rune.IsLetter(rune)) return null;
            }
        }
        if (!hasRightToLeft) return null;

        var line = new List<(Word Word, int At, double Left, double Right)>(end - start);
        var inOrder = true;
        for (var i = start; i < end; i++)
        {
            var (left, right) = Extent(words[i]);
            if (line.Count > 0 && right > line[^1].Right) inOrder = false;
            line.Add((words[i], i, left, right));
        }
        if (inOrder) return null;

        // OrderByDescending keeps the file's order between equals.
        var result = new List<Word>(line.Count);
        (Word Word, int At, double Left, double Right)? previous = null;
        foreach (var next in line.OrderByDescending(w => w.Right))
        {
            // Pieces of one word that the drawing order had set apart are one word again.
            if (previous is { } p && next.At != p.At + 1 && Touches(p.Left, next.Right, p.Word))
                result[^1] = new Word([.. result[^1].Letters, .. next.Word.Letters]);
            else
                result.Add(next.Word);
            previous = next;
        }
        return result;
    }

    private static bool Touches(double left, double right, Word word)
    {
        var size = word.Letters.Max(l => l.FontSize);
        return left - right <= WordGapEm * size && right - left <= 0.5 * size;
    }

    private static (double Left, double Right) Extent(Word word)
    {
        var (left, right) = (double.MaxValue, double.MinValue);
        foreach (var letter in word.Letters)
        {
            var box = TextSelectionEngine.LineFrame(letter).Box;
            left = Math.Min(left, Math.Min(box.Left, box.Right));
            right = Math.Max(right, Math.Max(box.Left, box.Right));
        }
        return (left, right);
    }
}
