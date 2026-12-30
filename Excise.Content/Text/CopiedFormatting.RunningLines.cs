using System.Globalization;
using System.Text.RegularExpressions;
using Excise.Core.Content;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Text;

/// <summary>
/// Running headers, footers and page numbers (#2772), which a copy over several pages holds
/// only once (#2795). They stand before or after the text, never between two columns (#2791).
/// </summary>
internal static partial class CopiedFormatting
{
    /// <summary>The text between a page's running header and footer: baselines from Bottom up to Top.</summary>
    private readonly record struct Body(double Bottom, double Top)
    {
        public static readonly Body WholePage = new(double.NegativeInfinity, double.PositiveInfinity);

        public bool Holds(Line line) => !line.Upright || (line.Baseline > Bottom && line.Baseline < Top);
    }

    /// <summary>
    /// Moves the header or footer that stands between two columns of the selected text to the one that the
    /// selection starts or ends with. Without one, a selection on one page only passes over it, and it is left out.
    /// </summary>
    private static void TakeRunningLinesOutOfText(List<object> content, Body body, bool isOnlyPage)
    {
        var first = content.FindIndex(c => c is not Line { IsRunning: true });
        var last = content.FindLastIndex(c => c is not Line { IsRunning: true });
        if (first < 0) return;
        var inside = content.GetRange(first, last - first + 1).OfType<Line>().Where(l => l.IsRunning).ToList();
        if (inside.Count == 0) return;
        var (before, after) = (content.GetRange(0, first), content.GetRange(last + 1, content.Count - last - 1));
        var text = content.GetRange(first, last - first + 1).Where(c => c is not Line { IsRunning: true }).ToList();
        content.Clear();
        content.AddRange(before);
        if (!isOnlyPage || before.OfType<Line>().Any(IsHeader)) content.AddRange(inside.Where(IsHeader));
        content.AddRange(text);
        if (!isOnlyPage || after.OfType<Line>().Any(l => !IsHeader(l))) content.AddRange(inside.Where(l => !IsHeader(l)));
        content.AddRange(after);

        bool IsHeader(Line line) => line.Baseline >= body.Top;
    }

    /// <param name="Text">The words without spaces; a tab stands between those at the left and right of the page.</param>
    private sealed record EdgeLine(double Baseline, double Size, double Left, double Right, string Text);

    /// <param name="Top">The highest lines, from the top down.</param>
    /// <param name="Bottom">The lowest lines, from the bottom up.</param>
    private sealed record PageEdges(List<EdgeLine> Top, List<EdgeLine> Bottom, double TextSize, PdfRectangle Box);

    /// <summary>
    /// Finds running lines by comparing a page with the pages near it. Only lines that come back at the
    /// same place with the same words count, so text that merely looks like a header is never dropped.
    /// </summary>
    private sealed class RunningLines(IPdfPageContent anyPage)
    {
        private const int MaxLines = 3;

        private readonly Dictionary<int, PageEdges> _edges = [];
        private readonly List<(int Page, string Words)> _copied = [];

        /// <summary>
        /// Whether a header or footer says something that none before it did, such as the case and document
        /// number stamped on every page of a court filing (#2795). A page number alone says nothing.
        /// </summary>
        public bool IsNew(int pageNumber, string words)
        {
            words = string.Concat(words.Where(c => !char.IsWhiteSpace(c)));
            if (PageNumber().IsMatch(words) || !words.Any(char.IsLetter)
                || _copied.Exists(c => SameWords(c.Words, words, pageNumber - c.Page))) return false;
            _copied.Add((pageNumber, words));
            return true;
        }

        public Body BodyOf(int pageNumber)
        {
            var own = Edges(pageNumber)!;
            var (top, bottom) = (0, 0);
            // Left and right pages often have headers of their own, so the page after next counts too.
            foreach (var distance in new[] { 1, -1, 2, -2 })
            {
                if (Edges(pageNumber + distance) is not { } other) continue;
                top = Math.Max(top, Count(own, own.Top, other.Top, distance));
                bottom = Math.Max(bottom, Count(own, own.Bottom, other.Bottom, distance));
            }
            return new Body(
                bottom == 0 ? double.NegativeInfinity : own.Bottom[bottom - 1].Baseline + 0.5 * own.Bottom[bottom - 1].Size,
                top == 0 ? double.PositiveInfinity : own.Top[top - 1].Baseline - 0.5 * own.Top[top - 1].Size);
        }

