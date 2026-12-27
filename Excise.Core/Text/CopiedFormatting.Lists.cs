using System.Text.RegularExpressions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Text;

/// <summary>Lists in copied text (#2621), found by their markers: bullets, and numbers or letters that count on.</summary>
internal static partial class CopiedFormatting
{
    private enum Numbering { Bullet, Decimal, LowerLetter, UpperLetter, LowerRoman, UpperRoman }

    /// <param name="Marker">The bullet or number as copied, such as "•" or "3.".</param>
    /// <param name="Number">Its place in the numbering; 0 for a bullet.</param>
    /// <param name="TextStart">Where the item's own words start in the selected text.</param>
    private sealed record ListItem(Numbering Kind, string Marker, int Number, int TextStart, Style Style)
    {
        /// <summary>How deep the item is nested, from 0.</summary>
        public int Level { get; init; }

        /// <summary>The item belongs to another list than the item before it.</summary>
        public bool StartsList { get; init; }
    }

    private sealed record Candidate(Line Line, List<ListItem> Readings, double TextLeft);

    private const int MaxListLevel = 8; // RTF and Word have nine levels

    [GeneratedRegex(@"^(?<bullet>[•·‣◦⁃∙▪▫●○■□➢❖✓\uF000-\uF0FF])\s*(?=\S)|^(?<dash>[-–—*])\s+(?=\S)|^(?<o>o)\s+(?=\S)|^(?<number>\d{1,3}|[A-Za-z]|[ivxlc]{2,7}|[IVXLC]{2,7})\.\s+(?=\S)")]
    private static partial Regex Marker();

    /// <summary>
    /// Marks the lines that start a list item. A number, letter or dash counts only beside its
    /// neighbor at the same indent ("a." before "b."), because a wrapped line can start with one
    /// ("Smith / v. Jones"). Markers that a word processor's list would write differently, such as
    /// "(a)" and "1)", stay part of the text, so that copying never changes a clause number.
    /// </summary>
    private static void FindListItems(PdfPage page, List<Line> lines, string text, Letter?[] owners, Style[] styles)
    {
        var candidates = new List<Candidate>();
        foreach (var line in lines)
        {
            if (!line.Upright || line.IsMidWord || Marker().Match(text[line.Start..line.End]) is not { Success: true } match) continue;
            var textStart = line.Start + match.Length;
            if (owners[textStart] is not { } first) continue;
            var readings = Readings(match, textStart, styles[line.Start], styles[textStart]);
            if (readings.Count > 0) candidates.Add(new Candidate(line, readings, first.GlyphRectangle.Normalize().Left));
        }

        Candidate? previous = null;
        var indents = new List<double>();
        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            var item = candidate.Readings.FirstOrDefault(reading =>
                IsSolidBullet(reading) || Follows(Beside(i, -1), reading, -1) || Follows(Beside(i, 1), reading, 1));
            if (item == null) continue;
            // The top of the next column, or a list far to the right, is another list.
            var starts = previous == null || IsTopOfColumn(previous.Line, candidate.Line)
                || candidate.TextLeft - previous.TextLeft > 8 * candidate.Line.Size;
            if (starts) indents.Clear();
            while (indents.Count > 0 && candidate.TextLeft < indents[^1] - Tolerance(candidate)) indents.RemoveAt(indents.Count - 1);
            if (indents.Count == 0 || (candidate.TextLeft > indents[^1] + Tolerance(candidate) && indents.Count <= MaxListLevel))
                indents.Add(candidate.TextLeft);
            candidate.Line.Item = item with { Level = indents.Count - 1, StartsList = starts };
            previous = candidate;
        }

        MarkTaggedListItems(page, lines, text, owners, styles);

        // The nearest marker of the same kind at the same indent, in one direction.
        Candidate? Beside(int index, int step)
        {
            for (var i = index + step; i >= 0 && i < candidates.Count; i += step)
                if (Math.Abs(candidates[i].TextLeft - candidates[index].TextLeft) <= Tolerance(candidates[index])
                    && candidates[i].Readings.Any(a => candidates[index].Readings.Any(b => a.Kind == b.Kind)))
                    return candidates[i];
            return null;
        }

        static bool Follows(Candidate? neighbor, ListItem item, int step) => neighbor != null && neighbor.Readings.Any(other =>
            other.Kind == item.Kind && (item.Kind == Numbering.Bullet ? other.Marker == item.Marker : other.Number == item.Number + step));

        static double Tolerance(Candidate candidate) => 0.8 * candidate.Line.Size;

