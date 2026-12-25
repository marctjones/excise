using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Tests.Redaction;
using Excise.Core.Text;
using Xunit;

namespace Excise.Core.Tests.Text;

/// <summary>A copied paragraph is one paragraph, and lines that really end stay apart (#2771, #2772, #2786).</summary>
public class CopiedParagraphsTests
{
    // Helvetica 12 with the margin at about x = 400.
    private const string One = "The tenant keeps the garden in order and asks the landlord";
    private const string Two = "before cutting down a tree. The landlord answers in writing";
    private const string Three = "within ten days.";

    [Fact]
    public void ANarrowColumnUnderAWideLine_IsJoined() =>
        Copy(Page(
            (72, 700, "This notice sums up what the owners of the building agreed on at their yearly meeting in"),
            (72, 686, "October."),
            (72, 665, One), (72, 651, Two), (72, 637, Three)))
            .Should().Be("This notice sums up what the owners of the building agreed on at their yearly meeting in October.\n"
                         + $"{One} {Two} {Three}");

    [Fact]
    public void AnAddressBesideParagraphs_KeepsItsLines() =>
        Copy(Page((72, 700, One), (72, 686, Two), (72, 672, Three),
            (72, 651, "Harbor Lane Consulting LLC"), (72, 637, "210 Harbor Lane, Suite 4"), (72, 623, "Portland, Maine 04101"),
            (72, 602, One), (72, 588, Two), (72, 574, Three)))
            .Should().Be($"{One} {Two} {Three}\nHarbor Lane Consulting LLC\n210 Harbor Lane, Suite 4\nPortland, Maine 04101\n{One} {Two} {Three}");

    [Fact]
    public void PartiesSideBySide_KeepTheirLines() =>
        Copy(Page((72, 700, "MILLBROOK COUNTY"), (300, 700, "HARBOR LANE LLC"), (72, 686, "Department of Works"), (300, 686, "a Maine company")))
            .Should().Contain("LLC\nDepartment");

    [Fact]
    public void AFirstLineSetIn_StartsAParagraph() =>
        Copy(Page((96, 700, "The tenant keeps the garden in order and asks the lord"), (72, 686, Two),
            (96, 672, "The tenant pays the rent on the first day of the month"), (72, 658, Two)))
            .Should().Be($"The tenant keeps the garden in order and asks the lord {Two}\nThe tenant pays the rent on the first day of the month {Two}");

    [Fact]
    public void AWideLineSpacing_IsNoGap() =>
        Copy(Page((72, 700, One), (72, 672, Two), (72, 644, Three))).Should().Be($"{One} {Two} {Three}");

    [Fact]
    public void AClause_StartsAParagraph_ButAReferenceToOneDoesNot() =>
        Copy(Page(
            (84, 700, "(1) The limitation applies to a service provider in a case in which\\227"),
            (72, 686, "(A) the material is made available online by someone other than"),
            (72, 672, "the service provider, and if the conditions set forth in paragraph"),
            (72, 658, "(2) are met.")))
            .Should().Be("(1) The limitation applies to a service provider in a case in which—\n"
                         + "(A) the material is made available online by someone other than the service provider, and if the conditions set forth in paragraph (2) are met.");

    [Fact]
    public void AParagraphOverThePageEnd_IsWhole_WithoutHeaderAndFooter()
    {
        var pdf = ReviewedTermRedactionTests.Pages(null,
            Page((72, 750, "Lease of the mill"), (72, 700, One), (72, 120, One), (72, 106, Two), (72, 40, "Page 1 of 2")),
            Page((72, 750, "Lease of the mill"), (72, 700, "to the tenant and to the bank."), (72, 670, "Signed in May."), (72, 40, "Page 2 of 2")));

        Copy(pdf).Should().Be($"{One}\n\n{One} {Two} to the tenant and to the bank.\nSigned in May.");
        Copy(pdf, 1).Should().Contain("Lease of the mill").And.Contain("Page 1 of 2", "one page is copied as it is");
    }

