using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Xfa;
using Excise.TestSupport;

namespace Excise.Core.Tests.Xfa;

/// <summary>#2633: a formula may set the color of a field's or label's text, as Ontario's standard lease does.</summary>
public class XfaScriptTextColorTests
{
    private const string Blue = "0 0 1 rg";

    private static string Field(string name, string script, string activity = "initialize", string font = "")
        => $"<field name=\"{name}\" w=\"3in\" h=\"0.4in\"><ui><textEdit/></ui><font typeface=\"Arial\">{font}</font>"
            + $"<caption reserve=\"1in\"><value><text>Rent</text></value></caption>"
            + $"<event activity=\"{activity}\"><script>{script}</script></event></field>";

    private static (string Content, XfaLayoutResult Result) LayOut(string body)
    {
        using var document = PdfDocument.Open(XfaTestForms.BuildPdf(XfaTestForms.Template(body), XfaTestForms.Data("<A>12</A>")));
        var result = document.ApplyXfaLayout(null, TestContext.Current.CancellationToken);
        result.Status.Should().Be(XfaLayoutStatus.LaidOut, result.FailureReason);
        return (System.Text.Encoding.Latin1.GetString(document.GetPage(1).GetContentStreamBytes()), result);
    }

    [Theory]
    [InlineData("$.font.fill.color.value = \"0,0,255\"")]
    [InlineData("A.fontColor = \"0,0,255\"")]
    public void AScript_ColorsTheText(string script)
    {
        var (content, result) = LayOut(Field("A", script) + Field("B", "$.rawValue = 1"));

        result.ScriptFailures.Should().BeEmpty();
        content.Split('\n').Count(l => l == Blue).Should().Be(1, "only A's caption is on the page in blue, not B's");
    }

    [Fact]
    public void AScript_CanReadTheColor()
    {
        var (_, result) = LayOut(
            Field("A", "$.rawValue = $.font.fill.color.value", font: "<fill><color value=\"255,0,0\"/></fill>"));

        result.ScriptFailures.Should().BeEmpty();
        result.Fields.Single(f => f.Name == "A").Value.Should().Be("255,0,0");
    }

    [Theory]
    [InlineData("$.font.fill.color.value = \"blue\"")]
    [InlineData("$.font.typeface = \"Arial\"")]
    [InlineData("$.font.fill.presence = \"hidden\"")]
    [InlineData("$.border.fill.color.value = \"0,0,255\"")]
    public void AnythingElse_IsStillRefusedAndReported(string script)
    {
        var (content, result) = LayOut(Field("A", script));

        result.ScriptFailures.Should().ContainSingle();
        content.Should().NotContain(Blue);
    }

    [Fact]
    public void AScriptThatFails_LeavesTheColorAsItWas()
    {
        var (content, result) = LayOut(Field("A", "$.fontColor = \"0,0,255\"\n $.assist = 1"));

        result.ScriptFailures.Should().ContainSingle();
        content.Should().NotContain(Blue);
    }
}
