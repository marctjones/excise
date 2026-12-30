using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Xfa;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Xfa;

/// <summary>
/// #2030 (XFA Phase 3 S3): the declarative validation hints of a generated field (XFA 3.3 p381-386).
/// CLAUDE.md rule 7: every spec default is pinned by a fixture that omits the attribute, because a
/// default excise guessed would turn every form's hints on or off at once.
/// </summary>
public sealed class XfaValidationTests
{
    private static PdfDocument Form(string fields)
    {
        var document = PdfDocument.Open(XfaTestForms.BuildPdf(
            XfaTestForms.Template(fields, layout: "position"), XfaTestForms.Data(string.Empty)));
        document.ApplyXfaLayout(cancellationToken: TestContext.Current.CancellationToken).Status.Should().Be(XfaLayoutStatus.LaidOut);
        return document;
    }

    private static string Field(string name, string inner)
        => $"<field name=\"{name}\" x=\"1in\" y=\"1in\" w=\"3in\" h=\"0.4in\"><ui><textEdit/></ui>{inner}</field>";

    private static XfaFieldEditInfo Info(PdfDocument document, string name)
        => document.GetAcroForm()!.FindField($"form1[0].{name}[0]")!.XfaEditInfo!;

    private static IReadOnlyList<string> Warnings(PdfDocument document, string name, string? value)
        => XfaDynamicFill.ValidationWarnings(document, $"form1[0].{name}[0]", value);

    [Fact]
    public void NullTest_DefaultsToDisabled_NoHintNoWarning()
    {
        using var document = Form(Field("A", "<validate/>"));
        Info(document, "A").Hints.Should().BeEmpty("p881: nullTest defaults to disabled");
        Warnings(document, "A", "").Should().BeEmpty();
    }

    [Theory]
    [InlineData("error", "Required.")]
    [InlineData("warning", "Recommended: the form asks for a value.")]
    public void NullTest_ErrorOrWarning_HintsAndWarnsWhenEmpty_NeverRefuses(string level, string hint)
    {
        using var document = Form(Field("A", $"<validate nullTest=\"{level}\"/>"));
        Info(document, "A").Hints.Should().Equal(hint);
        Warnings(document, "A", "").Should().ContainSingle();
        Warnings(document, "A", "x").Should().BeEmpty();

        var field = document.GetAcroForm()!.FindField("form1[0].A[0]")!;
        field.SetValue("x");
        document.GetAcroForm()!.FindField("form1[0].A[0]")!.SetValue(null);
        document.GetAcroForm()!.FindField("form1[0].A[0]")!.Value.Should().BeNullOrEmpty("a hint never refuses a value (p383)");
    }

    [Fact]
    public void NullTest_DoesNotApply_WhenTheTemplateGivesADefault()
    {
        using var document = Form(Field("A", "<value><text>preset</text></value><validate nullTest=\"error\"/>"));
        Info(document, "A").Hints.Should().BeEmpty("p381: not applicable if the template provides a default value");
    }

    [Fact]
    public void NullTest_UsesTheDesignersMessage()
    {
        using var document = Form(Field("A",
            "<validate nullTest=\"error\"><message><text name=\"nullTest\">  Enter the\n  amount. </text></message></validate>"));
        Info(document, "A").Hints.Should().Equal("Enter the amount.");
        Warnings(document, "A", "").Should().Equal("Enter the amount.");
    }

    [Fact]
    public void FormatTest_DefaultsToWarning_WhenTheValidateHasAPicture()
    {
        using var document = Form(Field("A", "<validate><picture>text{99999}</picture></validate>"));
        Info(document, "A").Hints.Should().Equal("Should match the picture text{99999}.");
        Warnings(document, "A", "1234").Should().ContainSingle("p880: formatTest defaults to warning");
        Warnings(document, "A", "12345").Should().BeEmpty();
    }

    [Fact]
    public void FormatTest_Disabled_NoHint()
    {
        using var document = Form(Field("A", "<validate formatTest=\"disabled\"><picture>text{99999}</picture></validate>"));
        Info(document, "A").Hints.Should().BeEmpty();
        Warnings(document, "A", "1").Should().BeEmpty();
    }

    [Fact]
    public void FormatTest_WithoutAPicture_NoHint()
    {
        using var document = Form(Field("A", "<validate formatTest=\"error\"/>"));
        Info(document, "A").Hints.Should().BeEmpty("p382: the format test is the validate picture");
    }

    [Fact]
    public void DatatypeTest_IsImpliedByARestrictiveValueType()
    {
        using var document = Form(Field("I", "<value><integer/></value>") + Field("F", "<value><float/></value>")
            .Replace("y=\"1in\"", "y=\"2in\"") + Field("T", "<value><text/></value>").Replace("y=\"1in\"", "y=\"3in\""));
        Info(document, "I").Hints.Should().Equal("A whole number.");
        Info(document, "F").Hints.Should().Equal("A number, for example 1234.5.");
        Info(document, "T").Hints.Should().BeEmpty("text is not a restrictive datatype (p386)");
        Warnings(document, "I", "1.5").Should().ContainSingle();
        Warnings(document, "I", "-15").Should().BeEmpty();
        Warnings(document, "F", "1,5").Should().ContainSingle();
        Warnings(document, "F", "1.5").Should().BeEmpty();
    }

    [Fact]
    public void JavaScriptTest_IsNeverEvaluated()
    {
        using var document = Form(Field("A", "<validate scriptTest=\"error\"><script contentType=\"application/x-javascript\">false</script></validate>"));
        Info(document, "A").Hints.Should().BeEmpty("a check in a script has no hint; it runs after the fill");
        Warnings(document, "A", "x").Should().BeEmpty();
    }

    [Fact]
    public void ReadOnlyField_HasReasons_AndNoHints()
    {
        using var document = Form(Field("A", "<validate nullTest=\"error\"/>").Replace("<field ", "<field access=\"readOnly\" "));
        var info = Info(document, "A");
        info.Editable.Should().BeFalse();
        info.ReadOnlyReasons.Should().Equal("the form keeps this field locked");
        info.Hints.Should().BeEmpty();
    }

    [Fact]
    public void OrdinaryAcroFormField_HasNoXfaInfo()
    {
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(612, 792);
        document.AddTextField(1, new PdfRectangle(72, 600, 300, 624), "Plain").XfaEditInfo.Should().BeNull();
    }
}
