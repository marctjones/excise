using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Excise.Core.Graphics;

namespace Excise.Core.Text;

/// <summary>Reads the signs of a formula, check marks and bullets on the line they stand on, wherever in the content they are drawn (#2802).</summary>
internal static class LateDrawnSigns
{
    /// <summary>
    /// A producer may draw a line's letters and then its signs (#2802). When those
    /// later glyphs sit in the gaps of the same line, read the line left to right.
    /// A line with a wide gap, such as two columns, keeps the order it already has.
    /// </summary>
    internal static List<Letter> ReadLateGlyphsOnTheirLine(List<Letter> ordered)
    {
        if (ordered.Count < 2)
            return ordered;
        if (ordered.Any(letter => letter.IsVerticalWriting) ||
            ordered.Any(letter => LetterGeometry.ContainsStrongRtl(letter.Value)))
            return ordered;

        // Group by the letter boxes, the same rule JoinText uses for a line break.
        // Font size is the wrong measure here: some files set a size hundreds of
        // times the drawn letters, and that would join every row of the page.
        var lines = LinesByLetterBox(ordered);
        var lineOf = new Dictionary<Letter, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < lines.Count; i++)
            foreach (var letter in lines[i])
                lineOf[letter] = i;

        var slots = new List<int>[lines.Count];
        for (var i = 0; i < ordered.Count; i++)
            (slots[lineOf[ordered[i]]] ??= []).Add(i);

        // Each stretch of a line keeps its place on the page. Signs drawn somewhere else in
        // the stream join the stretch they stand in; other text drawn elsewhere, such as a
        // note beside a paragraph, stays where it is, so no word is torn apart.
        var stretchStartingAt = new Dictionary<Letter, List<Letter>>(ReferenceEqualityComparer.Instance);
        var moved = new HashSet<Letter>(ReferenceEqualityComparer.Instance);
        foreach (var line in slots)
        {
            var parts = ConsecutiveParts(line, ordered);
            var signs = parts.Where(IsSigns).ToList();
            foreach (var part in parts)
            {
                if (IsSigns(part))
                    continue;
                var left = part.Min(letter => letter.GlyphRectangle.Left);
                var right = part.Max(letter => letter.GlyphRectangle.Right);
                var members = new List<Letter>(part);
                var joining = signs.Where(sign => sign[0].GlyphRectangle.Left >= left - SignReach
                    && sign[^1].GlyphRectangle.Right <= right + SignReach).ToList();
                foreach (var sign in joining)
                    members.AddRange(sign);

                // An accent or a Thai tone mark can start where its letter does: it goes with its letter.
                var units = WithTheirMarks(members);
                if (units.Count < 2 || !ShouldReadLeftToRight(units.ConvertAll(unit => unit[0])))
                    continue;
                stretchStartingAt[part[0]] =
                    units.OrderBy(unit => unit[0].GlyphRectangle.Left).SelectMany(unit => unit).ToList();
                moved.UnionWith(members);
                signs.RemoveAll(joining.Contains);
            }
        }
        if (stretchStartingAt.Count == 0)
            return ordered;

        var result = new List<Letter>(ordered.Count);
        foreach (var letter in ordered)
        {
            if (stretchStartingAt.TryGetValue(letter, out var stretch))
                result.AddRange(stretch);
            else if (!moved.Contains(letter))
                result.Add(letter);
        }
        return result;
    }

    // A sign can end or begin its stretch, a word space or so away.
    private const double SignReach = 18;

    private static List<List<Letter>> WithTheirMarks(List<Letter> letters)
    {
        var units = new List<List<Letter>>();
        foreach (var letter in letters)
        {
            if (units.Count > 0 && letter.Value.Length > 0 && Rune.TryGetRuneAt(letter.Value, 0, out var rune)
                && Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark
                    or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
                units[^1].Add(letter);
            else
                units.Add([letter]);
        }
        return units;
    }

    private static List<List<Letter>> ConsecutiveParts(List<int> slots, List<Letter> ordered)
    {
        var parts = new List<List<Letter>>();
        for (var i = 0; i < slots.Count; i++)
        {
            if (i == 0 || slots[i] != slots[i - 1] + 1)
                parts.Add([]);
            parts[^1].Add(ordered[slots[i]]);
        }
        return parts;
    }

    private static bool IsSigns(List<Letter> part) =>
        part.Any(letter => !string.IsNullOrWhiteSpace(letter.Value)) &&
        !part.Any(letter => letter.Value.Any(char.IsLetterOrDigit));

    private static List<List<Letter>> LinesByLetterBox(List<Letter> letters)
    {
        var lines = new List<List<Letter>>();
        foreach (var letter in letters.OrderByDescending(letter =>
                     (letter.GlyphRectangle.Bottom + letter.GlyphRectangle.Top) * 0.5))
        {
            var centre = (letter.GlyphRectangle.Bottom + letter.GlyphRectangle.Top) * 0.5;
            var height = Math.Max(1, letter.GlyphRectangle.Height);
            // The lines come from the top down, so only the last few can be near enough.
            // The topmost of those takes the letter.
            List<Letter>? host = null;
            for (var i = lines.Count - 1; i >= 0; i--)
            {
                var sample = lines[i][0];
                var distance = (sample.GlyphRectangle.Bottom + sample.GlyphRectangle.Top) * 0.5 - centre;
                if (distance > 0.5 * height)
                    break;
                if (distance <= 0.5 * Math.Max(1, sample.GlyphRectangle.Height))
                    host = lines[i];
            }
            if (host == null)
                lines.Add([letter]);
            else
                host.Add(letter);
        }
        return lines;
    }

    private static bool ShouldReadLeftToRight(List<Letter> line)
    {
        var backwards = 0;
        var forwards = 0;
        for (var i = 1; i < line.Count; i++)
        {
            if (line[i].StartX + 0.5 < line[i - 1].StartX) backwards++;
            else if (line[i].StartX > line[i - 1].StartX + 0.5) forwards++;
        }
        // A mirrored or turned line already reads in its own order. Sorting it by
        // the left edge would spell the word backwards.
        if (backwards == 0 || backwards > forwards)
            return false;

        var sorted = line.OrderBy(letter => letter.GlyphRectangle.Left).ToList();
        var height = sorted.Max(letter => letter.GlyphRectangle.Height);
        var limit = Math.Max(18, height * 2);
        for (var i = 1; i < sorted.Count; i++)
        {
            var previous = sorted[i - 1].GlyphRectangle;
            var current = sorted[i].GlyphRectangle;
            if (current.Left - previous.Right > limit)
                return false;
            var overlap = Math.Min(previous.Right, current.Right) - Math.Max(previous.Left, current.Left);
            var narrower = Math.Min(previous.Width, current.Width);
            if (narrower > 0 && overlap > 0.3 * narrower)
                return false;
        }
        return true;
    }
}
