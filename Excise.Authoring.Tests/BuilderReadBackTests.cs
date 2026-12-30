using System.Diagnostics;
using System.Text;
using AwesomeAssertions;
using Excise.Content;
using Excise.Core.Document;
using Excise.Drawing;
using Excise.Fonts;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Excise.TestSupport.Fixtures;
using Xunit;

namespace Excise.Authoring.Tests;

/// <summary>
/// Files from <see cref="PdfDocumentBuilder"/> read back (#2945). MuPDF says which text stands
/// where, qpdf whether the file is sound and Poppler what its metadata is, because Excise reading
/// its own output would repeat its own mistakes. Excise reads the form fields.
/// </summary>
public class BuilderReadBackTests
{
    private const double PageHeight = 792;
    private const double Margin = 72;
    private const double RightEdge = 612 - Margin;

    private static readonly string LongLabel =
        string.Concat(Enumerable.Repeat("lorem ipsum dolor ", 20)) + "LASTWORD";

    private static readonly string TallText = string.Join("\n", Enumerable.Range(1, 120).Select(i => $"row{i}x"));

    private static byte[] Build(Func<PdfDocumentBuilder, PdfDocumentBuilder> add) =>
        add(PdfDocumentBuilder.Create()).SaveToBytes();

    private static IReadOnlyList<MutoolStextOracle.Word> Words(byte[] pdf, int page = 1) =>
        MutoolStextOracle.Words(pdf, page, PageHeight);

    private static MutoolStextOracle.Word Word(byte[] pdf, string text, int page = 1) =>
        Words(pdf, page).Single(word => word.Text == text);

    private static int PageCount(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return document.PageCount;
    }

    /// <summary>Every page's words, after checking that none lies outside the margins.</summary>
    private static List<string> WordsInsideMargins(byte[] pdf)
    {
        var all = new List<string>();
        for (int page = 1; page <= PageCount(pdf); page++)
        {
            foreach (var word in Words(pdf, page))
            {
                word.Left.Should().BeGreaterThan(Margin - 1, $"'{word.Text}' on page {page}");
                word.Right.Should().BeLessThan(RightEdge + 1, $"'{word.Text}' on page {page}");
                word.Bottom.Should().BeGreaterThan(Margin - 4, $"'{word.Text}' on page {page}");
                word.Top.Should().BeLessThan(PageHeight - Margin + 6, $"'{word.Text}' on page {page}");
                all.Add(word.Text);
            }
        }
        return all;
    }

    private static string Content(byte[] pdf, int page = 1)
    {
        using var document = PdfDocument.Open(pdf);
        return Encoding.Latin1.GetString(document.GetPage(page).GetContentStreamBytes());
    }

    private static T Field<T>(byte[] pdf, string name, Func<PdfField, T> read)
    {
        using var document = PdfDocument.Open(pdf);
        return read(document.GetAcroForm()!.FindField(name)!);
    }

