using System.Linq;
using AwesomeAssertions;
using Excise.Core.Redaction.Recovery;
using Excise.TestSupport;
using Xunit;
using static Excise.Core.Redaction.Recovery.RecoveryFindingClassifier;

namespace Excise.Core.Tests.Redaction.Recovery;

/// <summary>
/// #1669: what programs write around a page in files that nobody redacted, each beside the text it must not be taken for.
/// </summary>
public sealed class OrdinaryCarriersTests
{
    [Theory]
    [InlineData("/Span << /ActualText <FEFF00AD> >> BDC", "")]                      // a soft hyphen
    [InlineData("/Span << /ActualText (;) >> BDC", "")]
    [InlineData("/Span << /ActualText (Margaret Holloway) >> BDC", "Margaret Holloway")]
    [InlineData("/Figure << /Title (Fig10 v2.eps) /Author (USGAO) /Creator (Illustrator) >> BDC", "")]
    [InlineData("/Figure << /Alt (Margaret Holloway) >> BDC", "Margaret Holloway")]
    public void TextAroundAPicture(string tag, string leftBehind) =>
        Failed(Page(content: $"{tag} 0 0 10 10 re f EMC")).Should().Equal(Words(leftBehind));

    [Theory]
    [InlineData("https://example.com/a", "https://example.com/a", "")]
    [InlineData("https://example.com/a", "Letter to Margaret Holloway", "Letter to Margaret Holloway")]
    public void TheDescriptionOfALink_CountsUnlessItIsTheAddress(string address, string description, string leftBehind) =>
        Failed(Page(annotation: $"/Subtype /Link /Contents ({description}) /A << /S /URI /URI ({address}) >>"))
            .Should().Equal(Words(leftBehind));

    [Theory]
    [InlineData("% DSBlank", "")]                                                   // Acrobat's empty signature layer
    [InlineData("% Margaret Holloway", "Margaret Holloway")]
    public void AComment_CountsUnlessAcrobatWroteIt(string content, string leftBehind) =>
        Failed(Page(content: content + "\n")).Select(text => text.Trim()).Should().Equal(Words(leftBehind));

    [Theory]
    [InlineData("Standard.joboptions", "")]
    [InlineData("Holloway.txt", "Holloway.txt")]
    public void TheNameOfAnAttachment_CountsUnlessItIsDistillersSettings(string name, string leftBehind) =>
        Failed(Page(catalog: $"/Names << /EmbeddedFiles << /Names [({name}) << /Type /Filespec /F ({name}) >>] >> >>"))
            .Distinct().Should().Equal(Words(leftBehind));

    [Fact]
    public void TextWithJoinersBetweenItsLetters_IsTheTextOnThePage()
    {
        var joined = string.Concat("Holloway".Select(c => "2060" + ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)));

        Failed(Page(content: "BT /F1 12 Tf 100 700 Td (Margaret Holloway) Tj ET", annotation: $"/Subtype /Link /Contents <FEFF{joined}>"))
            .Should().BeEmpty();
        Failed(Page(content: "BT /F1 12 Tf 100 700 Td (Margaret) Tj ET", annotation: $"/Subtype /Link /Contents <FEFF{joined}>"))
            .Should().ContainSingle();
    }

    [Fact]
    public void SettingsAndMetadataOfAnXfaForm_DoNotCount_AndItsDataDoes()
    {
        const string xdp = """
            <xdp:xdp xmlns:xdp="http://ns.adobe.com/xdp/">
              <config xmlns="http://www.xfa.org/schema/xci/3.0/"><present><destination>pdf</destination></present></config>
              <localeSet xmlns="http://www.xfa.org/schema/xfa-locale-set/2.7/"><locale><era>AD</era></locale></localeSet>
              <x:xmpmeta xmlns:x="adobe:ns:meta/"><CreatorTool>LiveCycle</CreatorTool></x:xmpmeta>
              <xfa:datasets xmlns:xfa="http://www.xfa.org/schema/xfa-data/1.0/"><xfa:data><form1>
                <name>Margaret Holloway</name><desc>Her claim</desc><config>Her setup</config>
              </form1></xfa:data></xfa:datasets>
            </xdp:xdp>
            """;

        var report = Scan(Page(catalog: "/AcroForm << /Fields [] /XFA 6 0 R >>", extra: RawPdf.Stream(xdp)));

        report.AllFindings.Where(f => f.Channel == RecoveryScanner.Channels.Xfa && IndicatesAFailedRedaction(Classify(f)))
            .Select(f => f.Text).Should().BeEquivalentTo("Margaret Holloway", "Her claim", "Her setup");
        report.AllFindings.Should().Contain(f => f.Text == "LiveCycle", "metadata is listed")
            .And.NotContain(f => f.Text == "AD" || f.Text == "pdf");
    }

    private static string[] Words(string text) => text.Length == 0 ? [] : [text];

    /// <summary>The texts that count as left behind, each once.</summary>
    private static string[] Failed(byte[] pdf) =>
        Scan(pdf).AllFindings.Where(f => f.Confidence == RecoveryConfidence.Certain && IndicatesAFailedRedaction(Classify(f)))
            .Select(f => f.Text!).Distinct().ToArray();

    private static RecoveryReport Scan(byte[] pdf) => RecoveryScanner.Scan(pdf, TestContext.Current.CancellationToken);

    private static byte[] Page(string content = "", string annotation = "", string catalog = "", string? extra = null) =>
        RawPdf.FromObjects(new[]
        {
            $"<< /Type /Catalog /Pages 2 0 R {catalog} >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> "
                + (annotation.Length == 0 ? "" : $"/Annots [<< /Type /Annot /Rect [10 10 90 30] {annotation} >>]") + " >>",
            RawPdf.Stream(content),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        }.Concat(extra == null ? [] : new[] { extra }));
}
