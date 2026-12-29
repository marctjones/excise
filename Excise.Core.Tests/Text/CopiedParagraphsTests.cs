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
    public void SignatureBlocksSideBySide_AreCopiedOneAfterTheOther() => // #2926
        Copy(Page((72, 700, One), (72, 686, Two), (72, 672, Three),
            (84, 640, "For the European Parliament"), (330, 640, "For the Council"), (120, 626, "The President"), (340, 626, "The President"),
            (124, 600, "R. METSOLA"), (350, 600, "M. BEK"), (72, 560, One)))
            .Should().Contain("For the European Parliament\nThe President\nR. METSOLA\nFor the Council\nThe President\nM. BEK\n" + One);

    [Fact]
    public void LabelsAndValuesSideBySide_StayRows() => // #2926
        Copy(Page((72, 700, "Name of the tenant:"), (300, 700, "Harbor Lane LLC"), (72, 686, "Name of the owner:"), (300, 686, "Millbrook County")))
            .Should().Contain("Name of the tenant: Harbor Lane LLC\n");

    [Theory]
    [InlineData("1.")]
    [InlineData("(a)")]
    [InlineData("2.1")]
    public void AWideTabAfterTheNumber_KeepsTheParagraphWhole(string number) => // #2797
        Copy(Page((99, 700, number), (144, 700, "The tenant keeps the garden in order and asks the lord"), (72, 686, Two)))
            .Should().Be($"{number} The tenant keeps the garden in order and asks the lord {Two}");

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
    public void AParagraphOverThePageEnd_IsWhole_WithOneHeader()
    {
        var pdf = ReviewedTermRedactionTests.Pages(null,
            Page((72, 750, "Lease of the mill"), (72, 700, One), (72, 120, One), (72, 106, Two), (72, 40, "Page 1 of 2")),
            Page((72, 750, "Lease of the mill"), (72, 700, "to the tenant and to the bank."), (72, 670, "Signed in May."), (72, 40, "Page 2 of 2")));

        Copy(pdf).Should().Be($"Lease of the mill\n{One}\n\n{One} {Two} to the tenant and to the bank.\nSigned in May.");
        Copy(pdf, 1).Should().Contain("Lease of the mill").And.Contain("Page 1 of 2", "one page is copied as it is");
    }

    [Fact]
    public void TheStampOnEveryPageOfACourtFiling_IsCopiedOnce_AndSoIsEachOtherHeader()
    {
        static string Stamped(int number, string header, string footer) => Page(
            (72, 760, $"Case 1:16-md-0267 Document 406 Filed 11/27/19 Page {number} of 4"), (72, 746, header),
            (72, 700, $"The tenant keeps garden {number} in order and asks the owner"), (72, 686, Two), (72, 672, number == 4 ? Three : One), (72, 40, footer));

        var text = Copy(ReviewedTermRedactionTests.Pages(null, Stamped(1, "Opinion", "- 1 -"), Stamped(2, "Smith v. Jones", "- 2 -"),
            Stamped(3, "Opinion", "- 3 -"), Stamped(4, "Smith v. Jones", "- 4 -")));

        Regex.Count(text, "Document 406").Should().Be(1);
        Regex.Count(text, "Opinion").Should().Be(1);
        Regex.Count(text, "Jones").Should().Be(1);
        text.Should().StartWith("Case 1:16-md-0267 Document 406 Filed 11/27/19 Page 1 of 4").And.NotContain("- 2 -");
        text.Should().Contain($"{Two} {One} The tenant keeps garden 2", "a header between two pages does not break the paragraph");
    }

    [Fact]
    public void ANewDocumentInTheSameFile_KeepsItsOwnStamp()
    {
        static string Stamped(int document, int number) => Page((72, 760, $"Case 1:16-md-0267 Document {document} Page {number} of 2"), (72, 700, One));

        Copy(ReviewedTermRedactionTests.Pages(null, Stamped(406, 1), Stamped(406, 2), Stamped(431, 1), Stamped(431, 2)))
            .Should().Contain("Document 406").And.Contain("Document 431");
    }

    [Fact]
    public void FileNamesBelowEachOther_KeepTheirLines() =>
        Copy(Page((72, 700, One), (72, 686, Three), (90, 660, "scanley-2.3.0-alpha1.tar.gz"), (90, 646, "scanley-2.3.0-alpha2.tar.gz"), (90, 632, "scanley-2.3.0-beta1.tar.gz")))
            .Should().EndWith("scanley-2.3.0-alpha1.tar.gz\nscanley-2.3.0-alpha2.tar.gz\nscanley-2.3.0-beta1.tar.gz");

    [Theory]
    [InlineData(398)] // in the right margin
    [InlineData(32)] // in the left one
    public void ANoteInTheMargin_IsNotInsideASentence(int x)
    {
        var lines = new List<(int, int, string)>();
        for (var i = 0; i < 4; i++)
            lines.AddRange([(92, 700 - 60 * i, "The tenant keeps the garden in order and asks the lord"), (72, 686 - 60 * i, Two), (72, 672 - 60 * i, "within ten days.")]);
        var notes = $"/F1 7 Tf 1 0 0 1 {x} 640 Tm (Deadline.) Tj 1 0 0 1 {x} 580 Tm (46 USC) Tj 1 0 0 1 {x} 572 Tm (note.) Tj ET";
        var text = Copy(Page([.. lines]).Replace("ET", notes, StringComparison.Ordinal));

        var paragraph = $"The tenant keeps the garden in order and asks the lord {Two} within ten days.";
        text.Split('\n').Where(l => l == paragraph).Should().HaveCount(4);
        text.Should().Contain("\nDeadline.\n");
    }

    [Fact]
    public void ANumberedParagraphWithItsFirstLineSetIn_IsOneParagraph() =>
        Copy(Page((108, 700, "1. The tenant keeps the garden in order and asks the"), (72, 686, Two), (72, 672, One), (72, 658, Three),
            (108, 634, "2. The tenant pays the rent on the first day and asks"), (72, 620, Two), (72, 606, Three)))
            .Should().Contain($"1. The tenant keeps the garden in order and asks the {Two} {One} {Three}\n")
            .And.Contain($"2. The tenant pays the rent on the first day and asks {Two} {Three}");

    [Fact]
    public void ABoldHeadingThatFillsItsLine_IsNoPartOfTheParagraphBelow() =>
        Copy(Page((72, 700, "B. The First Complaint of the Tenant and the Motion to End"), (72, 686, One), (72, 672, Two), (72, 658, Three))
            .Replace("/F1 12 Tf", "/F2 12 Tf", StringComparison.Ordinal).Replace($"1 0 0 1 72 686", "/F1 12 Tf 1 0 0 1 72 686", StringComparison.Ordinal))
            .Should().Contain($"the Motion to End\n{One} {Two} {Three}");

    [Fact]
    public void TheLineNumbersOfABill_AreNotInItsSentences()
    {
        string[] rows = ["The owner of the mill may ask the tenant to keep the gar-", "den in order, and the tenant answers the owner in writing", "within ten days of the letter that the owner sends to them",
            "by post, or by hand, and keeps a copy of the letter for", "3 years after the end of the lease, and the owner may", "ask to see it at any time in those years, with a notice of",
            "ten days, unless the tenant has given the letter to a court", "or to the bank.", "SEC. 2. RENT.", "The rent is due in May."];
        var lines = rows.SelectMany((row, i) => new[] { (i < 9 ? 67 : 60, 700 - 20 * i, $"{i + 1}"), (90, 700 - 20 * i, row) }).ToArray();

        Copy(Page(lines)).Should().StartWith("The owner of the mill may ask the tenant to keep the garden in order, and the tenant answers the owner in writing within ten days")
            .And.Contain("to the bank.\nSEC. 2. RENT.\nThe rent is due in May.");
    }

    [Fact]
    public void TheNumbersOfTheRowsOfATable_AreCopied()
    {
        string[] names = ["Heating", "Water", "Garden", "Roof", "Paint", "Locks", "Light", "Waste", "Repairs"];
        Copy(Page(names.SelectMany((name, i) => new[] { (60, 700 - 20 * i, $"{i + 1}"), (90, 700 - 20 * i, name) }).ToArray()))
            .Should().Contain("1").And.Contain("9");
    }

    [Fact]
    public void ASelectionFromTheEndOfALine_GoesOnInTheNextLine() =>
        Copy(Page((330, 700, "asks the landlord"), (72, 686, "before cutting down a tree."))).Should().Be("asks the landlord before cutting down a tree.");

    [Fact]
    public void TheSpacesOfEmptySmallLines_DoNotSplitWordsInLargeType() =>
        Copy("BT /F1 18 Tf 1 0 0 1 72 700 Tm (Before the Subcommittee) Tj /F1 8 Tf 1 0 0 1 72 703 Tm ( ) Tj /F1 18 Tf 1 0 0 1 72 676 Tm (Committee on Commerce) Tj ET")
            .Should().StartWith("Before the Subcommittee");

    [Fact]
    public void FootnotesAtThePageEnd_ComeAfterTheParagraphThatGoesOn() =>
        Copy(ReviewedTermRedactionTests.Pages(null,
            Page((72, 120, One), (72, 106, Two)).Replace("ET", "/F1 9 Tf 1 0 0 1 72 60 Tm (1 The rent was set in 2024.) Tj ET", StringComparison.Ordinal),
            Page((72, 700, "to the tenant and to the bank."))))
            .Should().Be($"{One} {Two} to the tenant and to the bank.\n1 The rent was set in 2024.");

    [Fact]
    public void AFootnoteWithTwoParagraphs_DoesNotSplitTheSentence() =>
        Copy(ReviewedTermRedactionTests.Pages(null,
            Page((72, 120, One), (72, 106, Two)).Replace("ET",
                "/F1 9 Tf 1 0 0 1 72 60 Tm (1 The rent was set in 2024.) Tj 1 0 0 1 72 40 Tm (It can change every year.) Tj ET", StringComparison.Ordinal),
            Page((72, 700, "to the tenant and to the bank."))))
            .Should().StartWith($"{One} {Two} to the tenant and to the bank.\n").And.EndWith("1 The rent was set in 2024.\nIt can change every year.");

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
