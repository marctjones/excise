using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Tests.Content;
using Excise.Core.Text;
using Xunit;

namespace Excise.Core.Tests.Text;

/// <summary>Copied text with its formatting, for apps that keep it (#2621).</summary>
public class CopiedFormattingTests
{
    // The size is in the text matrix ("1 Tf"), as many producers write it. "office" is broken over the
    // line end, and \256 is the "fi" ligature of the standard encoding.
    private const string Content =
        "BT /F1 1 Tf 12 0 0 12 72 700 Tm (The tenant signs the ) Tj /F2 1 Tf (final) Tj /F1 1 Tf ( lease at the attor-) Tj "
        + "12 0 0 12 72 686 Tm (ney of\\256ce on Monday & then the landlord signs) Tj "
        + "12 0 0 12 72 672 Tm (it too.) Tj "
        + "12 0 0 12 72 630 Tm (12 Main Street) Tj 12 0 0 12 72 616 Tm (Springfield) Tj ET";

    private const string Fonts = "/F2 << /Type /Font /Subtype /Type1 /BaseFont /Times-BoldItalic >>";

    private const string Link =
        "/Annots [<< /Type /Annot /Subtype /Link /Rect [70 612 200 627] /A << /S /URI /URI (https://example.com/?a=1&b=2) >> >>"
        + " << /Type /Annot /Subtype /Link /Rect [70 626 200 645] /A << /S /URI /URI (file:///etc/hosts) >> >>]";