        static bool IsSolidBullet(ListItem item) => item.Kind == Numbering.Bullet && item.Marker is not ("-" or "–" or "—" or "*");
    }

    /// <summary>What a list item can start with on the page: a bullet, or a number or letter in any spelling.</summary>
    [GeneratedRegex(@"^(?:[-–—*•·‣◦⁃∙▪▫●○■□➢❖✓\uF000-\uF0FF]|\(?(?:\d+(?:\.\d+)*|[A-Za-z]|[ivxlc]+|[IVXLC]+)[.)]|\d+(?:\.\d+)*\s|o\s)")]
    private static partial Regex WrittenLabel();

    /// <summary>
    /// A tagged list item whose bullet was drawn as a shape still copies as a list (#2773). Only the
    /// line where the item starts gets a bullet, and only when the page has no label of its own there:
    /// a second line is the same item (#2861).
    /// </summary>
    private static void MarkTaggedListItems(PdfPage page, List<Line> lines, string text, Letter?[] owners, Style[] styles)
    {
        var tagged = FromTags(() => PdfStructTreeParser.ListItemsOn(page), []);
        if (tagged.Count == 0) return;

        // Where each item starts on the page, whatever part of it is selected.
        var starts = new Dictionary<PdfDictionary, (double X, double Y)>(ReferenceEqualityComparer.Instance);
        PdfDictionary? topItem = null;
        foreach (var letter in page.Letters)
        {
            if (letter.MarkedContentId is not { } id || string.IsNullOrWhiteSpace(letter.Value) || !tagged.TryGetValue(id, out var owner)) continue;
            starts.TryAdd(owner.Item, (letter.StartX, letter.StartY));
            topItem ??= owner.Item;
        }

        var isFirst = true;
        foreach (var line in lines)
        {
            if (line.Item == null && TextAfterUnreadableBullet(line, tagged) is { } after)
            {
                line.Item = new ListItem(Numbering.Bullet, "•", 0, after, styles[line.Start]) { Level = LevelOf(line), StartsList = isFirst };
                isFirst = false;
                continue;
            }
            if (line.Item != null || line.IsMidWord || line.Start >= line.End || owners[line.Start] is not { MarkedContentId: { } mcid } first
                || !tagged.TryGetValue(mcid, out var item) || item.IsLabel || item.StartsOnOtherPage
                || !starts.TryGetValue(item.Item, out var start) || start != (first.StartX, first.StartY)
                || WrittenLabel().IsMatch(text[line.Start..line.End])) continue;
            // Word tags the rest of an item on the next page as an item of a new list. Only a header is above it.
            const int header = 80;
            if (topItem == item.Item && char.IsLower(text[line.Start])
                && page.Letters.Count(l => l.StartY > first.StartY + line.Size && !string.IsNullOrWhiteSpace(l.Value)) <= header) continue;

            var marker = item.Number is { } number ? number.ToString(System.Globalization.CultureInfo.InvariantCulture) + "." : "•";
            line.Item = new ListItem(item.Number == null ? Numbering.Bullet : Numbering.Decimal, marker, item.Number ?? 0, line.Start, styles[line.Start])
            {
                Level = Math.Min(item.Level, MaxListLevel),
                StartsList = isFirst,
            };
            isFirst = false;
        }

        // A symbol font without a meaning for its bullet gives a control character.
        int? TextAfterUnreadableBullet(Line line, Dictionary<int, PdfStructTreeParser.TaggedListItem> items)
        {
            if (line.Start >= line.End || !char.IsControl(text[line.Start])
                || owners[line.Start]?.MarkedContentId is not { } id || !items.TryGetValue(id, out var item) || !item.IsLabel) return null;
            var at = line.Start + 1;
            while (at < line.End && char.IsWhiteSpace(text[at])) at++;
            return at < line.End ? at : null;
        }

        int LevelOf(Line line) => Math.Min(tagged[owners[line.Start]!.MarkedContentId!.Value].Level, MaxListLevel);
    }

    /// <summary>What a marker can mean; "i." is a letter in one list and a Roman number in another.</summary>
    private static List<ListItem> Readings(Match match, int textStart, Style style, Style textStyle)
    {
        var readings = new List<ListItem>();
        if (match.Groups["number"] is { Success: true, Value: var number })
        {
            if (char.IsDigit(number[0]))
            {
                // A list never writes "01."
                if (number[0] != '0') Add(Numbering.Decimal, int.Parse(number, System.Globalization.CultureInfo.InvariantCulture));
                return readings;
            }
            var upper = char.IsUpper(number[0]);
            if (number.Length == 1) Add(upper ? Numbering.UpperLetter : Numbering.LowerLetter, char.ToLowerInvariant(number[0]) - 'a' + 1);
            if (RomanValue(number.ToLowerInvariant()) is { } value) Add(upper ? Numbering.UpperRoman : Numbering.LowerRoman, value);
        }
        // Word's second-level bullet is the letter o in Courier New.
        else if (!match.Groups["o"].Success
                 || (style.Font is { } font && font.Name.StartsWith("Courier", StringComparison.Ordinal) && font.Name != textStyle.Font?.Name))
        {
            readings.Add(new ListItem(Numbering.Bullet, Bullet(match.Value[0]), 0, textStart, style));
        }
        return readings;

        void Add(Numbering kind, int value) => readings.Add(new ListItem(kind, number + ".", value, textStart, style));
    }

    /// <summary>Word draws bullets with symbol fonts, whose private codes mean nothing in another font.</summary>
    private static string Bullet(char c) => c switch
    {
        '\uF0A7' => "▪",
        '\uF06F' => "o",
        '\uF0D8' => "➢",
        '\uF0FC' => "✓",
        >= '\uF000' and <= '\uF0FF' => "•",
        _ => c.ToString(),
    };

    /// <summary>The value of a Roman number up to 399 in its usual spelling, or null.</summary>
    private static int? RomanValue(string roman)
    {
        ReadOnlySpan<(string Sign, int Value)> signs =
            [("c", 100), ("xc", 90), ("l", 50), ("xl", 40), ("x", 10), ("ix", 9), ("v", 5), ("iv", 4), ("i", 1)];
        var (at, total) = (0, 0);
        foreach (var (sign, value) in signs)
        {
            var most = value is 100 or 10 or 1 ? 3 : 1;
            for (var n = 0; n < most && string.CompareOrdinal(roman, at, sign, 0, sign.Length) == 0; n++)
            {
                at += sign.Length;
                total += value;
            }
        }
        return at == roman.Length && total > 0 && Canonical(total, signs) == roman ? total : null;

        static string Canonical(int number, ReadOnlySpan<(string Sign, int Value)> signs)
        {
            var result = "";
            foreach (var (sign, value) in signs)
                for (; number >= value; number -= value) result += sign;
            return result;
        }
    }
}
