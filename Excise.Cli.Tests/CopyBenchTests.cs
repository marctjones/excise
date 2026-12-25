using System.Xml.Linq;
using AwesomeAssertions;
using Excise.RenderTools.CopyBench;
using Excise.TestSupport;
using Xunit;

namespace Excise.Cli.Tests;

/// <summary>
/// The scoring of bench/run-copy-bench.sh (#2767): a perfect copy gets full marks, and a fault lowers
/// its own score and no other.
/// </summary>
public class CopyBenchTests
{
    private const string Intro = """{"t":"Para","c":[{"t":"Str","c":"Rent"},{"t":"Space"},{"t":"Strong","c":[{"t":"Str","c":"is"}]},{"t":"Space"},{"t":"Link","c":[["",[],[]],[{"t":"Str","c":"due"}],["https://example.org",""]]}]}""";
    private const string Next = """{"t":"Para","c":[{"t":"Str","c":"Pay"},{"t":"Space"},{"t":"Str","c":"now."}]}""";
    private const string Lists = """{"t":"OrderedList","c":[[3,{"t":"Decimal"},{"t":"Period"}],[[{"t":"Para","c":[{"t":"Str","c":"First"}]},{"t":"OrderedList","c":[[1,{"t":"LowerRoman"},{"t":"Period"}],[[{"t":"Para","c":[{"t":"Str","c":"inner"}]}]]]}],[{"t":"Para","c":[{"t":"Str","c":"Second"}]}]]]}""";

    /// <summary>"Item" over two rows, "Year" over two columns, then a row with an empty cell.</summary>
    private static readonly string Table = TableOf(
        [Cell("Item", rows: 2), Cell("Year", columns: 2)], [Cell("2026"), Cell("2027")], [Cell("Heat"), Cell(""), Cell("120")]);

    private static readonly CopiedDocument Source = Document(Intro, Next, Lists, Table);

    [Fact]
    public void APerfectCopy_GetsFullMarks()
    {
        var score = CopyScore.Of(Source, Source, hasFormatting: true);

        score.Counts.Should().HaveCount(Enum.GetValues<CopyMeasure>().Length);
        score.Counts.Values.Should().OnlyContain(count => count.Score == 1);
        score.Faults.Should().BeEmpty();
    }

    public static TheoryData<string, string[]> SingleFaults => new()
    {
        { "Words", [Intro, Next.Replace("now.", "later."), Lists, Table] },
        { "Order", [Next, Intro, Lists, Table] },
        { "Paragraphs", [Intro.Replace("""{"t":"Space"},{"t":"Link""", """{"t":"LineBreak"},{"t":"Link"""), Next, Lists, Table] },
        { "Lists", [Intro, Next, Lists.Replace("[[3,", "[[1,"), Table] },
        { "Lists", [Intro, Next, Lists.Replace("LowerRoman", "Decimal"), Table] },
        { "Tables", [Intro, Next, Lists, TableOf([Cell("Item"), Cell("Year")], [Cell("2026"), Cell("2027")], [Cell("Heat"), Cell("120")])] },
        { "Emphasis", [Intro.Replace("Strong", "Emph"), Next, Lists, Table] },
        { "Links", [Intro.Replace("example.org", "example.com"), Next, Lists, Table] },
    };

    [Theory]
    [MemberData(nameof(SingleFaults))]
    public void AFault_LowersOnlyItsOwnScore(string measure, string[] copy)
    {
        var score = CopyScore.Of(Source, Document(copy), hasFormatting: true);

        score.Counts.Where(count => count.Value.Score < 1).Select(count => count.Key.ToString()).Should().Equal(measure);
        score.Faults.Should().NotBeEmpty().And.OnlyContain(fault => fault.Measure.ToString() == measure);
    }

