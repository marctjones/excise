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
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.TestSupport;
using Excise.Xfa;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2689 and #2690 in the app: a formula that fails after a fill gives a warning and marks the form's notice,
/// and one Undo takes back an answer together with what the form's scripts changed. #2754: the scripts run beside
/// the window, which stays in use; saving and Undo wait for them. The scripts themselves are
/// tested in Excise.Core.Tests (XfaEventScriptTests, XfaJavaScriptTests, XfaFormWorkTests).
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
        vm.XfaNotice.IsXfaFormLaidOut.Should().BeTrue("fixture sanity");
        return (vm, seen);
    }

    /// <summary>Fill a field as the viewer does.</summary>
    private static Task Fill(MainWindowViewModel vm, string name, string value) =>
        vm.FormFields.StoreXfaValue(vm.PdfCoreDocument!.GetAcroForm()!.FindField($"form1[0].{name}[0]")!, value)!;

    private static string JavaScript(string source) => $"<script contentType=\"application/x-javascript\">{source}</script>";

    /// <summary>A form whose calculations take a moment once A is filled.</summary>
    private Task<(MainWindowViewModel Vm, List<ToastService.ToastEventArgs> Toasts)> OpenSlow()
    {
        const string slow = "if (A.rawValue == null) { 'ready' } else { var s = 'aaaaaaaaaaaaaaaa'; "
            + "s = s + s; s = s + s; s = s + s; s = s + s; s = s + s; s = s + s; s = s + s; s = s + s; s = s + s; s = s + s; "
            + "s.split('a').join('b').split('b').join('a').length }";
        return Open(Text("A", 1, $"<event activity=\"exit\">{JavaScript("B.rawValue = 'by script ' + A.rawValue")}</event>") + Text("B", 2)
            + string.Concat(Enumerable.Range(0, 60).Select(i => Text($"F{i}", 3, $"<calculate>{JavaScript(slow)}</calculate>"))), "");
    }

    [FixedAvaloniaFact]
    public async Task AFillWhoseScriptsAreSlow_LeavesTheWindowFree_AndSaveWaitsForIt()
    {
        var (vm, _) = await OpenSlow();
        var filling = Fill(vm, "A", "x");
        filling.IsCompleted.Should().BeFalse("the scripts run beside the window");
        Value(vm, "A").Should().BeEmpty("nothing half done is in the document");
        vm.FileState.HasUnsavedChanges.Should().BeTrue("a window closed now must ask");
        vm.Permissions.EnsureDocumentPermission(DocumentAction.AssembleDocument, "Rotating pages").Should().BeFalse();

        var saved = Path.Combine(_dir, "saved.pdf");
        await vm.SaveFileAsAsync(saved);

        vm.PdfCoreDocument!.XfaFillSession!.CalculationProblems.Should().BeEmpty();
        using var reopened = PdfDocument.Open(File.ReadAllBytes(saved));
        reopened.GetAcroForm()!.FindField("form1[0].B[0]")!.Value.Should().Be("by script x");
        reopened.GetAcroForm()!.FindField("form1[0].F59[0]")!.Value.Should().Be("16384");
    }

    [FixedAvaloniaFact]
    public async Task EntriesMadeWhileScriptsRun_TakeTheirTurn_AndUndoWaitsForThem()
    {
        var (vm, _) = await OpenSlow();
        var first = Fill(vm, "A", "x");
        var second = Fill(vm, "B", "mine");
        await vm.History.UndoCommand.Execute();

        (Value(vm, "A"), Value(vm, "B")).Should().Be(("x", "by script x"), "Undo takes back the last entry, not the one before");
        await Task.WhenAll(first, second);
        await vm.History.UndoCommand.Execute();
        (Value(vm, "A"), Value(vm, "B"), Value(vm, "F0")).Should().Be(("", "", "ready"));
        vm.FileState.HasUnsavedChanges.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task Stop_KeepsTheEntry_AndSaysThatTheRestMayBeOutOfDate()
    {
        var (vm, toasts) = await OpenSlow();
        var filling = Fill(vm, "A", "x");
        await vm.FormFields.XfaRuns.StopCommand.Execute();
        await filling;

        (Value(vm, "A"), Value(vm, "B"), Value(vm, "F59")).Should().Be(("x", "", "ready"));
        toasts.Should().ContainSingle(t => t.Details != null && t.Details.Contains("out of date"));
        vm.FormFields.XfaRuns.IsNoticeOpen.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task ClosingTheDocumentWhileScriptsRun_DropsTheWork()
    {
        var (vm, toasts) = await OpenSlow();
        var filling = Fill(vm, "A", "x");
        vm.FormFields.XfaRuns.Close();
        await filling;
        Value(vm, "A").Should().BeEmpty();
        toasts.Should().BeEmpty();
    }

    [FixedAvaloniaFact]
    public async Task WhatTheFormsScriptsSay_IsShown()
    {
        var (vm, toasts) = await Open(
            Text("A", 1, $"<event activity=\"exit\">{JavaScript("xfa.host.messageBox('Not a valid number')")}</event>"
                + $"<event activity=\"initialize\">{JavaScript("xfa.host.messageBox('Welcome')")}</event>"), "");
        toasts.Should().ContainSingle(t => t.Message == FormFieldActions.FormMessageToastTitle && t.Details == "Welcome");
        await Fill(vm, "A", "x");
        toasts.Should().Contain(t => t.Message == FormFieldActions.FormMessageToastTitle && t.Details!.Contains("Not a valid number"));
    }

    private static string Value(MainWindowViewModel vm, string name) =>
        vm.PdfCoreDocument!.GetAcroForm()!.FindField($"form1[0].{name}[0]")!.Value ?? "";

    [FixedAvaloniaFact]
    public async Task AFormulaThatFailsAfterAFill_WarnsAndMarksTheNotice_AndUndoClearsIt()
    {
        var (vm, toasts) = await Open(Text("Count", 1) + Text("Each", 2, $"<calculate>{Script("100 / Count")}</calculate>"), "<Count>4</Count>");
        vm.XfaNotice.HasXfaLayoutWarnings.Should().BeFalse("fixture sanity");

        await Fill(vm, "Count", "0");

        toasts.Should().ContainSingle(t => t.Message == FormFieldActions.ScriptProblemToastTitle && t.Details!.Contains("Each"));
        vm.XfaNotice.HasXfaLayoutWarnings.Should().BeTrue();

        await vm.History.UndoCommand.Execute();
        vm.XfaNotice.HasXfaLayoutWarnings.Should().BeFalse();
        Value(vm, "Each").Should().Be("25");
    }

    [FixedAvaloniaFact]
    public async Task OneUndo_TakesBackTheAnswerAndWhatItsScriptChanged_AndRedoPutsBothBack()
    {
        var (vm, _) = await Open(Text("A", 1, $"<event activity=\"exit\">{Script("B.rawValue = \"set by script\"")}</event>") + Text("B", 2), "<B>mine</B>");

        await Fill(vm, "A", "x");
        Value(vm, "B").Should().Be("set by script");

        await vm.History.UndoCommand.Execute();
        (Value(vm, "A"), Value(vm, "B")).Should().Be(("", "mine"));
        vm.FileState.HasUnsavedChanges.Should().BeFalse();

        await vm.History.RedoCommand.Execute();
        (Value(vm, "A"), Value(vm, "B")).Should().Be(("x", "set by script"));
    }

    private sealed class Answers(int answer) : IUserDialogService
    {
        public List<string> Asked { get; } = [];
        public Task ShowMessageAsync(string title, string message) => Task.CompletedTask;
        public Task<int> AskForFormAsync(string title, string message, Excise.Xfa.XfaQuestionButtons buttons)
        {
            Asked.Add($"{title}: {message} {buttons}");
            return Task.FromResult(answer);
        }
    }

    private sealed class ViewModelSink(MainWindowViewModel vm) : IFormFieldEditSink
    {
        public Task Pressed { get; private set; } = Task.CompletedTask;
        public bool AdmitEdit() => vm.FormFields.FormFieldEditGate();
        public Task? StoreInHost(PdfField field, string? value) => Pressed = vm.FormFields.StoreXfaValue(field, value)!;
        public void EditStored(PdfField field, string? newValue, string? oldValue) => throw new InvalidOperationException("a button has no value");
        public void EditRejected(string fieldName, string message) => vm.FormFields.OnFormFieldEditRejected(fieldName, message);
    }

    private static string Button(string name, int row, string script) =>
        $"<field name=\"{name}\" x=\"5in\" y=\"{row}in\" w=\"1in\" h=\"0.3in\"><ui><button/></ui><caption><value><text>Do {name}</text></value></caption>{script}</field>";

    /// <summary>Click the input the viewer puts over a button of the form.</summary>
    private static Task Click(MainWindowViewModel vm, string name)
    {
        var sink = new ViewModelSink(vm);
        var field = vm.PdfCoreDocument!.GetAcroForm()!.FindField($"form1[0].{name}[0]")!;
        FormFieldInputFactory.TakesInput(field).Should().BeTrue();
        var button = FormFieldInputFactory.Build(field, 40, 20, 0, sink).Should().BeOfType<global::Avalonia.Controls.Button>().Subject;
        button.IsEnabled.Should().BeTrue();
        button.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent));
        return sink.Pressed;
    }

    [FixedAvaloniaFact]
    public async Task AButton_RunsItsScript_AsksWhatItAsks_AndOneUndoTakesItBack()
    {
        var path = Path.Combine(_dir, "button.pdf");
        File.WriteAllBytes(path, XfaTestForms.BuildPdf(XfaTestForms.Template(Text("A", 1)
            + Button("Clear", 1, $"<event activity=\"click\">{JavaScript("if (xfa.host.messageBox('Clear A?', '', 0, 2) == 4) A.rawValue = 'cleared';")}</event>"), layout: "position"),
            XfaTestForms.Data("<A>mine</A>")));
        var answers = new Answers(Excise.Xfa.XfaQuestion.Yes);
        var vm = MainWindowViewModelTestFactory.Create(dialogService: answers);
        await vm.LoadDocumentAsync(path);

        await Click(vm, "Clear");
        answers.Asked.Should().Equal("The form asks: Clear A? YesNo");
        Value(vm, "A").Should().Be("cleared");
        vm.FileState.HasUnsavedChanges.Should().BeTrue();

        await vm.History.UndoCommand.Execute();
        Value(vm, "A").Should().Be("mine");
        vm.FileState.HasUnsavedChanges.Should().BeFalse();
        await vm.History.RedoCommand.Execute();
        Value(vm, "A").Should().Be("cleared");
    }

    [FixedAvaloniaFact]
    public async Task AButtonThatChangesNothing_IsNoEdit_AndSaysWhatItCannotDo()
    {
        var (vm, toasts) = await Open(Text("A", 1)
            + Button("Web", 1, $"<event activity=\"click\">{JavaScript("A.rawValue = 'x'; xfa.host.gotoURL('https://example.org');")}</event>")
            + Button("Send", 2, "<event activity=\"click\"><submit format=\"xml\" target=\"https://example.org\"/></event>"), "");
        await Click(vm, "Web");
        toasts.Should().ContainSingle(t => t.Message == FormFieldActions.ButtonProblemToastTitle && t.Details!.Contains("https://example.org"));
        Value(vm, "A").Should().BeEmpty();
        vm.FileState.HasUnsavedChanges.Should().BeFalse();

        var send = vm.PdfCoreDocument!.GetAcroForm()!.FindField("form1[0].Send[0]")!;
        var input = FormFieldInputFactory.Build(send, 40, 20, 0, new ViewModelSink(vm))!;
        input.IsEnabled.Should().BeFalse();
        global::Avalonia.Controls.ToolTip.GetTip(input).Should().BeOfType<string>().Which.Should().Contain("sends the form");
    }

    [FixedAvaloniaFact]
    public async Task AButtonThatAddsARow_IsOneUndoStep_AndTheFormRowsPanelFollows()
    {
        var (vm, toasts) = await Open(Button("Add", 1, $"<event activity=\"click\">{JavaScript("_Row.addInstance(1).Item.rawValue = 'new';")}</event>")
            + $"<subform name=\"Row\" x=\"1in\" y=\"4in\" w=\"4in\" h=\"0.4in\"><occur min=\"1\" max=\"-1\"/>{Text("Item", 0)}</subform>", "<Row><Item>first</Item></Row>");
        await Click(vm, "Add");
        toasts.Should().BeEmpty();
        vm.FormFields.XfaRowSections.Should().ContainSingle().Which.Rows.Should().HaveCount(2);
        vm.PdfCoreDocument!.GetAcroForm()!.FindField("form1[0].Row[1].Item[0]")!.Value.Should().Be("new");

        await vm.History.UndoCommand.Execute();
        vm.FormFields.XfaRowSections.Single().Rows.Should().HaveCount(1);
        await vm.History.RedoCommand.Execute();
        vm.FormFields.XfaRowSections.Single().Rows.Should().HaveCount(2);
    }
}
