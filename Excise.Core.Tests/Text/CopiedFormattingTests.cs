using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.Core.Document;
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
        Bare(html).Should().Contain("<ol type=\"1\" start=\"3\"><li>The tenant pays.<ol type=\"a\" start=\"1\"><li>In winter.</li><li>In summer.</li></ol></li>"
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
    }

    [Fact]
    public void ATableWithoutTags_StaysText() =>
        Copy(TableContent).Html.Should().NotContain("<table").And.Contain("Gross");

    [Fact] // its rows are as wide as the text, as wrapped lines are
    public void RowsOfATableWithoutTags_KeepTheirLineEnds() =>
        Copy(Lines(
            (72, 700, "The prices below hold until the end of the year for all"), (72, 686, "orders."),
            (72, 672, "Letter"), (240, 672, "0.10"), (370, 672, "0.45"),
            (72, 658, "Legal"), (240, 658, "0.12"), (370, 658, "0.55"),
            (72, 644, "Tabloid"), (240, 644, "0.20"), (370, 644, "0.90"),
            (72, 630, "Tax is included.")))
            .Text.Should().Be("The prices below hold until the end of the year for all orders.\n"
                              + "Letter 0.10 0.45\nLegal 0.12 0.55\nTabloid 0.20 0.90\nTax is included.");

    [Fact]
    public void LinesAsOnThePage_WhenThatIsThePreference()
    {
        var (html, _, text) = Copy(Lines((72, 700, "1. One."), (72, 686, "2. Two.")), mode: WhitespaceMode.LineFaithful);

        text.Should().Be("1. One.\n2. Two.");
        html.Should().NotContain("<li");
    }

    private static string Lines(params (int X, int Y, string Text)[] lines) =>
        "BT /F1 12 Tf " + string.Concat(lines.Select(l => $"1 0 0 1 {l.X} {l.Y} Tm ({l.Text}) Tj ")) + "ET";

    /// <summary>The HTML without its font styles.</summary>
    private static string Bare(string html) => Regex.Replace(Regex.Replace(html, "</?span[^>]*>", ""), "<li [^>]*>", "<li>");

    private static (string Html, string Rtf, string Text) Copy(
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
}
