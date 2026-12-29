using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Graphics;

namespace Excise.Core.Text;

/// <summary>
/// Puts the parts of a word together that a page does not draw one after the other. The letters of a page come in the
/// order they are drawn, and only what stands on the page says that two parts are one word.
/// </summary>
/// <remarks>
/// A part is moved only where it ends exactly where another one starts, on the same baseline, and the page draws
/// something well away from both between them. Letters drawn close to each other keep their order, because a font's
/// widths can be wrong and a raised letter, as in the LaTeX logo, stands over its neighbours. Where several parts fit,
/// as in text drawn twice, nothing is moved.
/// </remarks>
internal static class WordParts
{
    /// <summary>The size of the squares in which the start of a part is looked up.</summary>
    private const double Cell = 4;

    /// <summary>Letters <see cref="Start"/> to <see cref="End"/>, each of which touches the one before it.</summary>
    private readonly record struct Part(int Start, int End);

    /// <summary>The order in which <paramref name="letters"/> are read; null when it is the order they are in.</summary>
    public static List<int>? Order(IReadOnlyList<Letter> letters)
    {
        var parts = PartsOf(letters);
        if (parts.Count < 3) return null;
        var next = Links(letters, parts);
        if (next == null) return null;

        // The parts of a word are read where its longest one is.
        var follows = new HashSet<int>(next.Values);
        var words = new Dictionary<int, List<int>>();
        var elsewhere = new HashSet<int>();
        foreach (var first in next.Keys.Where(part => !follows.Contains(part)))
        {
            var word = new List<int> { first };
            while (next.TryGetValue(word[^1], out var part)) word.Add(part);
            var longest = word.MaxBy(part => parts[part].End - parts[part].Start);
            words[longest] = word;
            elsewhere.UnionWith(word.Where(part => part != longest));
        }

        var order = new List<int>(letters.Count);
        for (var i = 0; i < parts.Count; i++)
        {
            if (elsewhere.Contains(i)) continue;
            foreach (var part in words.TryGetValue(i, out var word) ? word : [i])
                order.AddRange(Enumerable.Range(parts[part].Start, parts[part].End - parts[part].Start + 1));
        }
        return order;
    }

    private static List<Part> PartsOf(IReadOnlyList<Letter> letters)
    {
        var parts = new List<Part>();
        var start = 0;
        for (var i = 1; i <= letters.Count; i++)
        {
            if (i < letters.Count && Touches(letters[i - 1], letters[i])) continue;
            parts.Add(new Part(start, i - 1));
            start = i;
        }
        return parts;
    }

    /// <summary>For each part that another one goes on from, that other one.</summary>
    private static Dictionary<int, int>? Links(IReadOnlyList<Letter> letters, List<Part> parts)
    {
        var starts = new Dictionary<(long, long), List<int>>();
        for (var i = 0; i < parts.Count; i++)
        {
            var first = parts[i].Start;
            if (!CanJoin(letters[first]) || first > 0 && IsNear(letters[first - 1], letters[first])) continue;
            var (box, baseline) = LetterGeometry.LineFrame(letters[parts[i].Start]);
            var cell = (CellOf(box.Left), CellOf(baseline));
            if (!starts.TryGetValue(cell, out var list)) starts[cell] = list = [];
            list.Add(i);
        }

        Dictionary<int, int>? next = null;
        var taken = new Dictionary<int, int>();
        for (var i = 0; i < parts.Count; i++)
        {
            var last = letters[parts[i].End];
            if (parts[i].End + 1 < letters.Count && IsNear(last, letters[parts[i].End + 1])) continue;
            if (!CanJoin(last) || OnlyStart(i, last) is not { } start) continue;
            (next ??= [])[i] = start;
            taken[start] = taken.GetValueOrDefault(start) + 1;
        }
        if (next == null) return null;
        foreach (var part in next.Where(link => taken[link.Value] > 1).Select(link => link.Key).ToList()) next.Remove(part);
        return next.Count == 0 ? null : next;

        int? OnlyStart(int part, Letter last)
        {
            var (box, baseline) = LetterGeometry.LineFrame(last);
            var reach = 0.15 * LetterGeometry.DrawnEm(last);
            int? found = null;
            for (var x = CellOf(box.Right - reach); x <= CellOf(box.Right + reach); x++)
                for (var y = CellOf(baseline - reach); y <= CellOf(baseline + reach); y++)
                    foreach (var start in starts.GetValueOrDefault((x, y)) ?? [])
                    {
                        if (start == part || !Touches(last, letters[parts[start].Start])) continue;
                        if (found != null) return null;
                        found = start;
                    }
            return found;
        }
    }

    private static long CellOf(double place) => (long)Math.Floor(place / Cell);

    /// <summary>Right-to-left lines and vertical text have orders of their own.</summary>
    private static bool CanJoin(Letter letter) =>
        !string.IsNullOrWhiteSpace(letter.Value) && !letter.IsVerticalWriting && !RightToLeftLetters.AreIn(letter.Value);

    /// <summary>Whether two letters drawn one after the other stand within a letter's height of each other.</summary>
    private static bool IsNear(Letter letter, Letter next)
    {
        if (LetterGeometry.WritingModeChanges(letter, next)) return false;
        var ((box, baseline), (nextBox, nextBaseline)) = (LetterGeometry.LineFrame(letter), LetterGeometry.LineFrame(next));
        var em = Math.Max(LetterGeometry.DrawnEm(letter), LetterGeometry.DrawnEm(next));
        return Math.Abs(baseline - nextBaseline) < em && nextBox.Left - box.Right < em && box.Left - nextBox.Right < em;
    }

    /// <summary>Whether a letter goes on right after another one on the same line, as inside a word.</summary>
    internal static bool Touches(Letter letter, Letter next)
    {
        if (LetterGeometry.WritingModeChanges(letter, next) || letter.IsInvisible != next.IsInvisible
            || letter.IsInHiddenOptionalContent != next.IsInHiddenOptionalContent) return false;
        var ((box, baseline), (nextBox, nextBaseline)) = (LetterGeometry.LineFrame(letter), LetterGeometry.LineFrame(next));
        var em = LetterGeometry.DrawnEm(letter);
        return Math.Abs(baseline - nextBaseline) < 0.1 * em && Math.Abs(nextBox.Left - box.Right) < 0.15 * em
            && nextBox.Left > box.Left;
    }
}
