using System.Globalization;
using System.Linq;
using AwesomeAssertions;
using Xunit;

namespace Excise.Core.Tests.Text;

/// <summary>Tables without tags, read from the lines and dots between their cells (#2621).</summary>
public class CopiedDrawnTablesTests
{
    [Fact]
    public void ATableOfWords_WithLinesAroundItsCells_IsATable()
    {
        var content = Box(72, 712, 432, 640) + Across(690, 72, 432) + Across(662, 72, 432) + Down(200, 712, 640)
            + Text((76, 698, "Component"), (204, 698, "Where it is used"),
                (76, 676, "Parser"), (204, 676, "In the desktop program and in the"), (204, 666, "command line"),
                (76, 648, "Renderer"), (204, 648, "In the viewer"));

        var (html, _, text) = CopiedFormattingTests.Copy(content);

        text.Should().Be("Component\tWhere it is used\nParser\tIn the desktop program and in the command line\nRenderer\tIn the viewer");
        html.Should().Contain("<table");
    }

    [Fact]
    public void AMissingLine_JoinsTheCellsOnBothSides()
    {
        // "Half" stands over Q1 and Q2, "Item" beside both rows of headings.
        var content = Box(72, 712, 372, 640) + Across(694, 172, 372) + Across(676, 72, 372) + Across(658, 72, 372)
            + Down(172, 712, 640) + Down(272, 694, 640)
            + Text((76, 698, "Item"), (176, 698, "Half"), (176, 680, "Q1"), (276, 680, "Q2"),
                (76, 662, "Books"), (176, 662, "12"), (276, 662, "15"), (76, 644, "Films"), (176, 644, "8"), (276, 644, "9"));

        var (html, _, text) = CopiedFormattingTests.Copy(content);

        html.Should().Contain("colspan=\"2\"").And.Contain("rowspan=\"2\"");
        text.Should().EndWith("Books\t12\t15\nFilms\t8\t9");
    }

    [Fact]
    public void ATableWithoutLinesBetweenItsRows_HasARowForEachEntry_AndNoDots()
    {
        // As federal regulations print them: lines at the top, under the headings, at the foot and between the columns.
        var content = Across(712, 72, 420) + Across(694, 72, 420) + Across(620, 72, 420) + Down(190, 712, 620) + Down(330, 712, 620)
            + Text((76, 698, "Section"), (194, 698, "Statute"), (334, 698, "Penalty"),
                (76, 680, "136l(a)(1) ..............."), (194, 680, "TOXIC SUBSTANCES CON-"), (334, 680, "$23,494"),
                (202, 668, "TROL ACT."),
                (76, 656, "136l(a)(2) ..............."), (194, 656, "CLEAN AIR ACT ............"), (334, 656, "3,446"),
                (76, 644, "2615(a) .................."), (194, 644, "CLEAN WATER ACT .."), (334, 644, "46,989"));

        CopiedFormattingTests.Copy(content).Text.Should().Be(
            "Section\tStatute\tPenalty\n136l(a)(1)\tTOXIC SUBSTANCES CONTROL ACT.\t$23,494\n"
            + "136l(a)(2)\tCLEAN AIR ACT\t3,446\n2615(a)\tCLEAN WATER ACT\t46,989");
    }

    [Fact]
    public void DotsThatLeadToText_MakeATable_WithoutLines()
    {
        // The tax tables of the US Code. The second column used to be copied after the first.
        var content = Text((72, 700, "If taxable income is:"), (260, 700, "The tax is:"),
            (80, 686, "Not over $36,900"), (176, 686, ".................."), (260, 686, "15% of taxable income."),
            (80, 672, "Over $36,900 but not"), (260, 672, "$5,535, plus 28% of the"),
            (90, 658, "over $89,150."), (270, 658, "excess over $36,900."),
            (80, 644, "Over $89,150"), (159, 644, "........................"), (260, 644, "$20,165, plus 31% of the"),
            (270, 630, "excess over $89,150."));

        CopiedFormattingTests.Copy(content).Text.Should().Be(
            "If taxable income is:\tThe tax is:\nNot over $36,900\t15% of taxable income.\n"
            + "Over $36,900 but not over $89,150.\t$5,535, plus 28% of the excess over $36,900.\n"
            + "Over $89,150\t$20,165, plus 31% of the excess over $89,150.");
    }