    [Fact]
    public void HtmlAndRtf_SayTheSameWords_WithTheirStyleParagraphsAndWebLinks()
    {
        using var document = PdfDocument.Open(ContentStreamFixture.Build(
            Content, "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /StandardEncoding >>\nendobj\n",
            extraFontResources: Fonts, extraPageEntries: Link));
        var page = document.GetPage(1);
        var reading = TextSelectionEngine.SortReadingOrder(page.Letters);
        var selection = TextSelectionEngine.BuildSelection(
            reading, page.Letters, reading[0], reading[^1], TextSelectionEngine.EstimateColumnGap(reading));
        selection.Text.Should().Contain("attorney office");

        var (html, rtf, text) = CopiedFormatting.Build(
            [new CopiedPart(page, selection.Text, selection.TextLetters)], readLayout: true);

        WithoutSpaces(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]*>", ""))).Should().Be(WithoutSpaces(selection.Text));
        html.Should().Contain("<span style=\"font-family:'Times New Roman',serif;font-size:12pt\"><b><i>final </i></b></span>");
        html.Should().Contain("attorney office on Monday &amp; then the landlord signs it too.</span></p>", "a wrapped line runs on");
        html.Should().Contain("12 Main Street</span><br>", "an address keeps its lines, and a file: link is not carried");
        html.Should().Contain("<a href=\"https://example.com/?a=1&amp;b=2\">");
        html.Should().NotContain("file:");
        text.Should().EndWith("landlord signs it too.\n\n12 Main Street\nSpringfield", "a plain editor gets whole paragraphs too");
        rtf.Should().Contain("\\fs24\\b\\i final }").And.Contain("HYPERLINK \"https://example.com/?a=1&b=2\"");

        static string WithoutSpaces(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
    }

    [Fact]
    public void Lists_CountOnFromTheirFirstNumber_AndKeepClauseNumbersTheyCannotWrite()
    {
        var (html, rtf, text) = Copy(Lines(
            (72, 700, "3. The tenant pays."), (108, 686, "a. In winter."), (108, 672, "b. In summer."),
            (72, 658, "4. The landlord repairs."), (72, 644, "\\225 Water"),
            (72, 616, "\\(a\\) A clause number stays as typed."), (72, 602, "\\(b\\) So does this one.")));

        text.Should().Be("3. The tenant pays.\n  a. In winter.\n  b. In summer.\n4. The landlord repairs.\n• Water\n\n"
                         + "(a) A clause number stays as typed.\n(b) So does this one.");
        Bare(html).Should().Contain("<ol start=\"3\" type=\"1\"><li>The tenant pays.<ol type=\"a\"><li>In winter.</li><li>In summer.</li></ol></li>"
                                    + "<li>The landlord repairs.</li></ol><ul><li>Water</li></ul><p>(a) A clause number stays as typed.");
        rtf.Should().Contain("\\levelnfc0\\leveljc0\\levelfollow0\\levelstartat3").And.Contain("\\levelnfc4\\leveljc0\\levelfollow0\\levelstartat1");
        rtf.Should().Contain("\\ls1\\ilvl1\\fi-360\\li1080\\sa80 {\\listtext b.\\tab }{\\f1\\fs24 In summer.}\\par");
    }

    [Fact]
    public void AWrappedLineThatStartsLikeAListItem_RunsOn()
    {
        var (html, _, text) = Copy(Lines(
            (72, 700, "The court followed its earlier reasoning in the case of Smith"),
            (72, 686, "v. Jones and sent the matter back to the court below for"),
            (72, 672, "another hearing.")));

        text.Should().Be("The court followed its earlier reasoning in the case of Smith v. Jones and sent the matter back to the court below for another hearing.");
        html.Should().NotContain("<li");
    }

    [Fact]
    public void AFormsLabelUnderItsBlank_StaysOnItsOwnLine() =>
        Copy(Lines((72, 700, "Full name: " + new string('_', 50)), (72, 686, "First    Middle    Last")))
            .Text.Should().Contain("_\nFirst");

    [Theory]
    [InlineData("1. One.", "2. Two.", true)]
    [InlineData("ii. One.", "iii. Two.", true)]
    [InlineData("A. Smith", "J. Jones", false)] // initials
    [InlineData("- One", "- Two", true)]
    [InlineData("01. One", "02. Two", false)] // no list writes 01.
    public void NumbersAndDashes_AreAListOnlyWhenTheyGoTogether(string first, string second, bool list) =>
        Copy(Lines((72, 700, first), (72, 686, second))).Html.Contains("<li").Should().Be(list);

    /// <summary>The row with "Rent" has two lines in its first cell, so its lines and the amounts mix on the page.</summary>
    private const string TableContent =
        "BT /F1 12 Tf /P <</MCID 0>> BDC 1 0 0 1 72 700 Tm (Item) Tj EMC /P <</MCID 1>> BDC 1 0 0 1 200 700 Tm (Amounts) Tj EMC "
        + "/P <</MCID 2>> BDC 1 0 0 1 200 680 Tm (Net) Tj EMC /P <</MCID 3>> BDC 1 0 0 1 300 680 Tm (Gross) Tj EMC "
        + "/P <</MCID 4>> BDC 1 0 0 1 72 660 Tm (Rent, in all prob-) Tj 1 0 0 1 72 646 Tm (ability) Tj EMC "
        + "/P <</MCID 5>> BDC 1 0 0 1 200 660 Tm (1,200) Tj EMC /P <</MCID 6>> BDC 1 0 0 1 300 660 Tm (1,450) Tj EMC "
        + "1 0 0 1 72 600 Tm (After the table comes a line as wide as all of its columns.) Tj ET";

    [Fact]
    public void ATaggedTable_IsATable_WithItsMergedCells()
    {
        var (html, rtf, text) = Copy(TableContent, Tag);

        text.Should().Be("Item\tAmounts\t\n\tNet\tGross\nRent, in all probability\t1,200\t1,450\n\nAfter the table comes a line as wide as all of its columns.");
        Regex.Replace(Bare(html), "<(table|td)[^>]*?((?: (?:row|col)span=\"2\")?)>", "<$1$2>").Should().Contain(
            "<table><tr><td rowspan=\"2\">Item</td><td colspan=\"2\">Amounts</td></tr><tr><td>Net</td><td>Gross</td></tr>"
            + "<tr><td>Rent, in all probability</td><td>1,200</td><td>1,450</td></tr></table><p>After the table comes a line as wide as all of its columns.</p>");
        Regex.Count(rtf, @"\\row\n").Should().Be(3);
        rtf.Should().Contain("\\clvmgf").And.Contain("\\clvmrg");
        rtf.Should().Contain("\\clmgf").And.Contain("\\clmrg");
    }

    [Fact]
    public void ASubscriptInTheLastLine_StaysInItsWord()
    {
        // H ends at 128; the 2 is smaller and dropped; O and the superscript follow (#2774).
        var (_, _, text) = Copy(
            "BT /F1 12 Tf 1 0 0 1 72 700 Tm (Water is H) Tj "
            + "/F1 8 Tf 1 0 0 1 128 696 Tm (2) Tj "
            + "/F1 12 Tf 1 0 0 1 133 700 Tm (O and 10) Tj "
            + "/F1 8 Tf 1 0 0 1 182 704 Tm (3) Tj "
            + "/F1 12 Tf 1 0 0 1 187 700 Tm ( are set with subscripts and superscripts.) Tj ET");

        text.Should().Contain("H2O").And.Contain("103");
        text.Should().NotContain("\n2");
    }

    [Fact]
    public void ClausesCopiedOnTheirOwn_StaySeparateParagraphs()
    {
        // Selecting only (a), (b) and (c) used to join two of them (#2777).
        var content = Lines(
            (72, 720, "The receiving party may disclose information that:"),
            (72, 700, "\\(a\\) was public before it was shared, or became public later without a"),
            (90, 686, "breach of this agreement;"),
            (72, 672, "\\(b\\) the receiving party already knew; or"),
            (72, 658, "\\(c\\) a court orders the receiving party to disclose."),
            (72, 630, "Each party keeps the other's information confidential."));
        using var document = PdfDocument.Open(ContentStreamFixture.Build(
            content, "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>\nendobj\n"));
        var page = document.GetPage(1);
        var reading = TextSelectionEngine.SortReadingOrder(page.Letters);
        var start = reading.First(l => l.Value == "(");
        var end = reading.First(l => l.Value == "c");
        while (end.Value != ".") end = reading[reading.IndexOf(end) + 1];
        var selection = TextSelectionEngine.BuildSelection(
            reading, page.Letters, start, end, TextSelectionEngine.EstimateColumnGap(reading));
        var (_, _, text) = CopiedFormatting.Build(
            [new CopiedPart(page, selection.Text, selection.TextLetters)], readLayout: true);
        text.Should().Be("(a) was public before it was shared, or became public later without a breach of this agreement;\n"
                         + "(b) the receiving party already knew; or\n"
                         + "(c) a court orders the receiving party to disclose.");
    }

    [Fact]
    public void ATaggedListWhoseBulletsAreShapes_IsStillAList()
    {
        // Chrome draws the bullets, so the page has only the item words (#2773).
        const string content =
            "BT /F1 12 Tf /LBody <</MCID 0>> BDC 1 0 0 1 90 700 Tm (First item) Tj EMC "
            + "/LBody <</MCID 1>> BDC 1 0 0 1 90 686 Tm (Second item) Tj EMC ET";
        var (html, _, text) = Copy(content, TagList);

        html.Should().Contain("<ul>").And.Contain("<li").And.Contain("First item").And.Contain("Second item");
        text.Should().Be("• First item\n• Second item");
    }

    [Fact]
    public void LinesThatOverlap_KeepTheirWords()
    {
        // Tight lines in two sizes, as in scans and fact sheets, came out as single letters (#2860).
        var (_, _, text) = Copy(
            "BT /F1 14 Tf 1 0 0 1 72 700 Tm (Railroad rates have gone up) Tj "
            + "/F1 9 Tf 1 0 0 1 75 691 Tm (Shippers pay more than in the year before) Tj "
            + "/F1 14 Tf 1 0 0 1 72 681 Tm (Shares of the market) Tj "
            + "/F1 9 Tf 1 0 0 1 75 672 Tm (Most of them have no other choice) Tj ET");

        text.Split('\n', ' ').Should().Equal(("Railroad rates have gone up Shippers pay more than in the year before "
            + "Shares of the market Most of them have no other choice").Split(' '));
    }

    [Fact]
    public void ANoteBelowTheLine_IsNoSubscript()
    {
        // The small line touches the line above it, but follows none of its letters.
        var (_, _, text) = Copy(
            "BT /F1 14 Tf 1 0 0 1 72 700 Tm (Total for the year) Tj /F1 8 Tf 1 0 0 1 80 693 Tm (est.) Tj ET");

        text.Replace('\n', ' ').Should().Be("Total for the year est.");
    }

    [Fact]
    public void ATaggedItemSeveralLevelsDeeper_IsCopied()
    {
        // An EU report opens a list inside an item without text of its own, and nothing was copied (#2861).
        var (html, rtf, text) = Copy(MarkedLines("Outer item", "Deep item", "Middle item", "Last item"), document => TagLevels(document, 0, 3, 1, 0));

        text.Split('\n').Select(line => line.Trim()).Should().Equal("• Outer item", "• Deep item", "• Middle item", "• Last item");
        Bare(html).Should().Contain("<ul><li>Outer item<ul><li>Deep item</li><li>Middle item</li></ul></li><li>Last item</li></ul>");
        rtf.Should().Contain("\\ilvl1").And.NotContain("\\ilvl3");
    }

    [Theory]
    [InlineData("- First item of the list")]
    [InlineData("\\(a\\) First item of the list")]
    [InlineData("1.2 First item of the list")]
    public void ATaggedItemWithItsOwnLabel_GetsNoBullet(string first)
    {
        var (_, _, text) = Copy(MarkedLines(first), document => TagLevels(document, 0));

        text.Should().Be(first.Replace("\\", ""));
    }

    [Fact]
    public void OnlyTheFirstLineOfATaggedItem_GetsABullet()
    {
        // The second line stands apart, so it is a paragraph of its own, but no new item.
        const string content =
            "BT /F1 12 Tf /LBody <</MCID 0>> BDC 1 0 0 1 90 700 Tm (First item) Tj 1 0 0 1 90 640 Tm (Its second paragraph) Tj EMC "
            + "/LBody <</MCID 1>> BDC 1 0 0 1 90 600 Tm (Second item) Tj EMC ET";

        Copy(content, TagList).Text.Should().Be("• First item\nIts second paragraph\n• Second item");
    }

    [Fact]
    public void TheRestOfAnItemFromThePageBefore_GetsNoBullet() =>
        Copy(MarkedLines("and the rest of the item.", "Next item"), TagList).Text
            .Should().Be("and the rest of the item.\n• Next item");

    [Fact]
    public void ALowercaseItemBelowOtherText_GetsItsBullet() =>
        Copy("BT /F1 12 Tf 1 0 0 1 72 740 Tm (No experience is needed for the work in winter, and tools and gloves are provided.) Tj "
            + "1 0 0 1 72 726 Tm (Lunch is free for everyone who comes. The tasks are) Tj ET " + MarkedLines("clearing the drains,", "painting the benches."), TagList)
            .Text.Should().EndWith("The tasks are\n\n• clearing the drains,\n• painting the benches.");

    [Fact]
    public void ABulletWithoutAMeaning_IsABullet()
    {
        // A vaccine sheet's symbol font gives its bullets as a control character.
        const string content = "BT /F1 12 Tf /Lbl <</MCID 0>> BDC 1 0 0 1 72 700 Tm (\\001) Tj EMC "
            + "/LBody <</MCID 1>> BDC 1 0 0 1 90 700 Tm (Ask your doctor.) Tj EMC ET";
        var (_, _, text) = Copy(content, document =>
        {
            TagLevels(document, 0, 0);
            var numbers = (PdfArray)((PdfDictionary)((PdfDictionary)document.Catalog["StructTreeRoot"])["ParentTree"])["Nums"];
            ((PdfDictionary)((PdfArray)numbers[1])[0])["S"] = new PdfName("Lbl");
        });

        text.Should().Be("• Ask your doctor.");
    }

    [Fact]
    public void ALayoutThatCannotBeRead_StillCopiesTheWords()
    {
        using var document = PdfDocument.Open(ContentStreamFixture.Build(
            Lines((72, 700, "1. One."), (72, 686, "2. Two.")),
            "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>\nendobj\n"));
        var page = document.GetPage(1);

        var (html, _, text) = CopiedFormatting.Build([new CopiedPart(page, "1. One.\n2. Two.", new FailsOnce(page.Letters))], readLayout: true);

        text.Should().Be("1. One.\n2. Two.");
        html.Should().Contain("Two.");
    }

    /// <summary>Letters that throw the first time they are read, as a damaged structure would.</summary>
    private sealed class FailsOnce(IReadOnlyList<Letter> letters) : IReadOnlyList<Letter>
    {
        private bool _failed;

        private IReadOnlyList<Letter> Letters
        {
            get
            {
                if (_failed) return letters;
                _failed = true;
                throw new InvalidOperationException("damaged");
            }
        }

        public Letter this[int index] => Letters[index];
        public int Count => Letters.Count;
        public IEnumerator<Letter> GetEnumerator() => Letters.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>One line for each text, with its own marked content.</summary>
    private static string MarkedLines(params string[] texts) => "BT /F1 12 Tf " + string.Concat(texts.Select((text, i) =>
        $"/LBody <</MCID {i}>> BDC 1 0 0 1 90 {700 - 14 * i} Tm ({text}) Tj EMC ")) + "ET";

    [Fact]
    public void ATableWithoutTags_StaysText_WhenSelectionWouldNotCallItATable() =>
        Copy(TableContent).Html.Should().NotContain("<table").And.Contain("Gross");

    [Fact]
    public void RowsOfATableWithoutTags_KeepTheirCells()
    {
        var (html, _, text) = Copy(Lines(
            (72, 700, "The prices below hold until the end of the year for all"), (72, 686, "orders."),
            (72, 672, "Letter"), (240, 672, "0.10"), (370, 672, "0.45"),
            (72, 658, "Legal"), (240, 658, "0.12"), (370, 658, "0.55"),
            (72, 644, "Tabloid"), (240, 644, "0.20"), (370, 644, "0.90"),
            (72, 630, "Tax is included.")));

        html.Should().Contain("<table");
        text.Should().Be("The prices below hold until the end of the year for all orders.\n"
                         + "Letter\t0.10\t0.45\nLegal\t0.12\t0.55\nTabloid\t0.20\t0.90\nTax is included.");
    }

    [Fact]
    public void AnUntaggedTable_HasOneColumn_ForIndentedAndRightAlignedCells()
    {
        // Each left edge used to start a column of its own, away from its heading.
        var (html, _, text) = Copy(Lines(
            (72, 700, "Variable"), (200, 700, "Index size"), (330, 700, "Seconds"),
            (72, 686, "pressure"), (236, 686, "7.59"), (345, 686, "7.47"),
            (90, 672, "density"), (223, 672, "1,128.70"), (338, 672, "118.56"),
            (90, 658, "heat"), (230, 658, "124.93"), (345, 658, "8.76")));

        text.Should().Be("Variable\tIndex size\tSeconds\npressure\t7.59\t7.47\ndensity\t1,128.70\t118.56\nheat\t124.93\t8.76");
        Regex.Matches(html, "<td").Should().HaveCount(12);
    }

    [Fact]
    public void AHeadingOverTwoColumnsOfAnUntaggedTable_SpansThem() =>
        Copy(Lines(
            (72, 714, "Region"), (205, 714, "Sales in both halves"),
            (72, 700, "North"), (200, 700, "1,200"), (300, 700, "1,310"),
            (72, 686, "South"), (200, 686, "2,150"), (300, 686, "2,240"),
            (72, 672, "West"), (200, 672, "3,050"), (300, 672, "3,190"))).Html
            .Should().MatchRegex("<td[^>]*colspan=\"2\"[^>]*>(<[^>]+>)*Sales in both halves");

    [Fact]
    public void ATableOfContents_IsNoTable()
    {
        var (html, _, text) = Copy(Lines(
            (72, 700, "Introduction"), (400, 700, "1"), (90, 686, "Copyright"), (400, 686, "3"),
            (90, 672, "Licenses"), (400, 672, "4"), (72, 658, "Trademarks"), (394, 658, "12")));

        html.Should().NotContain("<table");
        text.Should().Be("Introduction 1\nCopyright 3\nLicenses 4\nTrademarks 12");
    }

    [Fact]
    public void TheLabelsOfAChart_AreNoTable() =>
        Copy(Lines(
            (72, 700, "1.2"), (400, 700, "65"), (72, 680, "1.0"), (400, 680, "60"), (72, 660, "0.8"), (400, 660, "55"),
            (72, 640, "0.6"), (400, 640, "50"),
            (80, 626, "1960"), (150, 626, "1970"), (220, 626, "1980"), (290, 626, "1990"), (360, 626, "2000"))).Html
            .Should().NotContain("<table");

    [Fact]
    public void AnUntaggedTable_KeepsTheLastColumnLast()
    {
        // The copying benchmark's untagged budget: Q4 used to arrive after the other cells (#2776).
        var (_, _, text) = Copy(Lines(
            (72, 720, "Department"), (280, 720, "First half"), (420, 720, "Second half"),
            (280, 706, "Q1"), (340, 706, "Q2"), (420, 706, "Q3"), (480, 706, "Q4"),
            (72, 692, "Books and journals"), (280, 692, "12,400"), (340, 692, "11,950"), (420, 692, "13,100"), (480, 692, "15,250"),
            (72, 678, "Building, including heating,"), (280, 678, "9,800"), (340, 678, "6,300"), (420, 678, "5,900"), (480, 678, "10,450"),
            (72, 664, "cleaning and small repairs"),
            (72, 650, "Travel"), (280, 650, "2,100"), (340, 650, "1,800"), (420, 650, "1,650"), (480, 650, "1,900")));

        text.Should().Contain("12,400\t11,950\t13,100\t15,250");
        text.Should().Contain("9,800\t6,300\t5,900\t10,450");
        text.Should().Contain("2,100\t1,800\t1,650\t1,900");
    }

    [Fact]
    public void LinesAsOnThePage_WhenThatIsThePreference()
    {
        var (html, _, text) = Copy(Lines((72, 700, "1. One."), (72, 686, "2. Two.")), mode: WhitespaceMode.LineFaithful);

        text.Should().Be("1. One.\n2. Two.");
        html.Should().NotContain("<li");
    }

    /// <summary>A leaflet breaks its lines early, which only the tags explain (#2862).</summary>
    [Fact]
    public void LinesOfATaggedParagraph_AreJoined_WhereTheWordsGoOn() =>
        Copy(MarkedLines("People who are up to date with the vaccine", "have a lower risk of severe illness, a long stay in hospital and death than",
                "people who are not.", "Signs are fever, a cough and a headache that lasts for days;", "and tiredness.", "Ask a nurse."),
            document => TagParagraphs(document, 0, 0, 0, 1, 1, 2)).Text.Should().Be(
            "People who are up to date with the vaccine have a lower risk of severe illness, a long stay in hospital and death than people who are not.\n"
            + "Signs are fever, a cough and a headache that lasts for days; and tiredness.\nAsk a nurse.");

    [Fact]
    public void LinesOfATaggedAddress_StayLines() =>
        Copy(MarkedLines("The office is open on weekdays and", "on the first Saturday.", "Harbour Trading Limited", "41 Lockhart Road", "Hong Kong"),
            document => TagParagraphs(document, 0, 0, 1, 1, 1)).Text.Should().Be(
            "The office is open on weekdays and on the first Saturday.\nHarbour Trading Limited\n41 Lockhart Road\nHong Kong");

    [Fact]
    public void ParagraphsWithTagsOfTheirOwn_AreNotJoined() =>
        Copy(MarkedLines("The earlier offer of the landlord is withdrawn and has no", "effect. The two parties signed the new draft in December.",
                "The offer of 3 December replaces the draft, and the office", "keeps a copy of it."),
            document => TagParagraphs(document, 0, 0, 1, 1)).Text.Should().Be(
            "The earlier offer of the landlord is withdrawn and has no effect. The two parties signed the new draft in December.\n"
            + "The offer of 3 December replaces the draft, and the office keeps a copy of it.");

    /// <summary>Some producers tag every line as a paragraph.</summary>
    [Fact]
    public void ATagOnEveryLine_DoesNotSplitAParagraph() =>
        Copy(MarkedLines("The earlier offer of the landlord is withdrawn and has no", "effect. The two parties signed the new draft in December.",
                "The offer of 3 December replaces the draft, and the office", "keeps a copy of it."),
            document => TagParagraphs(document, 0, 1, 2, 3)).Text.Should().NotContain("\n");

    /// <summary>Hyphens at a line end that belong to the word (#2790), and some that do not.</summary>
    [Theory]
    [InlineData("This finding is a context-", "specific task for the court.", "context-specific task")]
    [InlineData("The office decides on a case-", "by-case basis after a hearing.", "case-by-case basis")]
    [InlineData("The Commission proposes an EU-", "wide register of the holders.", "EU-wide register")]
    [InlineData("FEES PAID IN THE LAST TWENTY-", "FOUR MONTHS BEFORE THE CLAIM.", "TWENTY-FOUR MONTHS")]
    [InlineData("The re-use of data is free. Any re-", "use of the maps needs consent.", "Any re-use of")]
    [InlineData("The two parties sign this agree-", "ment before the end of the year.", "this agreement before")]
    [InlineData("The label on the box is multi-", "colored and easy to recognise.", "is multicolored and")]
    [InlineData("A nonprofit is exempt. Every non-", "profit files a yearly return.", "Every nonprofit files")]
    public void AHyphenOfTheWordItself_IsKeptAtALineEnd(string first, string second, string expected) =>
        Copy(Lines((72, 700, first), (72, 686, second))).Text.Should().Contain(expected);

    [Theory]
    [InlineData(true)] // read in the order it is drawn
    [InlineData(false)]
    public void AFirstLetterDrawnOutsideTheTags_IsCopiedWithItsWord(bool turned) // #2928
    {
        const string e = "8.004"; // the width of E
        string Cell(int mcid, int row, int column, string text)
        {
            var matrix = turned ? $"0 1 -1 0 {80 + 20 * row} {100 + 150 * column} Tm" : $"1 0 0 1 {80 + 150 * column} {700 - 20 * row} Tm";
            return $"/TD <</MCID {mcid}>> BDC {matrix} {text} EMC ";
        }
        var content = "BT /F1 12 Tf " + Cell(0, 0, 0, "(Item) Tj") + Cell(1, 0, 1, "(Amount) Tj") + Cell(2, 1, 0, $"{e} 0 Td (xpand access) Tj")
            + $"/Span <</ActualText (E)>> BDC -{e} 0 Td (E) Tj EMC /Span <</ActualText <FEFFFFFDFFFD>>> BDC 90 0 Td (..) Tj EMC " + Cell(3, 1, 1, "(500) Tj") + Cell(4, 2, 0, "(Other) Tj")
            + Cell(5, 2, 1, "(60) Tj") + Cell(6, 2, 2, "(7) Tj") + "ET";

        Copy(content, Tag).Text.Should().Contain("Expand access\t").And.NotContain("\nE").And.NotContain("\uFFFD");
    }

    private static string Lines(params (int X, int Y, string Text)[] lines) =>
        "BT /F1 12 Tf " + string.Concat(lines.Select(l => $"1 0 0 1 {l.X} {l.Y} Tm ({l.Text}) Tj ")) + "ET";

    /// <summary>The HTML without its font styles.</summary>
    private static string Bare(string html) => Regex.Replace(Regex.Replace(html, "</?span[^>]*>", ""), "<li [^>]*>", "<li>");

    internal static (string Html, string Rtf, string Text) Copy(
        string content, Action<PdfDocument>? prepare = null, WhitespaceMode mode = WhitespaceMode.Smart)
    {
        using var document = PdfDocument.Open(ContentStreamFixture.Build(
            content, "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>\nendobj\n"));
        prepare?.Invoke(document);
        var page = document.GetPage(1);
        var reading = TextSelectionEngine.SortReadingOrder(page.Letters);
        var selection = TextSelectionEngine.BuildSelection(
            reading, page.Letters, reading[0], reading[^1], TextSelectionEngine.EstimateColumnGap(reading), mode);
        return CopiedFormatting.Build(
            [new CopiedPart(page, selection.Text, selection.TextLetters)], readLayout: mode == WhitespaceMode.Smart);
    }

    /// <summary>Tags for <see cref="TableContent"/>: "Item" is two rows high and "Amounts" two columns wide.</summary>
    private static void Tag(PdfDocument document)
    {
        var page = document.GetPage(1).Dictionary;
        var owners = new PdfDictionary[7];
        var root = new PdfDictionary { ["Type"] = new PdfName("StructTreeRoot") };
        var table = Element(root, "Table");
        Row((0, "RowSpan"), (1, "ColSpan"));
        Row((2, null), (3, null));
        Row((4, null), (5, null), (6, null));
        root["K"] = table;
        root["ParentTree"] = new PdfDictionary { ["Nums"] = Array([new PdfInteger(0), Array(owners)]) };
        page["StructParents"] = new PdfInteger(0);
        document.Catalog["StructTreeRoot"] = root;

        void Row(params (int Mcid, string? Span)[] cells)
        {
            var row = Element(table, "TR");
            foreach (var (mcid, span) in cells)
            {
                var cell = owners[mcid] = Element(row, "TD");
                cell["K"] = new PdfInteger(mcid);
                if (span != null) cell["A"] = new PdfDictionary { ["O"] = new PdfName("Table"), [span] = new PdfInteger(2) };
            }
        }

        PdfDictionary Element(PdfDictionary parent, string type)
        {
            var element = new PdfDictionary { ["S"] = new PdfName(type), ["P"] = parent, ["Pg"] = page };
            if (parent.GetOptional("K") is not PdfArray kids) parent["K"] = kids = new PdfArray();
            kids.Add(element);
            return element;
        }

        static PdfArray Array(IEnumerable<PdfObject> items)
        {
            var array = new PdfArray();
            foreach (var item in items) array.Add(item);
            return array;
        }
    }

    /// <summary>Tags for one list item on each line, each inside as many outer lists as its level says.</summary>
    private static void TagLevels(PdfDocument document, params int[] levels)
    {
        var page = document.GetPage(1).Dictionary;
        var root = new PdfDictionary { ["Type"] = new PdfName("StructTreeRoot") };
        var owners = new PdfArray();
        foreach (var level in levels)
        {
            var body = root;
            for (var i = 0; i <= level; i++)
                foreach (var type in new[] { "L", "LI", "LBody" })
                    body = new PdfDictionary { ["S"] = new PdfName(type), ["P"] = body, ["Pg"] = page };
            body["K"] = new PdfInteger(owners.Count);
            owners.Add(body);
        }
        var numbers = new PdfArray();
        numbers.Add(0);
        numbers.Add(owners);
        root["ParentTree"] = new PdfDictionary { ["Nums"] = numbers };
        page["StructParents"] = new PdfInteger(0);
        document.Catalog["StructTreeRoot"] = root;
    }

    /// <summary>Tags each marked line as part of the paragraph with that number.</summary>
    private static void TagParagraphs(PdfDocument document, params int[] paragraphs)
    {
        var page = document.GetPage(1).Dictionary;
        var root = new PdfDictionary { ["Type"] = new PdfName("StructTreeRoot") };
        var elements = paragraphs.Distinct().ToDictionary(n => n, _ => new PdfDictionary { ["S"] = new PdfName("P"), ["P"] = root, ["Pg"] = page });
        var owners = new PdfArray();
        foreach (var paragraph in paragraphs) owners.Add(elements[paragraph]);
        var numbers = new PdfArray();
        numbers.Add(0);
        numbers.Add(owners);
        root["ParentTree"] = new PdfDictionary { ["Nums"] = numbers };
        page["StructParents"] = new PdfInteger(0);
        document.Catalog["StructTreeRoot"] = root;
    }

    /// <summary>Tags for a two-item list whose bullets are not in the text (#2773).</summary>
    private static void TagList(PdfDocument document)
    {
        var page = document.GetPage(1).Dictionary;
        var owners = new PdfDictionary[2];
        var root = new PdfDictionary { ["Type"] = new PdfName("StructTreeRoot") };
        var list = Element(root, "L");
        for (var mcid = 0; mcid < owners.Length; mcid++)
        {
            var item = Element(list, "LI");
            var body = owners[mcid] = Element(item, "LBody");
            body["K"] = new PdfInteger(mcid);
        }
        root["K"] = list;
        root["ParentTree"] = new PdfDictionary { ["Nums"] = Array([new PdfInteger(0), Array(owners)]) };
        page["StructParents"] = new PdfInteger(0);
        document.Catalog["StructTreeRoot"] = root;

        PdfDictionary Element(PdfDictionary parent, string type)
        {
            var element = new PdfDictionary { ["S"] = new PdfName(type), ["P"] = parent, ["Pg"] = page };
            if (parent.GetOptional("K") is not PdfArray kids) parent["K"] = kids = new PdfArray();
            kids.Add(element);
            return element;
        }

        static PdfArray Array(IEnumerable<PdfObject> items)
        {
            var array = new PdfArray();
            foreach (var item in items) array.Add(item);
            return array;
        }
    }
}
