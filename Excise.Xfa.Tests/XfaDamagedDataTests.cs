using Excise.Core.Text;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Xfa;
using Excise.TestSupport;

namespace Excise.Core.Tests.Xfa;

/// <summary>
/// #1824: a filled form must not be shown empty because its data is not quite XML. IRCC's IMM 1344
/// carries 18 bare ampersands in its datasets, which pdf.js reads as text.
/// </summary>
public class XfaDamagedDataTests
{
    private static readonly string Template = XfaTestForms.Template(
        "<field name=\"Company\" w=\"3in\" h=\"0.3in\"><ui><textEdit/></ui></field>"
        + "<field name=\"City\" w=\"3in\" h=\"0.3in\"><ui><textEdit/></ui></field>");

    private static (PdfDocument Document, XfaLayoutResult Result) LaidOut(string data, bool singleStream = false)
    {
        var document = PdfDocument.Open(XfaTestForms.BuildPdf(Template, data, singleStream: singleStream));
        var result = document.ApplyXfaLayout(cancellationToken: TestContext.Current.CancellationToken);
        result.Status.Should().Be(XfaLayoutStatus.LaidOut, result.FailureReason);
        return (document, result);
    }

    private static string? Value(XfaLayoutResult result, string name)
        => result.Fields.Single(f => f.SomPath == $"form1[0].{name}[0]").Value;

    [Theory]
    [InlineData("Smith & Sons", "Smith & Sons")]
    [InlineData("A&B", "A&B")]
    [InlineData("A&nbsp;B", "A&nbsp;B")]                 // undefined entity: pdf.js keeps it as written
    [InlineData("A &amp; B &#38; C & D", "A & B & C & D")] // real references still resolve
    [InlineData("ends with &", "ends with &")]
    public void BareAmpersandInTheData_KeepsEveryValue(string written, string expected)
    {
        foreach (var singleStream in new[] { false, true })
        {
            var (document, result) = LaidOut(
                XfaTestForms.Data($"<Company>{written}</Company><City>Brunswick</City>"), singleStream);
            using var _ = document;

            Value(result, "Company").Should().Be(expected);
            Value(result, "City").Should().Be("Brunswick", "one bad character must not cost the other fields");
            result.Omissions.Should().BeEmpty();
        }
    }

    [Fact]
    public void AmpersandsInCdataCommentsAndInstructions_AreLeftAsTheyAre()
    {
        XfaXmlCarrier.TryLoadXml(
            Encoding.UTF8.GetBytes("<a><!-- x & y --><?pi m & n?><s><![CDATA[p && q]]></s><t>r & s</t></a>"),
            out var xml, out _).Should().BeTrue();

        xml.Root!.Element("s")!.Value.Should().Be("p && q");
        xml.Root.Element("t")!.Value.Should().Be("r & s");
        xml.ToString().Should().Contain("<!-- x & y -->").And.Contain("<?pi m & n?>");
    }

    [Fact]
    public void ADtdStaysRefused_EvenWithABareAmpersand()
    {
        XfaXmlCarrier.TryLoadXml(
            Encoding.UTF8.GetBytes("<!DOCTYPE a [<!ENTITY e SYSTEM 'file:///etc/passwd'>]><a>x & y &e;</a>"),
            out _, out _).Should().BeFalse();
    }

    [Fact]
    public void DataThatCannotBeRead_IsReported()
    {
        var (document, result) = LaidOut(XfaTestForms.Data("<Company>Euler</Company><City>Basel</Town>"));
        using var _ = document;

        result.Omissions.Should().ContainSingle(o => o.Contains("not readable XML", StringComparison.Ordinal));
    }

    [Fact]
    public void AFill_WritesWellFormedDataAndKeepsTheOtherValues()
    {
        var (document, _) = LaidOut(XfaTestForms.Data("<Company>Smith & Sons</Company><City>Basel</City>"));
        using var open = document;
        document.GetAcroForm()!.FindField("form1[0].City[0]")!.SetValue("Berlin");

        using var saved = PdfDocument.Open(document.SaveToBytes());
        XfaPackets.TryRead(saved, out var packets, out var reason).Should().BeTrue(reason);
        packets!.DataRoot!.Element("Company")!.Value.Should().Be("Smith & Sons");
        packets.DataRoot.Element("City")!.Value.Should().Be("Berlin");
    }

    /// <summary>
    /// The redaction carrier reads through the same loader. A packet it could only report as unexamined
    /// is now scrubbed; the raw stream bytes are the oracle, not the loader.
    /// </summary>
    [Fact]
    public void ScrubTerms_ReachesADatasetsPacketWithABareAmpersand()
    {
        using var document = PdfDocument.Open(XfaTestForms.BuildPdf(
            Template, XfaTestForms.Data("<Company>Smith & Sons</Company><City>SECRETNAME</City>")));

        var result = XfaXmlCarrier.ScrubTerms(document, new[] { "SECRETNAME" }, new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact));

        result.Changed.Should().BeTrue();
        result.UnexaminedPacketCount.Should().Be(0);
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "SECRETNAME").Should().BeEmpty();
    }
}