    [Fact]
    public void PlainText_IsScoredOnWordsOrderAndParagraphsOnly()
    {
        var copy = CopiedDocument.FromPlainText("Rent is due\r\n\r\nPay now.\n3. First\n  i. inner\n4. Second\nItem\tYear\n2026\t2027\nHeat\t\t120");

        var score = CopyScore.Of(Source, copy, hasFormatting: false);

        score.Counts.Keys.Should().BeEquivalentTo([CopyMeasure.Words, CopyMeasure.Order, CopyMeasure.Paragraphs]);
        score.Counts.Values.Should().OnlyContain(count => count.Score == 1, "typed list numbers are not added words");
    }

    [Fact]
    public void Words_CountWhatIsMissingAndWhatIsAdded()
    {
        var score = CopyScore.Of(CopiedDocument.FromPlainText("one two three four"), CopiedDocument.FromPlainText("one three four four Page 1"), false);

        score.Counts[CopyMeasure.Words].Should().Be(new CopyCount(Expected: 4, Found: 3, Given: 6, Right: 3));
        score.Faults.Select(fault => fault.What).Should().Equal("missing: \"two\"", "added: \"four Page 1\"");
    }

    [Fact]
    public void AFootnote_MayHaveItsNumber_AndAFormulaIsNotScored()
    {
        var source = Document(
            """{"t":"Para","c":[{"t":"Str","c":"Paid."},{"t":"Note","c":[{"t":"Para","c":[{"t":"Str","c":"In"},{"t":"Space"},{"t":"Str","c":"full."}]}]}]}""",
            """{"t":"Para","c":[{"t":"Str","c":"Take"},{"t":"Space"},{"t":"Math","c":[{"t":"InlineMath"},"r^2"]},{"t":"Space"},{"t":"Str","c":"twice"}]}""");

        foreach (var copy in new[] { "Paid.1\nTake r 2 twice\n1In full.", "Paid.\nTake twice\n1 In full." })
            CopyScore.Of(source, CopiedDocument.FromPlainText(copy), false).Counts[CopyMeasure.Words].Score.Should().Be(1, copy);
    }

    [Fact]
    public void ALostTableRow_CostsThatRowAndNotTheRowsAfterIt()
    {
        string[] Row(string name) => [Cell(name), Cell(name + "1")];
        var source = Document(TableOf(Row("a"), Row("b"), Row("c"), Row("d")));
        var copy = Document(TableOf(Row("a"), Row("c"), Row("d")));

        CopyScore.Of(source, copy, true).Counts[CopyMeasure.Tables].Should().Be(
            new CopyCount(Expected: 10, Found: 5, Given: 7, Right: 5), "a over c is new, and everything about b is gone");
    }

    [Fact]
    public void APart_KeepsTheRowsAndListLevelsItCutsThrough()
    {
        var rows = Source.Part("Heat", "120");
        rows.Words.Select(word => word.Text).Should().Equal("Heat", "120");
        rows.Cells.Should().HaveCount(3, "the empty cell between them is in the row");

        var list = Source.Part("inner", "inner");
        CopyScore.Of(list, Document("""{"t":"OrderedList","c":[[1,{"t":"LowerRoman"},{"t":"Period"}],[[{"t":"Para","c":[{"t":"Str","c":"inner"}]}]]]}"""), true)
            .Counts[CopyMeasure.Lists].Score.Should().Be(1, "a list copied from inside another starts on the first level");
    }

    [Theory]
    [InlineData("nowhere", "now.", "*not found*")]
    [InlineData("i", "now.", "*more than once*")]
    [InlineData("now.", "Rent", "*comes before*")]
    [InlineData("Pay", "now", "*inside the word*")]
    public void APart_ThatIsNotClear_IsRefused(string from, string to, string message) =>
        FluentActions.Invoking(() => Source.Part(from, to)).Should().Throw<InvalidDataException>().WithMessage(message);

