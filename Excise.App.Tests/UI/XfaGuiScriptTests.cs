using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.TestSupport;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2689 and #2690 in the app: a formula that fails after a fill gives a warning and marks the form's notice,
/// and one Undo takes back an answer together with what the form's scripts changed. The scripts themselves are
/// tested in Excise.Core.Tests (XfaEventScriptTests).
/// </summary>
[Collection("AvaloniaTests")]
public sealed class XfaGuiScriptTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-xfa-scripts-{Guid.NewGuid():N}");

    public XfaGuiScriptTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static string Text(string name, int row, string inner = "") =>
        $"<field name=\"{name}\" x=\"1in\" y=\"{row}in\" w=\"3in\" h=\"0.3in\"><ui><textEdit/></ui>{inner}</field>";

    private static string Script(string source) => $"<script contentType=\"application/x-formcalc\">{source}</script>";

    private async Task<(MainWindowViewModel Vm, List<ToastService.ToastEventArgs> Toasts)> Open(string fields, string data)
    {
        var path = Path.Combine(_dir, "form.pdf");
        File.WriteAllBytes(path, XfaTestForms.BuildPdf(XfaTestForms.Template(fields, layout: "position"), XfaTestForms.Data(data)));
        var toasts = new ToastService();
        var seen = new List<ToastService.ToastEventArgs>();
        toasts.ToastRequested += (_, e) => seen.Add(e);
        var vm = MainWindowViewModelTestFactory.Create(toastService: toasts);
        await vm.LoadDocumentAsync(path);
        vm.IsXfaFormLaidOut.Should().BeTrue("fixture sanity");
        return (vm, seen);
    }

    /// <summary>Fill a field as the viewer does: the field stores the value, then the edit is reported.</summary>
    private static async Task Fill(MainWindowViewModel vm, string name, string value)
    {
        var field = vm.PdfCoreDocument!.GetAcroForm()!.FindField($"form1[0].{name}[0]")!;
        var old = field.Value;
        field.SetValue(value);
        vm.OnFormFieldEdited(field, value, old);
        await vm.FormFields.XfaRefresh;
    }

    private static string Value(MainWindowViewModel vm, string name) =>
        vm.PdfCoreDocument!.GetAcroForm()!.FindField($"form1[0].{name}[0]")!.Value ?? "";

    [FixedAvaloniaFact]
    public async Task AFormulaThatFailsAfterAFill_WarnsAndMarksTheNotice_AndUndoClearsIt()
    {
        var (vm, toasts) = await Open(Text("Count", 1) + Text("Each", 2, $"<calculate>{Script("100 / Count")}</calculate>"), "<Count>4</Count>");
        vm.HasXfaLayoutWarnings.Should().BeFalse("fixture sanity");

        await Fill(vm, "Count", "0");

        toasts.Should().ContainSingle(t => t.Message == FormFieldActions.ScriptProblemToastTitle && t.Details!.Contains("Each"));
        vm.HasXfaLayoutWarnings.Should().BeTrue();

        await vm.UndoCommand.Execute();
        vm.HasXfaLayoutWarnings.Should().BeFalse();
        Value(vm, "Each").Should().Be("25");
    }

    [FixedAvaloniaFact]
    public async Task OneUndo_TakesBackTheAnswerAndWhatItsScriptChanged_AndRedoPutsBothBack()
    {
        var (vm, _) = await Open(Text("A", 1, $"<event activity=\"exit\">{Script("B.rawValue = \"set by script\"")}</event>") + Text("B", 2), "<B>mine</B>");

        await Fill(vm, "A", "x");
        Value(vm, "B").Should().Be("set by script");

        await vm.UndoCommand.Execute();
        (Value(vm, "A"), Value(vm, "B")).Should().Be(("", "mine"));
        vm.FileState.HasUnsavedChanges.Should().BeFalse();

        await vm.RedoCommand.Execute();
        (Value(vm, "A"), Value(vm, "B")).Should().Be(("x", "set by script"));
    }
}
