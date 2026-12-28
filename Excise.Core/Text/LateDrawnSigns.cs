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
        foreach (var letter in ordered)
        {
            if (letter.IsVerticalWriting || LetterGeometry.ContainsStrongRtl(letter.Value))
                return ordered;
        }

        // Group by the letter boxes, the same rule JoinText uses for a line break.
        // Font size is the wrong measure here: some files set a size hundreds of
        // times the drawn letters, and that would join every row of the page.
        var lineOf = LinesByLetterBox(ordered);
        var parts = ConsecutiveParts(lineOf);
        var signsOfLine = SignsByLine(parts, ordered);

        // Each stretch of a line keeps its place on the page. Signs drawn somewhere else in
        // the stream join the stretch they stand in; other text drawn elsewhere, such as a
        // note beside a paragraph, stays where it is, so no word is torn apart.
        // Almost every stretch already reads left to right and has no signs drawn elsewhere, so
        // nothing is built for those: this runs for every page whose text is read.
        Dictionary<int, List<Letter>>? stretchStartingAt = null;
        var moved = new HashSet<Letter>(ReferenceEqualityComparer.Instance);
        foreach (var part in parts)
        {
            if (IsSigns(ordered, part))
                continue;
            var signs = signsOfLine?.GetValueOrDefault(part.Line);
            var joining = signs is { Count: > 0 } ? SignsWithin(ordered, part, signs) : [];
            if (joining.Count == 0 && !StepsBack(ordered, part))
                continue;

            var members = ordered.GetRange(part.Start, part.Count);
            foreach (var sign in joining)
                members.AddRange(ordered.GetRange(sign.Start, sign.Count));

            // An accent or a Thai tone mark can start where its letter does: it goes with its letter.
            var units = WithTheirMarks(members);
            if (units.Count < 2 || !ShouldReadLeftToRight(units.ConvertAll(unit => unit[0])))
                continue;
            (stretchStartingAt ??= [])[part.Start] =
                units.OrderBy(unit => unit[0].GlyphRectangle.Left).SelectMany(unit => unit).ToList();
            moved.UnionWith(members);
            signs?.RemoveAll(joining.Contains);
        }
        if (stretchStartingAt == null)
            return ordered;

        var result = new List<Letter>(ordered.Count);
        for (var i = 0; i < ordered.Count; i++)
        {
            if (stretchStartingAt.TryGetValue(i, out var stretch))
                result.AddRange(stretch);
            else if (!moved.Contains(ordered[i]))
                result.Add(ordered[i]);
        }
        return result;
    }

    /// <summary>Letters <paramref name="Start"/> up to <paramref name="End"/>, which follow each other on one line.</summary>
    private readonly record struct Part(int Line, int Start, int End)
    {
        internal int Count => End - Start;
    }

    // A sign can end or begin its stretch, a word space or so away.
    private const double SignReach = 18;

    private static List<List<Letter>> WithTheirMarks(List<Letter> letters)
    {
        var units = new List<List<Letter>>();
        foreach (var letter in letters)
        {
            if (units.Count > 0 && IsMark(letter.Value))
                units[^1].Add(letter);
            else
                units.Add([letter]);
        }
        return units;
    }

    private static bool IsMark(string value) =>
        // No mark comes before U+0300.
        value.Length > 0 && value[0] >= '\u0300' && Rune.TryGetRuneAt(value, 0, out var rune)
        && Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    private static List<Part> ConsecutiveParts(int[] lineOf)
    {
        var parts = new List<Part>();
        for (int start = 0, end; start < lineOf.Length; start = end)
        {
            for (end = start + 1; end < lineOf.Length && lineOf[end] == lineOf[start];) end++;
            parts.Add(new Part(lineOf[start], start, end));
        }
        return parts;
    }

    private static Dictionary<int, List<Part>>? SignsByLine(List<Part> parts, List<Letter> ordered)
    {
        Dictionary<int, List<Part>>? byLine = null;
        foreach (var part in parts)
        {
            if (!IsSigns(ordered, part))
                continue;
            byLine ??= [];
            if (!byLine.TryGetValue(part.Line, out var signs))
                byLine[part.Line] = signs = [];
            signs.Add(part);
        }
        return byLine;
    }

    private static List<Part> SignsWithin(List<Letter> ordered, Part part, List<Part> signs)
    {
        double left = double.PositiveInfinity, right = double.NegativeInfinity;
        for (var i = part.Start; i < part.End; i++)
        {
            var box = ordered[i].GlyphRectangle;
            left = Math.Min(left, box.Left);
            right = Math.Max(right, box.Right);
        }
        return signs.FindAll(sign => ordered[sign.Start].GlyphRectangle.Left >= left - SignReach
            && ordered[sign.End - 1].GlyphRectangle.Right <= right + SignReach);
    }

    private static bool IsSigns(List<Letter> ordered, Part part)
    {
        var drawsSomething = false;
        for (var i = part.Start; i < part.End; i++)
        {
            foreach (var c in ordered[i].Value)
            {
                if (char.IsLetterOrDigit(c)) return false;
                drawsSomething |= !char.IsWhiteSpace(c);
            }
        }
        return drawsSomething;
    }

    /// <summary>Whether a letter starts left of the one before it. Without that, <see cref="ShouldReadLeftToRight"/> says no.</summary>
    private static bool StepsBack(List<Letter> ordered, Part part)
    {
        var last = ordered[part.Start].StartX;
        for (var i = part.Start + 1; i < part.End; i++)
        {
            if (IsMark(ordered[i].Value)) continue;
            var x = ordered[i].StartX;
            if (x + 0.5 < last) return true;
            last = x;
        }
        return false;
    }

    /// <summary>The number of the line each letter stands on.</summary>
    private static int[] LinesByLetterBox(List<Letter> letters)
    {
        // Letters drawn one after the other mostly stand at the same height, so whole runs are sorted.
        var runs = new List<(double Centre, int Start, int End)>();
        for (int start = 0, end; start < letters.Count; start = end)
        {
            var centre = Centre(letters[start]);
            for (end = start + 1; end < letters.Count && Centre(letters[end]).Equals(centre);) end++;
            runs.Add((centre, start, end));
        }
        runs.Sort(static (a, b) =>
            b.Centre.CompareTo(a.Centre) is var order and not 0 ? order : a.Start.CompareTo(b.Start));

        var lineOf = new int[letters.Count];
        // The first letter of each line stands for it.
        var lines = new List<(double Centre, double Height)>();
        foreach (var (centre, start, end) in runs)
        {
            for (var index = start; index < end; index++)
            {
                var height = Math.Max(1, letters[index].GlyphRectangle.Height);
                // The lines come from the top down, so only the last few can be near enough.
                // The topmost of those takes the letter.
                var host = -1;
                for (var i = lines.Count - 1; i >= 0; i--)
                {
                    var distance = lines[i].Centre - centre;
                    if (distance > 0.5 * height)
                        break;
                    if (distance <= 0.5 * lines[i].Height)
                        host = i;
                }
                if (host < 0)
                {
                    host = lines.Count;
                    lines.Add((centre, height));
                }
                lineOf[index] = host;
            }
        }
        return lineOf;

        static double Centre(Letter letter) => (letter.GlyphRectangle.Bottom + letter.GlyphRectangle.Top) * 0.5;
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