    [Fact]
    public void FootnotesAtThePageEnd_ComeAfterTheParagraphThatGoesOn() =>
        Copy(ReviewedTermRedactionTests.Pages(null,
            Page((72, 120, One), (72, 106, Two)).Replace("ET", "/F1 9 Tf 1 0 0 1 72 60 Tm (1 The rent was set in 2024.) Tj ET", StringComparison.Ordinal),
            Page((72, 700, "to the tenant and to the bank."))))
            .Should().Be($"{One} {Two} to the tenant and to the bank.\n1 The rent was set in 2024.");

    [Theory]
    [InlineData("Item    Amount", "Item    Amount", 686)] // the first row of a table that goes on
    [InlineData("Lease of the mill", "Lease of the barn", 650)] // other words
    [InlineData("Total 1,200", "Total 1,350", 650)] // no page number
    public void ALineThatOnlyLooksLikeAHeader_IsCopied(string first, string second, int next)
    {
        var text = Copy(ReviewedTermRedactionTests.Pages(null,
            Page((72, 700, first), (72, next, "Rent.")), Page((72, 700, second), (72, next, "Heating."))));

        Regex.Replace(text, @"\s+", " ").Should().Contain(Regex.Replace(first, @"\s+", " ")).And.Contain(Regex.Replace(second, @"\s+", " "));
    }

    [Fact]
    public void ANumberInCapitals_KeepsItsHyphen() =>
        Copy(Page((72, 700, "THE TENANT PAYS THE RENT WITHIN TWENTY-"), (72, 686, "FOUR DAYS."))).Should().Contain("TWENTY-FOUR DAYS.");

    [Theory]
    [InlineData("a letter of acknow\\255", "ledgment", "acknowledgment")]
    [InlineData("the REGU\\255", "LATION", "REGULATION")] // capitals too
    [InlineData("the attor\\255", "ney and the attorney\\255client privilege", "attorney and the")] // a font that has no other hyphen
    public void ASoftHyphenAtALineEnd_IsGone(string end, string next, string expected) =>
        Copy(Page((72, 700, $"The tenant keeps the garden in order, sends {end}"), (72, 686, $"{next} and asks the landlord before cutting down a tree."), (72, 672, Two)))
            .Should().Contain(expected);

    [Fact]
    public void ASoftHyphenInACompound_StaysWhereTheFontHasNoOther() =>
        Copy(Page((72, 700, "The attorney\\255client privilege covers what the attorney\\255"), (72, 686, "client privilege covered before, and the landlord knows it.")))
            .Should().Contain("what the attorney\u00ADclient privilege");

    [Theory]
    [InlineData("the tenant a non-", "exclusive right to use the garden", "a non-exclusive right")] // no other word is broken
    [InlineData("the tenant a non-", "exclusive and non-transferable right", "a non-exclusive and")]
    [InlineData("the tenant a non-", "exclusive right, or a nonexclusive lease", "a nonexclusive right")]
    [InlineData("the tenant a non-", "exclusive right to use the gar-\nden", "a nonexclusive right")] // the typesetter breaks words
    [InlineData("the lease within twenty-", "four days of the notice", "within twenty-four days")]
    public void AHyphenThatBelongsToTheWord_Stays(string end, string next, string expected)
    {
        var rows = next.Split('\n');
        var lines = new List<(int, int, string)> { (72, 700, $"The landlord of the mill gives {end}"), (72, 686, rows[0]), (72, 672, rows.Length > 1 ? rows[1] : "and the mill.") };
        Copy(Page([.. lines])).ReplaceLineEndings(" ").Should().Contain(expected);
    }

