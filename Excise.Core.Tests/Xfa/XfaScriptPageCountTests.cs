using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Xfa;
using Excise.TestSupport;

namespace Excise.Core.Tests.Xfa;

/// <summary>#2633: a formula may ask how many pages the form takes, as India's LLP Form 1 and MGT-14 do.</summary>
public class XfaScriptPageCountTests
{
    private const string Count = "<calculate><script>$.rawValue = xfa.layout.pageCount()</script></calculate>";

    private static string Field(string name, string height, string script = "") =>
        $"<field name=\"{name}\" w=\"3in\" h=\"{height}\"><ui><textEdit/></ui><font typeface=\"Arial\"/>{script}</field>";

    private static XfaLayoutResult LayOut(PdfDocument document)
    {
        var result = document.ApplyXfaLayout(null, TestContext.Current.CancellationToken);
        result.Status.Should().Be(XfaLayoutStatus.LaidOut, result.FailureReason);
        return result;
    }

    private static PdfDocument Open(string body) =>
        PdfDocument.Open(XfaTestForms.BuildPdf(XfaTestForms.Template(body), XfaTestForms.Data("<A>1</A>")));

    [Fact]
    public void AFormula_GetsThePagesTheFormTakes()
    {
        // Three fields of six inches: one on each page. The file's own page is a single "please wait" page.
        using var document = Open(Field("P", "0.3in", Count) + Field("X", "6in") + Field("Y", "6in") + Field("Z", "6in"));

        var result = LayOut(document);

        result.ScriptFailures.Should().BeEmpty();
        document.PageCount.Should().Be(3);
        result.Fields.Single(f => f.Name == "P").Value.Should().Be("3");
        result.ScriptsRun["calculate"].Should().Be(2, "only the last layout is reported: the pass that sets it and the one that finds it settled");
    }

    [Fact]
    public void AfterAnEntryThatAddsAPage_TheCountIsRight()
    {
        using var document = Open(Field("P", "0.3in", Count)
            + "<field name=\"A\" w=\"3in\" h=\"0.3in\"><ui><textEdit/></ui><font typeface=\"Arial\"/></field>"
            + Field("X", "6in")
            + "<subform name=\"More\" layout=\"tb\"><calculate><script>if (A == \"2\") then $.presence = \"visible\" else $.presence = \"hidden\" endif</script></calculate>"
            + Field("Y", "6in") + "</subform>");
        LayOut(document).Fields.Single(f => f.Name == "P").Value.Should().Be("1");

        document.GetAcroForm()!.FindField("form1[0].A[0]")!.SetValue("2");

        document.PageCount.Should().Be(2);
        document.GetAcroForm()!.FindField("form1[0].P[0]")!.Value.Should().Be("2");
    }

    [Fact]
    public void AFormWhoseLengthDependsOnTheCount_StopsAndSaysSo()
    {
        // One page long it asks for two, two pages long for one.
        using var document = Open("<subform name=\"More\" layout=\"tb\"><calculate><script>if (xfa.layout.pageCount() == 1) then $.presence = \"visible\" else $.presence = \"hidden\" endif</script></calculate>"
            + Field("Y", "6in") + "</subform>" + Field("X", "6in"));

        LayOut(document).Omissions.Should().ContainSingle(n => n.StartsWith("Form scripts: the number of pages was still changing"));
    }

    [Theory]
    [InlineData("xfa.layout.page($)")]
    [InlineData("xfa.layout.relayout()")]
    [InlineData("xfa.layout.pageCount(1)")]
    [InlineData("xfa.host.pageCount()")]
    [InlineData("B.selectAll(\"click\")")]
    [InlineData("$.pageCount()")]
    public void AnythingElse_IsStillRefusedAndReported(string script)
    {
        using var document = Open(Field("A", "0.3in", $"<calculate><script>$.rawValue = {script}</script></calculate>") + Field("B", "0.3in"));

        var result = LayOut(document);

        result.ScriptFailures.Should().ContainSingle();
        result.Fields.Single(f => f.Name == "A").Value.Should().Be("1");
    }
}