    private static string RunTool(string tool, byte[] pdf, params string[] arguments)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-builder-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            var start = new ProcessStartInfo(tool)
            {
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
                UseShellExecute = false,
            };
            foreach (var argument in arguments.Append(path)) start.ArgumentList.Add(argument);
            Process? process = null;
            try { process = Process.Start(start); }
            catch (System.ComponentModel.Win32Exception) { /* not installed */ }
            OracleTools.Require(process is not null, $"{tool} is not on PATH");
            using (process)
            {
                var output = process.StandardOutput.ReadToEnd();
                process.WaitForExit(30_000).Should().BeTrue();
                process.ExitCode.Should().Be(0, output);
                return output;
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ── text ─────────────────────────────────────────────────────────────

    [Fact]
    public void Paragraph_IsWrappedInsideTheMarginsAndKeepsEveryWord()
    {
        var words = Enumerable.Range(1, 1500).Select(i => $"w{i}").ToList();
        var pdf = Build(b => b.Paragraph(string.Join(" ", words)));

        PageCount(pdf).Should().BeGreaterThan(1);
        WordsInsideMargins(pdf).Should().Equal(words);
    }

    [Fact]
    public void Alignment_PlacesTextAtTheLeftCenterAndRight()
    {
        var pdf = Build(b => b
            .Paragraph("left")
            .Paragraph("center", TextStyle.Body.WithAlignment(TextAlignment.Center))
            .Paragraph("right", TextStyle.Body.WithAlignment(TextAlignment.Right)));

        Word(pdf, "left").Left.Should().BeApproximately(Margin, 1);
        var center = Word(pdf, "center");
        ((center.Left + center.Right) / 2).Should().BeApproximately(306, 1);
        Word(pdf, "right").Right.Should().BeApproximately(RightEdge, 1);
    }

    [Fact]
    public void Headings_GetSmallerWithTheLevel()
    {
        var pdf = Build(b => b.Heading("One", 1).Heading("Two", 2).Heading("Three", 3).Heading("Four", 4));

        new[] { "One", "Two", "Three", "Four" }
            .Select(text => Word(pdf, text)).Select(word => word.Top - word.Bottom)
            .Should().BeInDescendingOrder().And.OnlyHaveUniqueItems();
    }

    [Fact]
    public void TextStyle_SetsColorAndFont()
    {
        var pdf = Build(b => b
            .Paragraph("red", TextStyle.Body.WithColor(PdfColor.Red))
            .Paragraph("serif", new TextStyle { Family = FontFamily.Serif, Bold = true, Italic = true })
            .Paragraph("mono", new TextStyle { Family = FontFamily.Monospace }));

        Content(pdf).Should().MatchRegex(@"\b1(\.0+)? 0(\.0+)? 0(\.0+)? rg\b");
        RunTool("pdffonts", pdf).Should().Contain("Helvetica").And.Contain("Times-BoldItalic").And.Contain("Courier");
    }

    [Fact]
    public void EmbeddedDefaultFont_WritesOtherScriptsEverywhere()
    {
        var font = PdfFont.FromTrueType(TestFontFixtures.LoadDejaVuSansBytes(), 11);
        var pdf = Build(b => b.DefaultFont(font)
            .Heading("Заголовок").Paragraph("Ελληνικά").BulletList(["Пункт"]).KeyValue("Ключ", "Значение")
            .Table([["Ячейка"]]).CheckBox("Согласен").TextField("Имя")
            .FillableTable(["Столбец"], [new FillableTableRow("Строка", [new FillableTableCell("cell")])]));

        WordsInsideMargins(pdf).Should().Contain(
            ["Заголовок", "Ελληνικά", "Пункт", "Ключ", "Значение", "Ячейка", "Согласен", "Имя", "Столбец", "Строка"]);
    }

    [Fact]
    public void Tab_SeparatesWords() =>
        WordsInsideMargins(Build(b => b.Paragraph("one\ttwo"))).Should().Equal("one", "two");

    // ── spacing and direct drawing ───────────────────────────────────────

    [Fact]
    public void Spacer_MovesTheNextTextDownByItsPoints()
    {
        double without = Word(Build(b => b.Paragraph("a").Paragraph("b")), "b").Top;
        double with = Word(Build(b => b.Paragraph("a").Spacer(40).Paragraph("b")), "b").Top;

        (without - with).Should().BeApproximately(40, 0.1);
    }

    [Fact]
    public void HorizontalRule_IsDrawnAcrossTheColumnInItsColorAndThickness()
    {
        var content = Content(Build(b => b.HorizontalRule(3, PdfColor.Blue)));

        content.Should().MatchRegex(@"\b3(\.0+)? w\b").And.MatchRegex(@"\b0(\.0+)? 0(\.0+)? 1(\.0+)? RG\b");
        content.Should().MatchRegex(@"\b72(\.0+)? \S+ m\s+540(\.0+)? \S+ l\b");
    }

    [Fact]
    public void Custom_IsToldWhereItMayDraw()
    {
        LayoutContext first = default, second = default;
        var pdf = Build(b => b.Custom((_, context) => first = context).Spacer(100).Custom((g, context) =>
        {
            second = context;
            g.DrawString("here", PdfFont.Helvetica(10), PdfBrush.Black, context.Left, context.Top);
        }));

        first.Should().Be(new LayoutContext(Margin, PageHeight - Margin, 468, 648, 1));
        second.Should().Be(first with { Top = first.Top - 100, RemainingHeight = 548 });
        Word(pdf, "here").Left.Should().BeApproximately(Margin, 1);
    }

    [Fact]
    public void PageCount_CountsPagesAsTheyAreAdded()
    {
        var builder = PdfDocumentBuilder.Create();
        builder.PageCount.Should().Be(0);
        builder.Paragraph("a").PageCount.Should().Be(1);
        builder.PageBreak().PageCount.Should().Be(2);
    }

    // ── key/value rows, tables and lists ─────────────────────────────────

    [Theory]
    [InlineData(0.5, 0.5)]
    [InlineData(0, 0.1)]
    [InlineData(2, 0.9)]
    public void KeyValue_LabelWidthPlacesTheValue(double labelWidth, double share)
    {
        var pdf = Build(b => b.KeyValue("K", "V", labelWidth));

        (Word(pdf, "V").Left - Word(pdf, "K").Left).Should().BeApproximately(468 * share, 1);
    }

    [Fact]
    public void Table_ColumnWeightsPlaceTheColumns()
    {
        var pdf = Build(b => b.Table([["a", "b", "c"]], columnWeights: [2, 1, 1]));

        double a = Word(pdf, "a").Left;
        (Word(pdf, "b").Left - a).Should().BeApproximately(234, 1);
        (Word(pdf, "c").Left - a).Should().BeApproximately(351, 1);
    }

    [Fact]
    public void Table_DrawsBordersOnlyWithGridLines()
    {
        Content(Build(b => b.Table([["a"]]))).Should().MatchRegex(@"\bre\b");
        Content(Build(b => b.Table([["a"]], gridLines: false))).Should().NotMatchRegex(@"\bre\b");
    }

    [Fact]
    public void Table_HeaderRowIsBold()
    {
        RunTool("pdffonts", Build(b => b.Table([["a"]], headerRow: true))).Should().Contain("Helvetica-Bold");
        RunTool("pdffonts", Build(b => b.Table([["a"]]))).Should().NotContain("Helvetica-Bold");
    }

    [Fact]
    public void Table_KeepsTheCellsOfRowsWithDifferentLengths() =>
        WordsInsideMargins(Build(b => b.Table([["a"], ["b", "c", "d"], ["e", "f"]])))
            .Should().BeEquivalentTo("a", "b", "c", "d", "e", "f");

    [Fact]
    public void TableRow_TallerThanAPage_ContinuesOnTheNextPages()
    {
        var pdf = Build(b => b.Paragraph("before").Table([["cell", TallText]]).Paragraph("after"));

        PageCount(pdf).Should().BeGreaterThan(2);
        WordsInsideMargins(pdf).Should().BeEquivalentTo([.. TallText.Split('\n'), "before", "cell", "after"]);
    }

    [Fact]
    public void KeyValue_TallerThanAPage_ContinuesOnTheNextPages() =>
        WordsInsideMargins(Build(b => b.KeyValue("Key", TallText)))
            .Should().BeEquivalentTo([.. TallText.Split('\n'), "Key"]);

    [Fact]
    public void BulletList_UsesTheGivenBullet() =>
        WordsInsideMargins(Build(b => b.BulletList(["first", "second"], bullet: "-")))
            .Should().Equal("-", "first", "-", "second");

    [Fact]
    public void NumberedList_WideNumbersStayApartFromTheText()
    {
        var pdf = Build(b => b.NumberedList(
            Enumerable.Range(1, 120).Select(i => $"item{i}"), TextStyle.Body.WithSize(16)));

        WordsInsideMargins(pdf).Should().Equal(Enumerable.Range(1, 120).SelectMany(i => new[] { $"{i}.", $"item{i}" }));
    }

    // ── form fields ──────────────────────────────────────────────────────

    [Fact]
    public void TextField_WritesItsOptions()
    {
        var pdf = Build(b => b
            .TextField("Name", "name", required: true, defaultValue: "Ada", tooltip: "Your name", maxLength: 40)
            .TextField("Notes", "notes", multiline: true, lines: 5)
            .TextField("Code", "code", maxLength: 6, comb: true));

        Field(pdf, "name", f => (f.Value, f.Tooltip, f.IsRequired, f.IsMultiline, MaxLength(f)))
            .Should().Be(("Ada", "Your name", true, false, 40));
        Field(pdf, "notes", f => (f.Tooltip, f.IsRequired, f.IsMultiline)).Should().Be(("Notes", false, true));
        Field(pdf, "code", f => (MaxLength(f), (f.Flags & (1 << 24)) != 0)).Should().Be((6, true));
        Field(pdf, "notes", f => f.Rect!.Value.Height)
            .Should().BeGreaterThan(3 * Field(pdf, "name", f => f.Rect!.Value.Height));

        static int MaxLength(PdfField field) => (int)((PdfInteger)field.RawDictionary.GetOptional("MaxLen")!).Value;
    }

    [Fact]
    public void DateField_NamesItsFormat()
    {
        var pdf = Build(b => b.DateField("Born", "born", format: "dd.mm.yyyy", required: true));

        Field(pdf, "born", f => (f.Tooltip, f.IsRequired)).Should().Be(("Born (dd.mm.yyyy)", true));
        RunTool("qpdf", pdf, "--qdf", "--object-streams=disable", "--check").Should().NotContain("WARNING");
        using var document = PdfDocument.Open(pdf);
        var actions = (PdfDictionary)document.Resolve(
            document.GetAcroForm()!.FindField("born")!.RawDictionary.GetOptional("AA")!);
        var format = (PdfDictionary)document.Resolve(actions.GetOptional("F")!);
        format.GetDirectStringOrNull("JS").Should().Contain("dd.mm.yyyy");
    }

    [Fact]
    public void CheckBoxAndDropdown_WriteTheirValues()
    {
        var pdf = Build(b => b
            .CheckBox("On", "on", checkedByDefault: true).CheckBox("Off", "off")
            .Dropdown("Tier", ["Basic", "Pro"], "tier", defaultValue: "Pro"));

        Field(pdf, "on", f => f.RawDictionary.GetDirectNameOrNull("AS")).Should().NotBe("Off");
        Field(pdf, "off", f => f.RawDictionary.GetDirectNameOrNull("AS")).Should().Be("Off");
        Field(pdf, "tier", f => (f.Value, f.IsComboBox)).Should().Be(("Pro", true));
        Field(pdf, "tier", f => f.Options).Should().Equal("Basic", "Pro");
        Words(pdf).Select(word => word.Text).Should().Contain("Pro", "other readers show the chosen value");
    }

    [Fact]
    public void CheckBox_LongLabelWrapsBesideTheBox()
    {
        var pdf = Build(b => b.CheckBox(LongLabel, "agree").Paragraph("after"));

        WordsInsideMargins(pdf).Should().ContainInOrder("lorem", "LASTWORD", "after");
        double boxRight = Field(pdf, "agree", f => f.Rect!.Value.Right);
        Words(pdf).Where(word => word.Text != "after").Should().OnlyContain(word => word.Left > boxRight);
    }

    [Fact]
    public void FieldLabel_StaysOnThePageOfItsBox()
    {
        for (int space = 600; space <= 645; space += 5)
        {
            var pdf = Build(b => b.Spacer(space).TextField("Label", "field"));
            int page = Field(pdf, "field", f => f.PageNumber)!.Value;
            var box = Field(pdf, "field", f => f.Rect)!.Value;

            Word(pdf, "Label", page).Bottom.Should().BeGreaterThan(box.Top - 4, $"after a gap of {space}");
            box.Bottom.Should().BeGreaterThanOrEqualTo(Margin);
        }
    }

    [Fact]
    public void TextField_TallerThanAPage_IsCutToThePage()
    {
        var pdf = Build(b => b.TextField("Notes", "notes", multiline: true, lines: 80).Paragraph("after"));

        Field(pdf, "notes", f => f.Rect!.Value.Bottom).Should().BeGreaterThanOrEqualTo(Margin - 0.01);
        WordsInsideMargins(pdf).Should().Equal("Notes", "after");
    }

    [Fact]
    public void AutomaticFieldName_AvoidsANameInUse()
    {
        using var document = PdfDocument.Open(Build(b => b.TextField("A", "text_1").TextField("B")));

        document.GetAcroForm()!.Fields.Select(f => f.FullName).Should().HaveCount(2).And.OnlyHaveUniqueItems();
    }

    [Fact]
    public void FillableTable_WrapsLongRowLabelsAndNamesFieldsAfterTheirCell()
    {
        var pdf = Build(b => b.FillableTable(["Amount"],
        [
            new FillableTableRow(LongLabel, [new FillableTableCell("long")]),
            new FillableTableRow("Rent", [new FillableTableCell("rent", Value: "900", Tooltip: "Monthly rent")]),
            new FillableTableRow("Food", [new FillableTableCell("food")]),
        ]));

        WordsInsideMargins(pdf).Should().Contain(["LASTWORD", "Rent", "Food", "900"]);
        Field(pdf, "rent", f => (f.Value, f.Tooltip)).Should().Be(("900", "Monthly rent"));
        Field(pdf, "food", f => f.Tooltip).Should().Be("Food, Amount");
        Words(pdf).Where(w => w.Text == "lorem").Max(w => w.Right)
            .Should().BeLessThan(Field(pdf, "long", f => f.Rect!.Value.Left));
    }

    // ── metadata and saving ──────────────────────────────────────────────

    [Fact]
    public void Metadata_IsReadByPoppler()
    {
        var info = RunTool("pdfinfo", Build(b => b
            .Title("Rapport (été) \\ 1").Author("Žofie Łuk").Subject("主题").Keywords("a, b").Language("fr-CA")
            .Paragraph("x")), "-enc", "UTF-8");

        info.Should().MatchRegex(@"Title:\s+Rapport \(été\) \\ 1").And.MatchRegex(@"Author:\s+Žofie Łuk")
            .And.MatchRegex(@"Subject:\s+主题").And.MatchRegex(@"Keywords:\s+a, b");
    }

    [Fact]
    public void SaveToFileAndStream_WriteWhatSaveToBytesWrites()
    {
        static PdfDocumentBuilder Sample() => PdfDocumentBuilder.Create().Heading("Saved").TextField("Name", "name");
        var path = Path.Combine(Path.GetTempPath(), $"excise-builder-{Guid.NewGuid():N}.pdf");
        try
        {
            Sample().Save(path);
            using var stream = new MemoryStream();
            Sample().Save(stream);

            foreach (var pdf in new[] { File.ReadAllBytes(path), stream.ToArray(), Sample().SaveToBytes() })
            {
                RunTool("qpdf", pdf, "--check").Should().Contain("No syntax or stream encoding errors");
                Words(pdf).Select(word => word.Text).Should().Equal("Saved", "Name");
                Field(pdf, "name", f => f.PageNumber).Should().Be(1);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ContentAddedAfterASave_IsInTheNextOne(bool tagged)
    {
        var builder = PdfDocumentBuilder.Create();
        if (tagged) builder.Tagged();
        var first = builder.Paragraph("one").SaveToBytes();
        var second = builder.Paragraph("two").PageBreak().Paragraph("three").SaveToBytes();

        WordsInsideMargins(first).Should().Equal("one");
        WordsInsideMargins(second).Should().Equal("one", "two", "three");
        RunTool("qpdf", second, "--check").Should().Contain("No syntax or stream encoding errors");
        if (tagged)
        {
            RunTool("pdfinfo", second, "-struct-text").Should().Contain("one").And.Contain("two").And.Contain("three");
        }
    }

    [Fact]
    public void FillableTable_RowLabelsAreHeadersOfTheirRow()
    {
        var pdf = Build(b => b.Tagged().FillableTable(["Amount"],
            [new FillableTableRow("Rent", [new FillableTableCell("rent")])]));

        RunTool("pdfinfo", pdf, "-struct").Should().MatchRegex(@"(?s)/Scope /Column.*/Scope /Row");
    }
}