        /// <summary>Null when there is no such page.</summary>
        private PageEdges? Edges(int pageNumber)
        {
            if (_edges.TryGetValue(pageNumber, out var known)) return known;
            if (anyPage.PageAt(pageNumber) is not { } page) return null;
            var letters = page.Letters.Where(l => IsUpright(l) && !string.IsNullOrWhiteSpace(l.Value)).ToList();
            var lines = TextSelectionEngine.GroupIntoLines(letters)
                .Select(line =>
                {
                    var ordered = line.OrderBy(l => l.StartX).ToList();
                    var boxes = ordered.Select(l => l.GlyphRectangle.Normalize()).ToList();
                    var size = Median(boxes.Select(b => b.Height));
                    var words = string.Concat(ordered.Select((l, i) => i > 0 && boxes[i].Left - boxes[i - 1].Right > 2.5 * size ? "\t" + l.Value : l.Value));
                    return new EdgeLine(Median(line.Select(l => l.StartY)), size, boxes.Min(b => b.Left), boxes.Max(b => b.Right), words);
                })
                .OrderByDescending(line => line.Baseline).ToList();
            return _edges[pageNumber] = new PageEdges(
                lines.Take(MaxLines + 1).ToList(), lines.AsEnumerable().Reverse().Take(MaxLines + 1).ToList(),
                letters.Count == 0 ? 0 : Median(letters.Select(l => l.GlyphRectangle.Normalize().Height)), page.CropBox.Normalize());
        }

        /// <summary>How many of a page's outermost lines run on to the page <paramref name="distance"/> further.</summary>
        private static int Count(PageEdges page, List<EdgeLine> own, List<EdgeLine> other, int distance)
        {
            var count = 0;
            while (count < Math.Min(MaxLines, Math.Min(own.Count, other.Count)) && InMargin(own[count]) && Same(own[count], other[count]))
                count++;
            // A gap sets them apart from the text. The first row of a table that goes on has none.
            while (count > 0 && (count == own.Count || Math.Abs(own[count - 1].Baseline - own[count].Baseline) < 1.6 * own[count - 1].Size))
                count--;
            return count;

            // Larger words are a title, such as one that two slides share. The government's printer sets
            // small pages on large paper, which puts their header a fifth of the way down.
            bool InMargin(EdgeLine line) => line.Size <= 1.3 * page.TextSize
                && Math.Min(page.Box.Top - line.Baseline, line.Baseline - page.Box.Bottom) < 0.25 * page.Box.Height;

            bool Same(EdgeLine a, EdgeLine b) => Math.Abs(a.Baseline - b.Baseline) < 1.5 && Math.Abs(a.Size - b.Size) < 0.5
                && (Math.Abs(a.Left - b.Left) < a.Size || Math.Abs(a.Right - b.Right) < a.Size)
                && SameWords(a.Text, b.Text, distance);
        }

        /// <summary>The same but for page numbers, which count on, and the section in a statute's header.</summary>
        private static bool SameWords(string text, string other, int distance)
        {
            if (RomanValue(text.ToLowerInvariant()) is { } roman) return RomanValue(other.ToLowerInvariant()) == roman + distance;
            text = SectionNumber().Replace(text, "§");
            other = SectionNumber().Replace(other, "§");
            if (Number().Replace(text, "#") != Number().Replace(other, "#")) return false;
            var numbers = Number().Matches(text).Zip(Number().Matches(other), (a, b) => (First: a.Value, Second: b.Value)).ToList();
            // A number alone on its line is a page number only if it counts.
            return numbers.All(n => n.First == n.Second || Counts(n.First, n.Second))
                && (text.Any(char.IsLetter) || numbers.Any(n => Counts(n.First, n.Second)));

            bool Counts(string first, string second) =>
                long.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out var a)
                && long.TryParse(second, NumberStyles.None, CultureInfo.InvariantCulture, out var b) && b == a + distance;
        }
    }

    // "12", "- xii -", "Page 3 of 10"
    [GeneratedRegex(@"^\W*(page|pg|p)?\W*([0-9]+|[ivxlc]+)\W*((of|/)\W*[0-9]+)?\W*$", RegexOptions.IgnoreCase)]
    private static partial Regex PageNumber();

    [GeneratedRegex("[0-9]+")]
    private static partial Regex Number();

    // "§ 512", or "52.249-2" alone at the left or right of the page.
    [GeneratedRegex(@"§+\s*[0-9]+[0-9A-Za-z.–-]*|(?<=^|\t)[0-9]+\.[0-9]+[–-][0-9]+(?=\t|$)")]
    private static partial Regex SectionNumber();

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        return sorted[sorted.Count / 2];
    }
}
