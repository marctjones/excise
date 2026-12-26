using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Xfa;
using Excise.TestSupport;

namespace Excise.Core.Tests.Xfa;

/// <summary>
/// #2633: a calculation may label the form's data through <c>$record</c>, as the US urgent care
/// insurance application does. Event scripts still cannot reach <c>$record</c>, and <c>execEvent</c> stays out.
/// </summary>
public class XfaScriptRecordTests
{
    private static string Field(string name, string script) =>
        $"<field name=\"{name}\" w=\"3in\" h=\"0.3in\"><ui><textEdit/></ui>"
        + $"<event activity=\"initialize\"><script>{script}</script></event></field>";

    private static (PdfDocument Document, XfaLayoutResult Result) LayOut(string body, string data)
    {
        var document = PdfDocument.Open(XfaTestForms.BuildPdf(XfaTestForms.Template(body), XfaTestForms.Data(data)));
        var result = document.ApplyXfaLayout(cancellationToken: TestContext.Current.CancellationToken);
        result.Status.Should().Be(XfaLayoutStatus.LaidOut, result.FailureReason);
        return (document, result);
    }

    [Fact]
    public void AFormula_LabelsADataNode()
    {
        var (document, result) = LayOut(
            Field("A", "$record.Party.typeName = \"namedInsured\"\n$record.Party.Purpose = \"mailing\"\n$.rawValue = $record.Party.typeName"),
            "<Party><Purpose></Purpose></Party>");
        using (document)
        {
            result.ScriptFailures.Should().BeEmpty();
            result.Fields.Single(f => f.Name == "A").Value.Should().Be("namedInsured");
        }
    }

    [Theory]
    [InlineData("$.rawValue = B.execEvent(\"click\")")]
    [InlineData("$record.Missing.typeName = \"x\"")]
    public void AnythingElse_IsStillRefusedAndReported(string script)
    {
        var (document, result) = LayOut(Field("A", script) + "<field name=\"B\" w=\"3in\" h=\"0.3in\"><ui><textEdit/></ui></field>",
            "<Party></Party>");
        using (document)
        {
            result.ScriptFailures.Should().ContainSingle();
        }
    }
}
