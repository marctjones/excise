using Excise.Core.Authoring;
using Excise.Core.Graphics;
using Excise.Core.Tests.Fixtures;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Authoring;

/// <summary>
/// What <see cref="PdfDocumentBuilder"/> writes conforms to PDF/UA-1 when tagged (#413) and to the
/// PDF/A level it declares, according to veraPDF.
/// </summary>
public class PdfUaConformanceTests
{
    private static readonly string TallText = string.Join("\n", Enumerable.Range(1, 120));

    private static PdfDocumentBuilder Accessible() => PdfDocumentBuilder.Create()
        .Tagged()
        .DefaultFont(PdfFont.FromTrueType(TestFontFixtures.LoadDejaVuSansBytes(), 11))
        .Language("en-US").Title("Accessible <Sample> & more");

    [Fact]
    public async Task TaggedBuilderOutput_IsPdfUa1Compliant()
    {
        // A representative accessible document exercising every tagged block.
        var pdf = Accessible()
            .Heading("Application Form", 1)
            .Paragraph("Please complete all required fields. Café résumé.")
            .Heading("Details", 2)
            .BulletList(["First point", "Second point"])
            .NumberedList(["Step one", "Step two"])
            .KeyValue("Name", "Ada Lovelace")
            .HorizontalRule()
            .Table([["Item", "Qty"], ["Widget", "3"]], headerRow: true)
            .TextField("Full name", "fullname", required: true)
            .DateField("Date", "date")
            .CheckBox("I agree to the terms", "agree")
            .Dropdown("Tier", ["Basic", "Pro"], "tier")
            .SaveToBytes();

        await VeraPdfOracle.ShouldAccept(pdf, "ua1");
    }

    [Fact]
    public async Task FillableTable_WithEmptyCellsAndNoTooltips_IsPdfUa1Compliant()
    {
        var pdf = Accessible()
            .Heading("Contacts")
            .FillableTable(["Phone", "Kind"],
            [
                new FillableTableRow("Имя", [new FillableTableCell("phone")]),
                new FillableTableRow("Second",
                [
                    new FillableTableCell("ok", FillableCellKind.CheckBox, "yes"),
                    new FillableTableCell("kind", FillableCellKind.Choice, "Home", ["Home", "Work"]),
                ]),
            ])
            .SaveToBytes();

        await VeraPdfOracle.ShouldAccept(pdf, "ua1");
    }

    [Fact]
    public async Task ContentOverSeveralPages_IsPdfUa1Compliant()
    {
        var pdf = Accessible()
            .Heading("Long")
            .NumberedList(Enumerable.Range(1, 120).Select(i => $"item {i}"))
            .Table([["h", "i"], ["a", TallText]], headerRow: true)
            .KeyValue("Key", TallText)
            .SaveToBytes();

        await VeraPdfOracle.ShouldAccept(pdf, "ua1");
    }

    [Fact]
    public async Task ContentAddedAfterASave_IsPdfUa1Compliant()
    {
        var builder = Accessible().Heading("First").Paragraph("one");
        builder.SaveToBytes();

        await VeraPdfOracle.ShouldAccept(builder.Paragraph("two").TextField("Name", "name").SaveToBytes(), "ua1");
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA1B, "1b")]
    [InlineData(PdfAConformance.PdfA2B, "2b")]
    public async Task TaggedPdfA_WithFullMetadata_ConformsToBothStandards(PdfAConformance level, string flavour)
    {
        var pdf = Accessible()
            .PdfA(level)
            .Author("Ada & Co").Subject("A <subject>").Keywords("one, two")
            .Heading("Title").Paragraph("Text").TextField("Name", "name")
            .SaveToBytes();

        await VeraPdfOracle.ShouldAccept(pdf, flavour);
        await VeraPdfOracle.ShouldAccept(pdf, "ua1");
    }
}