    [Fact]
    public void Results_ReadBackAsWritten_AndTheReportShowsTheChange()
    {
        var path = Path.GetTempFileName();
        try
        {
            CopyResult Result(int found) => new("excise", new CopyCase("lease", "word", "all"), "html", CopyMeasure.Words, new CopyCount(10, found, 10, found));
            File.WriteAllLines(path, [CopyResult.Header, Result(8).ToTsv()]);
            var earlier = CopyResult.Read(path);

            earlier.Should().Equal(Result(8));
            CopyReport.Write([Result(9)], [], earlier).Should().Contain("| excise | lease | word | html | 90.0 (+10.0) | – |");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TheBenchmarksOwnSelections_AreWellFormed()
    {
        var selections = CopySelection.Read(Path.Combine(TestRepoLayout.LocalCheckoutRoot!, "tests", "copy-benchmark", "selections.tsv"));

        selections.Should().OnlyHaveUniqueItems(selection => selection.Source + "." + selection.Name);
        selections.Should().NotContain(selection => selection.Name == CopySelection.All || selection.Name.Contains('.'));
    }

    /// <summary>
    /// As Pages saves "1. a. b. 2. 3. a.": item 2 is in a list of its own, the look is behind a list style,
    /// and item 3 goes on from item 2 because both lists share a template.
    /// </summary>
    [Fact]
    public void ListNumbersFromPages_AreWrittenOutAsPagesShowsThem()
    {
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var numbering = XDocument.Parse($"""
            <w:numbering xmlns:w="{w}">
              <w:abstractNum w:abstractNumId="0"><w:numStyleLink w:val="Numbered"/></w:abstractNum>
              <w:abstractNum w:abstractNumId="1"><w:styleLink w:val="Numbered"/>
                <w:lvl w:ilvl="0"><w:start w:val="1"/><w:numFmt w:val="decimal"/></w:lvl>
                <w:lvl w:ilvl="1"><w:start w:val="1"/><w:numFmt w:val="lowerLetter"/></w:lvl>
              </w:abstractNum>
              <w:num w:numId="2"><w:abstractNumId w:val="0"/></w:num>
              <w:num w:numId="3"><w:abstractNumId w:val="0"/><w:lvlOverride w:ilvl="0"><w:startOverride w:val="2"/></w:lvlOverride></w:num>
            </w:numbering>
            """);
        (int List, int Level)[] items = [(2, 0), (2, 1), (2, 1), (3, 0), (2, 0), (2, 1)];
        var document = new XDocument(new XElement(w + "document", items.Select(item => new XElement(w + "numPr",
            new XElement(w + "ilvl", new XAttribute(w + "val", item.Level)), new XElement(w + "numId", new XAttribute(w + "val", item.List))))));

        var written = PagesNumbering.WriteOut(document, numbering);

        document.Descendants(w + "numId").Select(id => (int)id.Attribute(w + "val")!).Should().Equal(1, 2, 3, 4, 5, 6);
        written.Descendants(w + "lvl").Select(level =>
                ((string)level.Element(w + "numFmt")!.Attribute(w + "val")!, (int)level.Element(w + "start")!.Attribute(w + "val")!))
            .Should().Equal(("decimal", 1), ("lowerLetter", 1), ("lowerLetter", 2), ("decimal", 2), ("decimal", 3), ("lowerLetter", 1));
    }

    private static CopiedDocument Document(params string[] blocks) =>
        CopiedDocument.FromPandoc($$"""{"pandoc-api-version":[1,23,1],"meta":{},"blocks":[{{string.Join(',', blocks)}}]}""");

    private static string Cell(string text, int rows = 1, int columns = 1) =>
        $$"""[["",[],[]],{"t":"AlignDefault"},{{rows}},{{columns}},[{"t":"Plain","c":[{"t":"Str","c":"{{text}}"}]}]]""";

    private static string TableOf(params string[][] rows) =>
        $$"""{"t":"Table","c":[["",[],[]],[null,[]],[],[["",[],[]],[]],[[["",[],[]],0,[],[{{string.Join(',', rows.Select(row => $"[[\"\",[],[]],[{string.Join(',', row)}]]"))}}]]],[["",[],[]],[]]]}""";
}
