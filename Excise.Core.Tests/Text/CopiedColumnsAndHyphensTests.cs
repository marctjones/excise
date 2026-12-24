using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;
using Xunit;

namespace Excise.Core.Tests.Text;

/// <summary>
/// Copying from pages set in narrow columns (#2619, lists #2675) and across broken words (#2620). The layout is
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

    /// <summary>The copied lines, without the indent a list right of the first line gets.</summary>
    private static IEnumerable<string> CopyAllLines(List<Letter> page)
    {
        var reading = TextSelectionEngine.SortReadingOrder(page);
        return Copy(page, reading[0], reading[^1]).Split('\n').Select(line => line.TrimStart());
    }

    /// <summary>Page 1 of IRS Publication 509: a title and a boxed list beside a tall column that ends in a list.</summary>
    [Fact]
    public void ShortListBesideATallColumn_CopiesWithoutTheColumn()
    {
        var page = new List<Letter>();
        string[] list = ["get forms and other information at", "• irs.gov in english for all forms", "• irs.gov in spanish for all forms", "• irs.gov in chinese for all forms"];
        string[] column = [.. Left, .. Right, "dates for", "• filing tax forms", "• paying taxes and", "• other actions the", "  law requires"];
        Put(page, "tax calendars for use in year 2026", 40, 700); // reaches the gutter, as the real title does
        for (var i = 0; i < column.Length; i++)
            Put(page, column[i], 222, 700 - i * Leading);
        for (var i = 0; i < list.Length; i++)
            Put(page, list[i], 40, 700 - (17 + i) * Leading); // beside the column's own list
        Put(page, "publication 509 catalog 15013x", 150, 400);

        var first = page.First(l => l.Value == "•" && l.StartX == 40);
        var last = page.Last(l => l.StartY == 700 - 20 * Leading && l.StartX < 215);
        Copy(page, first, last).Should().Be(string.Join("\n", list[1..]));

        // From well above the list to the end of the column.
        var rest = page.Where(l => l.StartX >= 222 && l.StartY <= 700 - 9 * Leading && l.StartY > 400).ToList();
        Copy(page, rest[0], rest[^1]).Should().Be(string.Join("\n", column[9..].Select(line => line.Trim())));
    }

    [Fact]
    public void TwoShortListsSideBySide_CopyOneAfterTheOther()
    {
        var page = new List<Letter>();
        string[] left = ["• english", "• spanish", "• chinese"], right = ["• korean", "• russian", "• vietnamese"];
        for (var i = 0; i < left.Length; i++)
        {
            Put(page, left[i], 40, 700 - i * Leading);
            Put(page, right[i], 97, 700 - i * Leading);
        }

        CopyAllLines(page).Should().Equal(left.Concat(right));
    }

    /// <summary>The space after a bullet is as wide as the gutter here, and most lines start after it.</summary>
    [Fact]
    public void ListOfLongItemsBesideAColumn_KeepsItsBullets()
    {
        var page = new List<Letter>();
        for (var i = 0; i < Left.Length; i++)
        {
            Put(page, Left[i], 40, 700 - i * Leading);
            if (i % 4 == 0) Put(page, "•", 227, 700 - i * Leading);
            Put(page, Right[i], 245, 700 - i * Leading);
        }

        CopyAllLines(page).Should().Equal(
            Left.Concat(Right.Select((line, i) => i % 4 == 0 ? $"• {line}" : line)));
    }

    /// <summary>Table 1 on page 2 of the same publication.</summary>
    [Fact]
    public void TableWithBulletedCells_StillCopiesRowByRow()
    {
        var page = new List<Letter>();
        string[] labels = ["an employer", "", "", "a farmer", "", "an individual", "a payer of excise taxes"];
        string[] cells =
        [
            "• pub 15 employers tax guide", "• pub 15a supplemental guide", "• pub 926 household guide",
            "• pub 15 employers tax guide", "• pub 225 farmers tax guide", "• pub 505 withholding", "• pub 510 excise taxes",
        ];
        // Wider than the table, as the page is: a table as wide as its page has always been split.
        var heading = string.Concat(Enumerable.Repeat("useful publications ", 5)).TrimEnd();
        Put(page, heading, 40, 740);
        for (var i = 0; i < cells.Length; i++)
        {
            Put(page, labels[i], 40, 700 - i * Leading);
            Put(page, cells[i], 40 + 23 * GlyphWidth + 12, 700 - i * Leading);
        }

        CopyAllLines(page).Where(line => line.Length > 0 && line != heading).Should().Equal(labels.Zip(cells, (label, cell) => $"{label} {cell}".TrimStart()));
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
