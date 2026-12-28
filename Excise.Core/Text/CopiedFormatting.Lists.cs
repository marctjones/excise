using System.Globalization;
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

        new TaggedListItems(page, text, owners, styles).Mark(lines);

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
    private sealed class TaggedListItems
    {
        private readonly PdfPage _page;
        private readonly string _text;
        private readonly Letter?[] _owners;
        private readonly Style[] _styles;
        private readonly Dictionary<int, PdfStructTreeParser.TaggedListItem> _tagged;
        /// <summary>Where each item starts on the page, whatever part of it is selected.</summary>
        private readonly Dictionary<PdfDictionary, (double X, double Y)> _starts = new(ReferenceEqualityComparer.Instance);
        private readonly PdfDictionary? _topItem;

        public TaggedListItems(PdfPage page, string text, Letter?[] owners, Style[] styles)
        {
            (_page, _text, _owners, _styles) = (page, text, owners, styles);
            _tagged = FromTags(() => PdfStructTreeParser.ListItemsOn(page), []);
            if (_tagged.Count == 0) return;
            foreach (var letter in page.Letters)
            {
                if (string.IsNullOrWhiteSpace(letter.Value) || TagOf(letter) is not { } tag) continue;
                _starts.TryAdd(tag.Item, (letter.StartX, letter.StartY));
                _topItem ??= tag.Item;
            }
        }

        /// <summary>Marks the lines that start an item and have no marker yet.</summary>
        public void Mark(List<Line> lines)
        {
            if (_tagged.Count == 0) return;
            var isFirst = true;
            foreach (var line in lines)
            {
                if (line.Item != null || line.Start >= line.End || _owners[line.Start] is not { } first || TagOf(first) is not { } tag) continue;
                if ((WithUnreadableBullet(line, tag) ?? WithoutLabel(line, first, tag)) is not { } item) continue;
                line.Item = item with { Level = Math.Min(tag.Level, MaxListLevel), StartsList = isFirst };
                isFirst = false;
            }
        }

        private PdfStructTreeParser.TaggedListItem? TagOf(Letter letter) =>
            letter.MarkedContentId is { } id ? _tagged.GetValueOrDefault(id) : null;

        /// <summary>A symbol font without a meaning for its bullet gives a control character.</summary>
        private ListItem? WithUnreadableBullet(Line line, PdfStructTreeParser.TaggedListItem tag)
        {
            if (!tag.IsLabel || !char.IsControl(_text[line.Start])) return null;
            var words = line.Start + 1;
            while (words < line.End && char.IsWhiteSpace(_text[words])) words++;
            return words < line.End ? new ListItem(Numbering.Bullet, "•", 0, words, _styles[line.Start]) : null;
        }

        /// <summary>The page shows no bullet or number that could be copied, so the tags give it.</summary>
        private ListItem? WithoutLabel(Line line, Letter first, PdfStructTreeParser.TaggedListItem tag)
        {
            if (tag.IsLabel || line.IsMidWord || !StartsItem(first, tag) || WrittenLabel().IsMatch(_text[line.Start..line.End])
                || IsRestOfItemBefore(line, first, tag)) return null;
            return tag.Number is { } number
                ? new ListItem(Numbering.Decimal, number.ToString(CultureInfo.InvariantCulture) + ".", number, line.Start, _styles[line.Start])
                : new ListItem(Numbering.Bullet, "•", 0, line.Start, _styles[line.Start]);
        }

        private bool StartsItem(Letter first, PdfStructTreeParser.TaggedListItem tag) =>
            !tag.StartsOnOtherPage && _starts.TryGetValue(tag.Item, out var start) && start == (first.StartX, first.StartY);

        /// <summary>Word tags the rest of an item on the next page as an item of a new list. Only a header is above it.</summary>
        private bool IsRestOfItemBefore(Line line, Letter first, PdfStructTreeParser.TaggedListItem tag)
        {
            const int header = 80; // letters
            return _topItem == tag.Item && char.IsLower(_text[line.Start])
                && _page.Letters.Count(l => l.StartY > first.StartY + line.Size && !string.IsNullOrWhiteSpace(l.Value)) <= header;
        }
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
                if (number[0] != '0') Add(Numbering.Decimal, int.Parse(number, CultureInfo.InvariantCulture));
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
