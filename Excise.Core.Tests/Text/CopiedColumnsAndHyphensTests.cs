using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;
using Xunit;

namespace Excise.Core.Tests.Text;

/// <summary>
/// Copying from pages set in narrow columns (#2619) and across broken words (#2620). The layout is
/// laid out letter by letter here, so the right answer is known without asking another reader.
/// </summary>
public sealed class CopiedColumnsAndHyphensTests
{
    private const double GlyphWidth = 5, GlyphHeight = 9, Leading = 11;

    private static readonly string[] Left =
    [
        "the custodial parent is the one", "with whom the child lived for the", "greater number of nights in a year",
        "and the other parent is called the", "parent without custody for the tax", "year in question unless a decree or",
        "agreement says otherwise in words", "that both of them signed that year",
    ];

    private static readonly string[] Right =
    [
        "you must include a copy of a page", "from the decree with your return if", "the other parent claims the child",
        "and keep the signed original with", "your own records for three years in", "case the office asks to see it then",
        "or sends a letter about the return", "that you and they filed that spring",
    ];

    private static void Put(List<Letter> page, string text, double x, double bottom)
    {
        foreach (var c in text)
        {
            if (c != ' ')
                page.Add(new Letter(c.ToString(), new PdfRectangle(x, bottom, x + GlyphWidth, bottom + GlyphHeight),
                    GlyphHeight, "F", x, bottom, GlyphWidth, c));
            x += GlyphWidth;
        }
    }

    /// <summary>Two columns 12 points apart, less than three letters, under a header with a gap of its own.</summary>
    private static List<Letter> TwoColumnPage()
    {
        var page = new List<Letter>();
        Put(page, "page 20 of 126", 40, 780);
        Put(page, "instructions source file name", 180, 780);
        var rightX = 40 + Left.Max(l => l.Length) * GlyphWidth + 12;
        for (var i = 0; i < Left.Length; i++)
        {
            Put(page, Left[i], 40, 700 - i * Leading);
            Put(page, Right[i], rightX, 700 - i * Leading); // on the same baselines, as in the IRS booklet
        }
        return page;
    }

    private static string Copy(List<Letter> page, Letter from, Letter to)
    {
        var reading = TextSelectionEngine.SortReadingOrder(page);
        return TextSelectionEngine.BuildSelection(
            reading, page, from, to, TextSelectionEngine.EstimateColumnGap(reading)).Text;
    }

    [Fact]
    public void Drag_DownOneNarrowColumn_LeavesTheColumnBesideItOut()
    {
        var page = TwoColumnPage();
        var first = page.First(l => l.StartY == 700 && l.StartX == 40);
        var last = page.Last(l => l.StartY == 700 - 7 * Leading && l.StartX < 40 + Left[7].Length * GlyphWidth);

        Copy(page, first, last).Should().Be(string.Join("\n", Left));
    }

    [Fact]
    public void NarrowGapTable_StillCopiesRowByRow()
    {
        var page = new List<Letter>();
        for (var i = 0; i < 9; i++)
        {
            Put(page, $"row{i}", 40, 700 - i * Leading);
            Put(page, $"{i}00", 40 + 4 * GlyphWidth + 12, 700 - i * Leading);
        }
        var reading = TextSelectionEngine.SortReadingOrder(page);

        Copy(page, reading[0], reading[^1]).Should()
            .Be(string.Join("\n", Enumerable.Range(0, 9).Select(i => $"row{i} {i}00")));
    }

    [Theory]
    // Both halves are words elsewhere on the page.
    [InlineData("the attorney-", "client privilege", "an attorney owes a client care", "the attorney-client privilege")]
    // The page prints the compound inside a line.
    [InlineData("a follow-", "up letter", "each follow-up counts", "a follow-up letter")]
    // Compounds known by their first half.
    [InlineData("in self-", "defense only", "nothing else here", "in self-defense only")]
    [InlineData("his mother-in-", "law said", "nothing else here", "his mother-in-law said")]
    // Typesetter's hyphens.
    [InlineData("more infor-", "mation here", "nothing else here", "more information here")]
    [InlineData("it was self-", "ish of them", "nothing else here", "it was selfish of them")]
    [InlineData("done with-", "stand it", "they stand with us", "done withstand it")]
    [InlineData("the news-", "paper said", "a newspaper of news on paper", "the newspaper said")]
    public void WordBrokenAtLineEnd_KeepsOnlyACompoundsHyphen(
        string firstLine, string secondLine, string elsewhere, string expected)
    {
        var page = new List<Letter>();
        Put(page, firstLine, 40, 700);
        Put(page, secondLine, 40, 700 - Leading);
        Put(page, elsewhere, 40, 600);

        Copy(page, page[0], page.Last(l => l.StartY == 700 - Leading)).Should().Be(expected);
    }
}
