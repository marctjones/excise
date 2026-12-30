using System.Linq;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2405: a form field's input tells assistive technology what it is. Without a name a screen
/// reader announced only "edit" or "check box".
/// </summary>
[Collection("AvaloniaTests")]
public class FormFieldAccessibleNameTests
{
    [FixedAvaloniaFact]
    public void TextField_IsNamedByItsTU_AndTheTooltipLeadsWithIt()
    {
        using var doc = Document();
        var field = doc.AddTextField(1, new PdfRectangle(20, 20, 220, 40), "f1_01",
            tooltip: "Name (as shown on your income tax return)");

        var input = Build(field);

        PeerName(input).Should().Be("Name (as shown on your income tax return)");
        AutomationProperties.GetIsRequiredForForm(input).Should().BeFalse();
        AutomationProperties.GetHelpText(input).Should().BeNull();
        var tip = (string)ToolTip.GetTip(input)!;
        tip.Should().Be("Name (as shown on your income tax return)",
            "#2478: the tooltip is the field's description, never its internal name");
    }

    [FixedAvaloniaFact]
    public void FieldWithoutTU_IsNamedByItsPartialName_WithoutArrayIndices()
    {
        using var doc = Document();
        doc.AddTextField(1, new PdfRectangle(20, 20, 220, 40), "f1_02")
            .RawDictionary.SetString("T", "f1_02[0]");
        var field = doc.GetPage(1).GetFormFields().Single();
        field.PartialName.Should().Be("f1_02[0]", "the field is read back with the name an IRS form uses");

        var input = Build(field);

        PeerName(input).Should().Be("f1_02");
        ToolTip.GetTip(input).Should().BeNull("#2478: with no /TU there is nothing to say; the internal name is not shown");
    }

    [FixedAvaloniaFact]
    public void RequiredField_IsReportedAsRequired()
    {
        using var doc = Document();
        var field = doc.AddTextField(1, new PdfRectangle(20, 20, 220, 40), "ssn", required: true, tooltip: "Social security number");

        var input = Build(field);

        AutomationProperties.GetIsRequiredForForm(input).Should().BeTrue();
        PeerName(input).Should().Be("Social security number");
    }

    [FixedAvaloniaFact]
    public void CheckBox_IsNamedByItsTU()
    {
        using var doc = Document();
        var field = doc.AddCheckBox(1, new PdfRectangle(20, 20, 32, 32), "c1_1", tooltip: "Individual/sole proprietor");

        var input = Build(field);

        input.Should().BeOfType<CheckBox>();
        PeerName(input).Should().Be("Individual/sole proprietor");
    }

    [FixedAvaloniaFact]
    public void Label_WithInvisibleFormatControls_IsEscapedForDisplay()
    {
        using var doc = Document();
        var label = "Amount\u202Eowed";
        var field = doc.AddTextField(1, new PdfRectangle(20, 20, 220, 40), "amt", tooltip: label);

        var input = Build(field);

        PeerName(input).Should().Be(UnicodeTextSafety.EscapeForDisplay(label));
        PeerName(input).Should().NotContain("\u202E");
    }

    private static PdfDocument Document()
    {
        var doc = PdfDocument.CreateNew();
        doc.Pages.AddBlank(612, 792);
        return doc;
    }

    private static Control Build(PdfField field) =>
        FormFieldInputFactory.Build(field, field.Rect!.Value.Width, field.Rect.Value.Height, 0, new Sink())!;

    private static string? PeerName(Control input) => ControlAutomationPeer.CreatePeerForElement(input).GetName();

    private sealed class Sink : IFormFieldEditSink
    {
        public bool AdmitEdit() => true;
        public void EditStored(PdfField field, string? newValue, string? oldValue) { }
        public void EditRejected(string fieldName, string message) { }
    }
}
