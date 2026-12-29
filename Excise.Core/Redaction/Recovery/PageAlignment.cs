using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction.Recovery;

/// <summary>
/// Where a place on a page of one release is on the same page of another: a shift, and a change of size when one of them
/// was printed to fit another paper.
/// </summary>
internal readonly record struct PageAlignment(double ScaleX, double ShiftX, double ScaleY, double ShiftY)
{
    /// <summary>How far apart, in points, the same letter may be on the two pages.</summary>
    public const double Tolerance = 1.5;

    private const int FewestWords = 5;
    private const int MostWords = 300;
    private const double SmallestShareInPlace = 0.7;

    /// <summary>Words closer together than this say nothing exact about the size of the page.</summary>
    private const double ShortestDistance = 50;

    public (double X, double Y) Apply(double x, double y) => (x * ScaleX + ShiftX, y * ScaleY + ShiftY);

    public PdfRectangle Apply(PdfRectangle rect)
    {
        var (left, bottom) = Apply(rect.Left, rect.Bottom);
        var (right, top) = Apply(rect.Right, rect.Top);
        return new PdfRectangle(left, bottom, right, top).Normalize();
    }

    /// <summary>
    /// Works it out from the words that each page has exactly once. Null when they don't move together, which means that
    /// the pages are laid out differently.
    /// </summary>
    /// <param name="enoughWords">False when the pages have too few such words to tell.</param>
    public static PageAlignment? Find(IReadOnlyList<Word> from, IReadOnlyList<Word> to, out bool enoughWords)
    {
        var pairs = WordsOnBoth(from, to);
        enoughWords = pairs.Count >= FewestWords;
        if (!enoughWords) return null;

        foreach (var alignment in new[] { Shifted(pairs, 1, 1), Roughly(pairs) })
        {
            var inPlace = pairs.Count(pair =>
            {
                var (x, y) = alignment.Apply(pair.From.X, pair.From.Y);
                return Math.Abs(x - pair.To.X) <= Tolerance && Math.Abs(y - pair.To.Y) <= Tolerance;
            });
            if (inPlace >= pairs.Count * SmallestShareInPlace) return alignment;
        }
        return null;
    }

    /// <summary>Where the words that each page has exactly once begin on both.</summary>
    internal static List<((double X, double Y) From, (double X, double Y) To)> WordsOnBoth(
        IReadOnlyList<Word> from, IReadOnlyList<Word> to)
    {
        var target = Once(to);
        var pairs = Once(from)
            .Where(word => target.ContainsKey(word.Key))
            .Select(word => (From: word.Value, To: target[word.Key]))
            .ToList();
        return pairs.Count <= MostWords
            ? pairs
            : Enumerable.Range(0, MostWords).Select(i => pairs[i * pairs.Count / MostWords]).ToList();
    }

    /// <summary>The change of size and place that fits the middle one of the words, however many of the others it fits.</summary>
    internal static PageAlignment Roughly(List<((double X, double Y) From, (double X, double Y) To)> pairs) => Shifted(
        pairs,
        Scale(pairs.Select(pair => (pair.From.X, pair.To.X)).ToList()),
        Scale(pairs.Select(pair => (pair.From.Y, pair.To.Y)).ToList()));

    private static PageAlignment Shifted(
        List<((double X, double Y) From, (double X, double Y) To)> pairs, double scaleX, double scaleY) => new(
        scaleX, Median(pairs.Select(pair => pair.To.X - pair.From.X * scaleX).ToList()),
        scaleY, Median(pairs.Select(pair => pair.To.Y - pair.From.Y * scaleY).ToList()));

    private static Dictionary<string, (double X, double Y)> Once(IReadOnlyList<Word> words) =>
        words.Where(word => word.Text.Length >= 3)
            .GroupBy(word => word.Text, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => (group.First().Letters[0].StartX, group.First().Letters[0].StartY),
                StringComparer.Ordinal);

    private static double Scale(List<(double From, double To)> places)
    {
        var scales = new List<double>();
        for (var i = 0; i < places.Count; i++)
        {
            for (var j = i + 1; j < places.Count; j++)
            {
                var distance = places[j].From - places[i].From;
                if (Math.Abs(distance) >= ShortestDistance) scales.Add((places[j].To - places[i].To) / distance);
            }
        }
        var scale = scales.Count == 0 ? 1 : Median(scales);
        return scale > 0 ? scale : 1;
    }

    private static double Median(List<double> values)
    {
        values.Sort();
        return values[values.Count / 2];
    }
}
