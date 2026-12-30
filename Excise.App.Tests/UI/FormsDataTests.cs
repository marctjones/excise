using Avalonia.Threading;
using System.Reactive.Linq;
using AwesomeAssertions;
using Excise.Annotations;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.App.Workspace;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>Comments and form data in and out of the open PDF, as FDF and XFDF files.</summary>
[Collection("AvaloniaTests")]
public sealed class FormsDataTests : IDisposable
{
    private const string Secret = "Whistleblower";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-formsdata-{Guid.NewGuid():N}");
    private readonly Dialogs _dialogs = new();
    private readonly RecordingFilePicker _picker = new();

    public FormsDataTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    private sealed class Dialogs : IUserDialogService
    {
        public MarkedAreasDecision Marked { get; set; } = MarkedAreasDecision.Cancel;
        public bool Confirm { get; set; } = true;
        public List<string> Messages { get; } = [];
        public List<string> Questions { get; } = [];

        public Task ShowMessageAsync(string title, string message)
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }

        public Task<bool> ShowConfirmAsync(string title, string message)
        {
            Questions.Add(message);
            return Task.FromResult(Confirm);
        }

        public Task<MarkedAreasDecision> AskAboutMarkedAreasAsync(string title, string message)
        {
            Questions.Add(message);
            return Task.FromResult(Marked);
        }
    }

    private string Target(string name) => Path.Combine(_dir, name);

    /// <summary>One page with a field and, when <paramref name="filled"/>, an answer in it and a comment.</summary>
    private string Pdf(string name, bool filled)
    {
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank();
        document.AddTextField(1, new PdfRectangle(100, 600, 300, 620), "person.name");
        if (filled)
        {
            document.GetAcroForm()!.FindField("person.name")!.SetValue("Ada");
            document.AddTextAnnotation(1, new PdfRectangle(100, 300, 120, 320), Secret + " said so");
        }
        document.Save(Target(name));
        return Target(name);
    }

    private async Task<MainWindowViewModel> OpenAsync(string path)
    {
        var vm = MainWindowViewModelTestFactory.Create(dialogService: _dialogs, filePicker: _picker);
        await vm.LoadDocumentAsync(path);
        return vm;
    }

    private static string? Name(MainWindowViewModel vm) =>
        vm.PdfCoreDocument!.GetAcroForm()!.FindField("person.name")!.Value;

    private static int Comments(MainWindowViewModel vm) =>
        vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Count(a => a.Subtype == PdfAnnotationSubtype.Text);

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData("fdf")]
    [InlineData("xfdf")]
    public async Task WhatOneCopyExports_AnotherImports_AsOneUndoStepEach(string extension)
    {
        var source = await OpenAsync(Pdf("filled.pdf", filled: true));
        _picker.WillSave(Target("data." + extension)).WillSave(Target("comments." + extension));
        using var old = new OldFile(Target("data." + extension));
        await source.FormsData.ExportFormDataCommand.Execute();
        await source.FormsData.ExportCommentsCommand.Execute();
        old.ShouldBeReplacedNotWrittenOver();

        var path = Pdf("blank.pdf", filled: false);
        var before = File.ReadAllBytes(path);
        var vm = await OpenAsync(path);
        _picker.WillOpen(Target("data." + extension)).WillOpen(Target("comments." + extension));
        await vm.FormsData.ImportFormsDataCommand.Execute();
        await vm.FormsData.ImportFormsDataCommand.Execute();

        Name(vm).Should().Be("Ada");
        Comments(vm).Should().Be(1);
        vm.FileState.HasUnsavedChanges.Should().BeTrue();
        File.ReadAllBytes(path).Should().Equal(before, "only Save writes the PDF");
        vm.History.UndoMenuHeader.Should().StartWith("_Undo Import Comments");

        await vm.History.UndoCommand.Execute();
        Comments(vm).Should().Be(0);
        Name(vm).Should().Be("Ada");
        await vm.History.UndoCommand.Execute();
        Name(vm).Should().BeNullOrEmpty();
        vm.FileState.HasUnsavedChanges.Should().BeFalse();

        await vm.History.RedoCommand.Execute();
        await vm.History.RedoCommand.Execute();
        Name(vm).Should().Be("Ada");
        Comments(vm).Should().Be(1);
        await vm.History.UndoCommand.Execute();
        Comments(vm).Should().Be(0, "undo finds the comment that redo added again");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Import_SaysWhichFieldsThePdfDoesNotHave()
    {
        File.WriteAllText(Target("other.fdf"),
            "%FDF-1.2\n1 0 obj\n<< /FDF << /Fields [<< /T (person.name) /V (Grace) >> << /T (shoe size) /V (39) >>] >> >>\nendobj\n"
            + "trailer\n<< /Root 1 0 R >>\n%%EOF\n");
        var vm = await OpenAsync(Pdf("blank.pdf", filled: false));

        await vm.FormsData.ImportFileAsync(Target("other.fdf"));

        Name(vm).Should().Be("Grace");
        _dialogs.Messages.Should().ContainSingle().Which.Should().Contain("Imported 1 field").And.Contain("shoe size");
    }

    /// <summary>#2896: a large import pauses, so that the window goes on, and nothing else changes the document meanwhile.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ALargeImport_LetsTheWindowGoOn_AndIsOneUndoStep()
    {
        const int count = 2000;
        File.WriteAllText(Target("many.xfdf"), "<xfdf xmlns=\"http://ns.adobe.com/xfdf/\"><annots>"
            + string.Concat(Enumerable.Range(0, count).Select(i =>
                $"<text page=\"0\" rect=\"{i % 500},{i % 700},{i % 500 + 20},{i % 700 + 20}\" name=\"n{i}\"><contents>Note {i}</contents></text>"))
            + "</annots></xfdf>");
        var vm = await OpenAsync(Pdf("blank.pdf", filled: false));
        var turnsWhileBusy = 0;
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(1), DispatcherPriority.Normal, (_, _) => turnsWhileBusy += vm.Document.IsBusy ? 1 : 0);
        timer.Start();

        await vm.FormsData.ImportFileAsync(Target("many.xfdf"));

        timer.Stop();
        turnsWhileBusy.Should().BePositive();
        vm.Document.IsBusy.Should().BeFalse();
        Comments(vm).Should().Be(count);
        await vm.History.UndoCommand.Execute();
        Comments(vm).Should().Be(0);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Import_OfABrokenFile_SaysSo_AndChangesNothing()
    {
        File.WriteAllText(Target("broken.xfdf"), "<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><xfdf>&e;</xfdf>");
        var vm = await OpenAsync(Pdf("blank.pdf", filled: false));

        await vm.FormsData.ImportFileAsync(Target("broken.xfdf"));

        _dialogs.Messages.Should().ContainSingle().Which.Should().Contain("was not imported").And.NotContain("root:");
        vm.FileState.HasUnsavedChanges.Should().BeFalse();
    }

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData("fdf")]
    [InlineData("xfdf")]
    public async Task ExportedComments_LeaveOutWhatAMarkCovers(string extension)
    {
        var vm = await OpenAsync(Pdf("filled.pdf", filled: true));
        vm.PdfCoreDocument!.AddTextAnnotation(1, new PdfRectangle(100, 100, 120, 120), "Harmless");
        vm.RedactionWorkflow.MarkArea(PdfPageRect.FromContentPoints(1, new PdfRectangle(80, 280, 200, 340)), "");
        vm.FileState.PendingRedactionsCount = vm.RedactionWorkflow.PendingCount;
        var target = Target("comments." + extension);

        await vm.FormsData.ExportCommentsCommand.Execute();
        _dialogs.Questions.Should().ContainSingle();
        _picker.SaveRequests.Should().BeEmpty("Cancel ends it");

        _dialogs.Marked = MarkedAreasDecision.Redact;
        _picker.WillSave(target);
        await vm.FormsData.ExportCommentsCommand.Execute();

        var written = File.ReadAllText(target);
        written.Should().Contain("Harmless").And.NotContain(Secret);
        Comments(vm).Should().Be(2, "the open document keeps its comments");
    }

    // ------------------------------------------------------------ opening one

    private static string Data(string pdf) =>
        "%FDF-1.2\n1 0 obj\n<< /FDF << /F (" + pdf + ") /Fields [<< /T (person.name) /V (Grace) >>] >> >>\nendobj\n"
        + "trailer\n<< /Root 1 0 R >>\n%%EOF\n";

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Opening_OpensTheNamedPdfBesideTheFile_OnlyOnce()
    {
        using var harness = new MultiDocumentSessionTests.Harness(_picker);
        var origin = harness.OpenWindow();
        Pdf("blank.pdf", filled: false);
        File.WriteAllText(Target("data.fdf"), Data("https://example.org/forms/blank.pdf"));

        await harness.Workspace.OpenDocumentsAsync([Target("data.fdf")], origin);

        origin.ViewModel.DocumentName.Should().Be("blank.pdf");
        Name(origin.ViewModel).Should().Be("Grace");
        origin.ViewModel.FileState.HasUnsavedChanges.Should().BeTrue();

        await origin.ViewModel.History.UndoCommand.Execute();
        await harness.Workspace.OpenDocumentsAsync([Target("data.fdf")], origin);

        harness.Workspace.Sessions.Should().ContainSingle("the PDF is open already");
        Name(origin.ViewModel).Should().Be("Grace");
        _picker.OpenRequests.Should().BeEmpty();
    }

    [FixedAvaloniaTheory]
    [InlineData("form.pdf", "form.pdf")]
    [InlineData("../../private/form.pdf", "form.pdf")]
    [InlineData(@"\\server\share\form.pdf", "form.pdf")]
    [InlineData("C:form.pdf", "form.pdf")]
    [InlineData("https://example.org/a%2Fmy%20form.pdf", "my form.pdf")]
    [InlineData("https://example.org/submit?id=1", null)]
    [InlineData("..", null)]
    [InlineData(null, null)]
    public void ANamedPdf_IsOnlyLookedForBesideTheFile(string? named, string? expected) =>
        FormsDataActions.FileNameIn(named).Should().Be(expected);

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task WhenTheNamedPdfIsNotThere_TheUserPicksIt()
    {
        var vm = MainWindowViewModelTestFactory.Create(dialogService: _dialogs, filePicker: _picker);
        var chosen = Pdf("elsewhere.pdf", filled: false);
        File.WriteAllText(Target("data.fdf"), Data("missing.pdf"));
        _picker.WillOpen(chosen);

        (await vm.FormsData.FindPdfAsync(Target("data.fdf"), _ => null)).Should().Be(chosen);
        _dialogs.Questions.Should().ContainSingle().Which.Should().Contain("missing.pdf");

        _dialogs.Confirm = false;
        (await vm.FormsData.FindPdfAsync(Target("data.fdf"), _ => null)).Should().BeNull();
        StartupDocumentResolver.ResolveAll([Target("data.fdf")], null).Should().ContainSingle();
    }
}
