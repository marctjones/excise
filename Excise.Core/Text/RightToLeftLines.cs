using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Excise.Core.Graphics;

namespace Excise.Core.Text;

/// <summary>
/// The letters of a page with each Hebrew or Arabic line in the order it is read (#2613).
/// </summary>
/// <remarks>
/// <para>Some programs draw parts of such a line out of order: LibreOffice draws the end of an accented word after the
/// rest of the line, and Typst can draw a closing full stop before it. The page's letters follow the file, so the last
/// word of the line is then not next to the first word of the line below, and a phrase over the break is not found.</para>
/// <para>A line that holds a left-to-right letter keeps its order, because its words do not all run the same way. So
/// does a line whose parts already run from right to left.</para>
/// </remarks>
internal static class RightToLeftLines
{
    private const double SameLinePoints = 5.0;

    /// <summary>Letters farther apart than this fraction of the glyph size are drawn as separate parts.</summary>
    private const double PartGapEm = 0.15;

    /// <summary>XeLaTeX maps a glyph its font lacks to this, which is not a character.</summary>
    private const string NoCharacter = "\uFFFF";

    /// <summary>A run of letters that read on from each other, by number, and its right end.</summary>
    private readonly record struct Part(List<int> Letters, double Right);

    /// <summary>
    /// The numbers of <paramref name="letters"/> in reading order, without those that stand for no character; null
    /// when that is every letter in the order given.
    /// </summary>
    public static int[]? OrderOf(IReadOnlyList<Letter> letters)
    {
        if (!letters.Any(l => l.Value == NoCharacter || RightToLeftLetters.AreIn(l.Value))) return null;

        var kept = Enumerable.Range(0, letters.Count).Where(i => letters[i].Value != NoCharacter).ToList();
        var order = new List<int>(kept.Count);
        for (var start = 0; start < kept.Count;)
        {
            var end = start + 1;
            for (var last = start; end < kept.Count; end++)
            {
                if (IsMark(letters[kept[end]])) continue; // an accent can be drawn above the line
                if (!OnOneLine(letters[kept[last]], letters[kept[end]])) break;
                last = end;
            }
            var line = kept.GetRange(start, end - start);
            order.AddRange(Reordered(letters, line) ?? line);
            start = end;
        }
        for (var i = 0; i < order.Count; i++)
            if (order[i] != i) return [.. order];
        return order.Count == letters.Count ? null : [.. order];
    }

    /// <summary>The line's letters from right to left, or null when they are to stay as they are.</summary>
    private static IEnumerable<int>? Reordered(IReadOnlyList<Letter> letters, List<int> line)
    {
        var hasRightToLeft = false;
        foreach (var number in line)
        {
            foreach (var rune in letters[number].Value.EnumerateRunes())
            {
                if (RightToLeftLetters.Is(rune.Value)) hasRightToLeft = true;
                else if (Rune.IsLetter(rune)) return null;
            }
        }
        if (!hasRightToLeft) return null;

        var parts = PartsOf(letters, line);
        for (var i = 1; i < parts.Count; i++)
            if (parts[i].Right > parts[i - 1].Right)
                return parts.OrderByDescending(p => p.Right).SelectMany(p => p.Letters); // keeps the file's order between equals
        return null;
    }

    private static List<Part> PartsOf(IReadOnlyList<Letter> letters, List<int> line)
    {
        var parts = new List<Part>();
        Letter? previous = null;
        foreach (var number in line)
        {
            var letter = letters[number];
            var (left, right) = Extent(letter);
            if (previous != null && (IsMark(letter) || ReadsOn(previous, letter)))
            {
                parts[^1].Letters.Add(number);
                if (!IsMark(letter)) parts[^1] = parts[^1] with { Right = Math.Max(parts[^1].Right, right) };
            }
            else
            {
                parts.Add(new Part([number], right));
            }
            if (!IsMark(letter) || previous == null) previous = letter;
        }
        return parts;
    }

    private static bool ReadsOn(Letter previous, Letter letter)
    {
        if (string.IsNullOrWhiteSpace(previous.Value) || string.IsNullOrWhiteSpace(letter.Value)) return false;
        var (a, b) = (Extent(previous), Extent(letter));
        var apart = Math.Max(a.Left, b.Left) - Math.Min(a.Right, b.Right);
        return apart <= PartGapEm * Math.Max(previous.FontSize, letter.FontSize);
    }

    private static bool OnOneLine(Letter a, Letter b) =>
        !TextSelectionEngine.DirectionChanges(a, b)
        && Math.Abs(TextSelectionEngine.LineFrame(a).Baseline - TextSelectionEngine.LineFrame(b).Baseline) <= SameLinePoints;

    private static bool IsMark(Letter letter) =>
        letter.Value.Length > 0 && letter.Value.All(c => char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark);

    private static (double Left, double Right) Extent(Letter letter)
    {
        var box = TextSelectionEngine.LineFrame(letter).Box;
        return (Math.Min(box.Left, box.Right), Math.Max(box.Left, box.Right));
    }
}