    [Fact]
    public void AHeaderBetweenTwoColumns_IsNotInTheirParagraph()
    {
        var pdf = ReviewedTermRedactionTests.Pages(null, TwoColumns("52.249-2", 8), TwoColumns("52.249-6", 9), TwoColumns("52.250-1", 10));
        using var document = PdfDocument.Open(pdf);
        var page = document.GetPage(2);
        var whole = Copy(pdf, 2);

        whole.Should().StartWith("52.249-6\nRules on leases (2023 Edition)\n\nThe tenant");
        whole.Should().Contain("and keeps the garden in the order that the lord asks for");
        whole.Should().EndWith("9");

        // From inside the first column to inside the second: the header is only passed over.
        var reading = TextSelectionEngine.SortReadingOrder(page.Letters, ReadingOrderStrategy.ColumnAware);
        var selection = TextSelectionEngine.BuildSelection(reading, page.Letters,
            reading.First(l => l.StartY == 600 && l.StartX < 200), reading.Last(l => l.StartY == 572 && l.StartX > 300),
            TextSelectionEngine.EstimateColumnGap(reading));
        selection.Text.Should().Contain("Edition", "the selected text itself is unchanged");
        CopiedFormatting.Build([new CopiedPart(page, selection.Text, selection.TextLetters)], readLayout: true).Text
            .Should().NotContain("Edition").And.Contain("and keeps the garden in the order that the lord asks for");

        static string TwoColumns(string section, int number)
        {
            var lines = new List<(int, int, string)> { (60, 640, section), (330, 640, "Rules on leases \\(2023 Edition\\)") };
            for (var i = 0; i < 10; i++)
            {
                lines.Add((60, 614 - 14 * i, i == 0 ? "The tenant of the mill pays the rent now" : "and keeps the garden in the order that"));
                lines.Add((330, 614 - 14 * i, i == 9 ? "of the mill." : "the lord asks for in his letter to them and"));
            }
            lines.Add((300, 40, number.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            return Page([.. lines]);
        }
    }

    [Fact]
    public void NoWordIsAddedLostOrChanged()
    {
        var pdf = ReviewedTermRedactionTests.Pages(null,
            Page((72, 700, "1. Rent."), (90, 686, One), (90, 672, Two), (72, 650, "2. Garden. The attor-"), (72, 636, "ney of the county signs."),
                (72, 610, "Item"), (300, 610, "Amount"), (72, 596, "Heating"), (300, 596, "1,200"), (72, 106, One), (72, 92, "before cutting down a tree. The tenant answers the land-")),
            Page((72, 700, "lord answers."), (72, 680, "THE TENANT KEEPS THE PAPERS OF THE LANDLORD CONFIDEN-"), (72, 666, "TIAL AND RETURNS THEM"), (72, 630, "Rent"), (320, 630, One), (320, 616, Three)));
        using var document = PdfDocument.Open(pdf);
        var parts = Parts(document, 1, 2);
        var (html, _, text) = CopiedFormatting.Build(parts, readLayout: true);

        text.Should().Contain("answers the landlord answers.").And.Contain("CONFIDENTIAL AND RETURNS");
        Letters(text).Should().Be(Letters(string.Concat(parts.Select(part => part.Text))));
        // The numbers of a list are not in the text of the HTML.
        Letters(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]*>", ""))).Should().Be(Letters(Regex.Replace(text, @"(?m)^\d\. ", "")));

        static string Letters(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c) && c != '-'));
    }

    private static string Page(params (int X, int Y, string Text)[] lines) =>
        "BT /F1 12 Tf " + string.Concat(lines.Select(l =>
            $"1 0 0 1 {l.X} {l.Y} Tm ({(l.Text.StartsWith('(') ? Regex.Replace(l.Text, @"[()]", @"\$0") : l.Text)}) Tj ")) + "ET";

    private static string Copy(string content) => Copy(ReviewedTermRedactionTests.Pages(null, content));

    /// <summary>Copies all pages, or only <paramref name="only"/>, as plain text.</summary>
    private static string Copy(byte[] pdf, int? only = null)
    {
        using var document = PdfDocument.Open(pdf);
        return CopiedFormatting.Build(Parts(document, only ?? 1, only ?? document.PageCount), readLayout: true).Text;
    }

    private static List<CopiedPart> Parts(PdfDocument document, int first, int last)
    {
        var parts = new List<CopiedPart>();
        for (var number = first; number <= last; number++)
        {
            var page = document.GetPage(number);
            var reading = TextSelectionEngine.SortReadingOrder(page.Letters, ReadingOrderStrategy.ColumnAware);
            var selection = TextSelectionEngine.BuildSelection(
                reading, page.Letters, reading[0], reading[^1], TextSelectionEngine.EstimateColumnGap(reading));
            parts.Add(new CopiedPart(page, selection.Text, selection.TextLetters));
        }
        return parts;
    }
}
