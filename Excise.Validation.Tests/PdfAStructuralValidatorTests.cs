using System.Linq;
using AwesomeAssertions;
using Excise.Authoring;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Objects.Primitives;
using Excise.TestSupport.Fixtures;
using Xunit;

namespace Excise.Validation.Tests;

/// <summary>
/// Verifies <see cref="PdfAStructuralValidator"/> against excise's own PDF/A
/// emitter: what <see cref="PdfDocumentBuilder.PdfA"/> writes must round-trip
/// (save → reparse) as structurally conformant, and a document missing a marker
/// must be flagged.
/// </summary>
public class PdfAStructuralValidatorTests
{
    private static byte[] EmitPdfA(PdfAConformance conformance)
    {
        var font = PdfFont.FromTrueType(TestFontFixtures.LoadDejaVuSansBytes(), 11);
        return PdfDocumentBuilder.Create()
            .Language("en-US").Title("Archival Test").DefaultFont(font)
            .PdfA(conformance)
            .Heading("Archival Test")
            .Paragraph("Body text with unicode: café.")
            .SaveToBytes();
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA1B)]
    [InlineData(PdfAConformance.PdfA2B)]
    public void EmittedPdfA_RoundTrips_AsStructurallyConformant(PdfAConformance conformance)
    {
        var doc = PdfDocument.Open(EmitPdfA(conformance));
        var report = PdfAStructuralValidator.Validate(doc, conformance);

        report.CheckedSubsetConformant.Should().BeTrue(
            "excise's own PDF/A output must carry the required document-level markers. Report:\n" + report);
        Status(report, "A-XmpPdfaId").Should().Be(RuleStatus.Pass);
        Status(report, "A-OutputIntent").Should().Be(RuleStatus.Pass);
        Status(report, "A-TrailerId").Should().Be(RuleStatus.Pass);
        report.UncoveredCheckpoints.Should().NotBeEmpty();
    }

    [Fact]
    public void WrongPartNumber_IsFlagged()
    {
        // A file emitted as PDF/A-2 checked against the -1 expectation must fail
        // the pdfaid part rule.
        var doc = PdfDocument.Open(EmitPdfA(PdfAConformance.PdfA2B));
        Status(PdfAStructuralValidator.Validate(doc, PdfAConformance.PdfA1B), "A-XmpPdfaId")
            .Should().Be(RuleStatus.Fail);
    }

    [Fact]
    public void MissingOutputIntent_IsFlagged()
    {
        var doc = PdfDocument.Open(EmitPdfA(PdfAConformance.PdfA2B));
        doc.Catalog.Remove("OutputIntents");
        var report = PdfAStructuralValidator.Validate(doc, PdfAConformance.PdfA2B);
        Status(report, "A-OutputIntent").Should().Be(RuleStatus.Fail);
        report.CheckedSubsetConformant.Should().BeFalse();
    }

    [Fact]
    public void IccV4DestOutputProfile_FailsPdfA1_ButNotPdfA2()
    {
        // ICC v4 is barred by ISO 19005-1 §6.2.2 only; 19005-2 (PDF 1.7) allows it.
        var doc = PdfDocument.Open(EmitPdfA(PdfAConformance.PdfA2B));
        var intents = (Excise.Objects.Primitives.PdfArray)doc.Resolve(doc.Catalog.GetOptional("OutputIntents")!);
        var oi = (Excise.Objects.Primitives.PdfDictionary)doc.Resolve(intents[0]);
        var profile = (Excise.Objects.Primitives.PdfStream)doc.Resolve(oi.GetOptional("DestOutputProfile")!);
        profile.DecodedData[8] = 4;

        Status(PdfAStructuralValidator.Validate(doc, PdfAConformance.PdfA1B), "A-OutputIntent")
            .Should().Be(RuleStatus.Fail, "the edit took effect and -1 bars ICC v4");
        Status(PdfAStructuralValidator.Validate(doc, PdfAConformance.PdfA2B), "A-OutputIntent")
            .Should().Be(RuleStatus.Pass);
    }

    private static RuleStatus Status(ValidationReport report, string ruleId) =>
        report.Results.Single(r => r.RuleId == ruleId).Status;
}
