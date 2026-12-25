using Excise.Core.Graphics;

namespace Excise.Core.Text;

/// <summary>
/// The numbers printed beside every line of a bill or a court paper (#2793). They count lines of the page
/// and are no part of its sentences, so copied paragraphs leave them out. The selected text, search and
/// redaction keep them.
/// </summary>
internal static class LineNumbers
{
    /// <summary>Lines in a row that count on by one.</summary>
    private const int MinimumLines = 8;

    private readonly record struct Numbered(int Number, List<Letter> Digits, Letter? Next, double Right, double Size);

    /// <summary>Where the digits of the page's line numbers start; none when it has no such margin.</summary>
    public static HashSet<(double X, double Y)> Find(IReadOnlyList<Letter> letters)
    {
        var result = new HashSet<(double, double)>();
        var numbered = TextSelectionEngine.GroupIntoLines(letters.Where(l => !string.IsNullOrWhiteSpace(l.Value) && !TextSelectionEngine.IsTurned(l)).ToList(), byDrawnSize: true)
            .Select(line => line.OrderBy(l => l.GlyphRectangle.Left).ToList())
            .OrderByDescending(line => line[0].StartY)
            .Select(Read).OfType<Numbered>().ToList();
        if (numbered.Count < MinimumLines) return result;
        var right = numbered.Select(n => n.Right).Order().ElementAt(numbered.Count / 2);

        // The numbers end at the same place and count on. Other lines, such as a footer, may stand between them.
        foreach (var column in Runs(numbered.Where(n => Math.Abs(n.Right - right) < 0.3 * n.Size)))
        {
            // Rows of a table and items of a list count too. Only running text goes on in lower case.
            var goesOn = column.Count(n => n.Next is { } next && next.Value.Length > 0 && char.IsLower(next.Value[0]));
            if (column.Count >= MinimumLines && goesOn * 4 >= column.Count)
                result.UnionWith(column.SelectMany(n => n.Digits).Select(l => (l.StartX, l.StartY)));
        }
        return result;
    }

    private static IEnumerable<List<Numbered>> Runs(IEnumerable<Numbered> column)
    {
        var run = new List<Numbered>();
        foreach (var line in column)
        {
            if (run.Count > 0 && line.Number != run[^1].Number + 1)
            {
                yield return run;
                run = [];
            }
            run.Add(line);
        }
        if (run.Count > 0) yield return run;
    }

    private static Numbered? Read(List<Letter> line)
    {
        // A word space or more stands between the number and the text, which can start with a number too.
        var size = TextSelectionEngine.EmSize(line[0]);
        var digits = line.TakeWhile((l, i) => l.Value.Length == 1 && char.IsAsciiDigit(l.Value[0])
            && (i == 0 || l.GlyphRectangle.Left - line[i - 1].GlyphRectangle.Right < 0.15 * size)).ToList();
        var next = line.Count > digits.Count ? line[digits.Count] : null;
        if (digits.Count is 0 or > 2) return null;
        var right = digits[^1].GlyphRectangle.Right;
        if (next != null && next.GlyphRectangle.Left - right < 0.15 * size) return null;
        return new Numbered(digits.Aggregate(0, (n, l) => 10 * n + (l.Value[0] - '0')), digits, next, right, size);
    }
}