    [Fact]
    public void DotsThatLeadToPageNumbers_MakeNoTable() =>
        CopiedFormattingTests.Copy(Text((72, 700, "Purpose ......................"), (240, 700, "1"),
                (72, 686, "Hearings ....................."), (240, 686, "3"),
                (72, 672, "Votes ............................"), (240, 672, "4")))
            .Html.Should().NotContain("<table");

    [Fact]
    public void ALineBetweenTwoColumnsOfText_MakesNoTable()
    {
        const string words = "The parties agree that this notice";
        var content = Across(712, 72, 540) + Across(500, 72, 540) + Down(306, 712, 500)
            + Text(Enumerable.Range(0, 14).SelectMany(i => new[] { (76, 698 - 14 * i, words), (312, 698 - 14 * i, words) }).ToArray());

        CopiedFormattingTests.Copy(content).Html.Should().NotContain("<table");
    }

    [Fact]
    public void FiguresWithoutALineBetweenThem_AreNotPutInOneCell()
    {
        var content = Across(712, 72, 372) + Across(694, 72, 372) + Across(630, 72, 372) + Down(172, 712, 630)
            + Text(Enumerable.Range(1, 4).SelectMany(row => new[]
                { (76, 694 - 14 * row, $"Row {row}"), (190, 694 - 14 * row, $"{row}1"), (250, 694 - 14 * row, $"{row}2"), (310, 694 - 14 * row, $"{row}3") }).ToArray());

        CopiedFormattingTests.Copy(content).Text.Should().Contain("Row 2\t21\t22\t23\n");
    }

    [Fact]
    public void LinesAboveAndBelow_AreEnough_WhenTheColumnsStandApart()
    {
        // As in the Federal Register, with a heading over two columns.
        var content = Across(712, 72, 470) + Across(680, 72, 470) + Across(630, 72, 470)
            + Text((76, 700, "Rule"), (280, 700, "Costs of the first years"), (76, 686, "Section"), (260, 686, "2023"), (380, 686, "2024"),
                (76, 668, "Records that owners"), (260, 668, "1,643"), (380, 668, "1,536"), (84, 656, "must keep"),
                (76, 640, "Notices"), (260, 640, "106"), (380, 640, "98"));

        CopiedFormattingTests.Copy(content).Text.Should().EndWith(
            "\t2023\t2024\nRecords that owners must keep\t1,643\t1,536\nNotices\t106\t98");
    }

    [Fact]
    public void ALineOverTheSums_DoesNotJoinTheRowsBesideIt()
    {
        var content = Across(712, 72, 372) + Across(694, 72, 372) + Across(654, 222, 372) + Across(630, 72, 372) + Down(222, 712, 630)
            + Text((76, 698, "Year"), (226, 698, "Saved"), (76, 680, "2023 ............"), (226, 680, "$577"),
                (76, 666, "2024 ............"), (226, 666, "1,066"), (76, 640, "Total ............"), (226, 640, "1,643"));

        CopiedFormattingTests.Copy(content).Text.Should().Be("Year\tSaved\n2023\t$577\n2024\t1,066\nTotal\t1,643");
    }

    [Fact]
    public void TurnedText_IsNoTable()
    {
        var turned = string.Concat(Enumerable.Range(0, 4).Select(i => $"BT /F1 10 Tf -1 0 0 -1 300 {650 + 14 * i} Tm (one) Tj -1 0 0 -1 200 {650 + 14 * i} Tm (two) Tj ET "));

        CopiedFormattingTests.Copy(Across(712, 72, 372) + Across(694, 72, 372) + Across(630, 72, 372) + Down(222, 712, 630) + turned)
            .Html.Should().NotContain("<table");
    }

    private static string Text(params (int X, int Y, string Text)[] pieces) =>
        "BT /F1 10 Tf " + string.Concat(pieces.Select(p =>
            string.Create(CultureInfo.InvariantCulture, $"1 0 0 1 {p.X} {p.Y} Tm ({p.Text.Replace("(", "\\(").Replace(")", "\\)")}) Tj "))) + "ET ";

    private static string Across(int y, int from, int to) => $"{from} {y} m {to} {y} l S ";

    // Drawn as a thin box, as Word does.
    private static string Down(int x, int top, int bottom) => $"{x} {bottom} 0.5 {top - bottom} re f ";

    private static string Box(int left, int top, int right, int bottom) => $"{left} {bottom} {right - left} {top - bottom} re S ";
}
