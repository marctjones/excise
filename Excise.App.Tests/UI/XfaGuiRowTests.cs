using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Excise.Xfa;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2032: the Form rows panel adds and removes rows of a dynamic XFA form's repeating sections through
/// the engine's instance manager (the calls behind <c>excise fill-form --add-instance/--remove-instance</c>),
/// within each section's occur min and max, with undo and redo. The Ohio expense report's OtherFields
/// rows are the real form; the saved bytes are read by qpdf (<c>--check</c>), mutool's text and the
/// inflating byte scanner, and reopened by excise.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class XfaGuiRowTests : IDisposable
{
    private const string Ohio = "ohio-expense-report.pdf";
    private const string RemovedValue = "ROWTWOSECRET";
    private const string KeptValue = "ROWTHREEKEPT";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-xfa-rows-{Guid.NewGuid():N}");

    public XfaGuiRowTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private sealed class YesDialogs : IUserDialogService
    {
        public Task ShowMessageAsync(string title, string message) => Task.CompletedTask;
        public Task<bool> ShowConfirmAsync(string title, string message) => Task.FromResult(true);
    }

    /// <summary>What the viewer does with an input's report (PdfViewerControl's sink and MainWindow).</summary>
    private sealed class ViewModelSink : IFormFieldEditSink
    {
        private readonly MainWindowViewModel _vm;
        public ViewModelSink(MainWindowViewModel vm) => _vm = vm;
        public List<string> Rejections { get; } = new();
        public bool AdmitEdit() => _vm.FormFields.FormFieldEditGate();
        public Task? StoreInHost(PdfField field, string? value) => _vm.FormFields.StoreXfaValue(field, value);
        public void EditStored(PdfField field, string? newValue, string? oldValue) => _vm.FormFields.OnFormFieldEdited(field, newValue, oldValue);
        public void EditRejected(string fieldName, string message) => Rejections.Add(message);
    }

    private static string Corpus(string name)
        => TestRepoLayout.CorpusFile("xfa-real", name, "download-xfa-real-corpus.sh");

    private static async Task<(MainWindowViewModel Vm, List<ToastService.ToastEventArgs> Toasts)> OpenPath(string path)
    {
        var toasts = new ToastService();
        var seen = new List<ToastService.ToastEventArgs>();
        toasts.ToastRequested += (_, e) => seen.Add(e);
        var vm = MainWindowViewModelTestFactory.Create(toastService: toasts, dialogService: new YesDialogs());
        await vm.LoadDocumentAsync(path);
        vm.XfaNotice.IsXfaFormLaidOut.Should().BeTrue("fixture sanity: the form is laid out on open");
        return (vm, seen);
    }

    /// <summary>Ohio's first OtherFields section, as the panel lists it now.</summary>
    private static XfaRowSection OtherFields(MainWindowViewModel vm)
        => vm.FormFields.XfaRowSections.First(s => s.Title == "OtherFields");

    /// <summary>The first fillable text field of a row (an instance), by the session's field map.</summary>
    private static (string Name, int Page) TextFieldOf(MainWindowViewModel vm, string rowPath)
    {
        var info = vm.PdfCoreDocument!.XfaFillSession!.Fields
            .Where(f => f.SomPath.StartsWith(rowPath + ".", StringComparison.Ordinal) && f.Editable
                        && f.UiKind == "textEdit" && f.BindPicture == null && f.PageIndex >= 0)
            .OrderBy(f => f.SomPath, StringComparer.Ordinal)
            .First();
        return (info.SomPath, info.PageIndex + 1);
    }

    private static string? Value(PdfDocument document, string name) => document.GetAcroForm()!.FindField(name)?.Value;

    /// <summary>Type into the field's overlay input and Tab out of it, as a user commits.</summary>
    private static async Task Fill(MainWindowViewModel vm, IFormFieldEditSink sink, (string Name, int Page) field, string text)
    {
        var pdfField = FormFieldActions.OverlayFields(vm.PdfCoreDocument!.GetPage(field.Page)).Single(f => f.FullName == field.Name);
        var box = (TextBox)FormFieldInputFactory.Build(pdfField, 200, 20, 0, sink)!;
        var next = new TextBox();
        var window = new Window { Width = 400, Height = 100, Content = new StackPanel { Children = { box, next } } };
        window.Show();
        try
        {
            box.Focus();
            box.Text = text;
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            await vm.FormFields.XfaRefresh;
        }
        finally
        {
            window.Close();
        }
    }

    private static string AllText(string path, int pages)
        => string.Join("\n", Enumerable.Range(1, pages).Select(p => MutoolTextExtractor.ExtractPage(path, p)));

    [FixedAvaloniaFact]
    public async Task Ohio_AddFillRemoveUndoRedo_SavesTheRowsTheIndependentToolsRead()
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var (vm, toasts) = await OpenPath(Corpus(Ohio));
        var sink = new ViewModelSink(vm);

        vm.FormFields.HasXfaRowSections.Should().BeTrue("Ohio has repeating sections");
        var section = OtherFields(vm);
        var start = section.Rows.Count;
        start.Should().Be(1, "fixture sanity: OtherFields is occur min 1 with one row of data");
        section.CanAdd.Should().BeTrue("max is unbounded");
        section.Rows.Should().OnlyContain(r => !r.CanRemove, "one row is occur min: Remove is disabled");

        await vm.FormFields.AddXfaRowCommand.Execute(section);
        await vm.FormFields.AddXfaRowCommand.Execute(OtherFields(vm));
        section = OtherFields(vm);
        section.Rows.Should().HaveCount(start + 2);
        section.Rows.Should().OnlyContain(r => r.CanRemove);
        vm.FileState.HasUnsavedChanges.Should().BeTrue();

        var second = TextFieldOf(vm, section.Rows[1].SomPath);
        var third = TextFieldOf(vm, section.Rows[2].SomPath);
        await Fill(vm, sink, second, RemovedValue);
        await Fill(vm, sink, third, KeptValue);
        sink.Rejections.Should().BeEmpty();

        await vm.FormFields.RemoveXfaRowCommand.Execute(OtherFields(vm).Rows[1]);
        OtherFields(vm).Rows.Should().HaveCount(start + 1);
        Value(vm.PdfCoreDocument!, second.Name).Should().Be(KeptValue, "the third row moved up into the second place");

        // Undo puts the removed row back with its value and in its place; the fill undone next lands
        // on the field it was made on.
        await vm.History.UndoCommand.Execute();
        OtherFields(vm).Rows.Should().HaveCount(start + 2);
        Value(vm.PdfCoreDocument!, second.Name).Should().Be(RemovedValue);
        Value(vm.PdfCoreDocument!, third.Name).Should().Be(KeptValue);
        await vm.History.UndoCommand.Execute();
        Value(vm.PdfCoreDocument!, third.Name).Should().BeNullOrEmpty("the third row's fill was undone");
        Value(vm.PdfCoreDocument!, second.Name).Should().Be(RemovedValue);
        await vm.History.RedoCommand.Execute();
        await vm.History.RedoCommand.Execute();
        OtherFields(vm).Rows.Should().HaveCount(start + 1);
        Value(vm.PdfCoreDocument!, second.Name).Should().Be(KeptValue, "redo removed the second row again");
        toasts.Where(t => t.Severity == ToastService.ToastSeverity.Error).Should().BeEmpty();

        var output = Path.Combine(_dir, "ohio-rows.pdf");
        await vm.SaveFileAsAsync(output);
        var check = QpdfReferenceTool.Check(output);
        check.Should().NotBeNull();
        check!.Value.Success.Should().BeTrue(check.Value.Output);
        var pages = QpdfReferenceTool.PageCount(output);
        pages.Should().NotBeNull();
        var text = AllText(output, pages!.Value);
        text.Should().Contain(KeptValue, "mutool reads the kept row's value on the page");
        text.Should().NotContain(RemovedValue);
        SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(output), RemovedValue).Should().BeEmpty(
            "the removed row's value is in no stream of the saved file, the datasets included");

        var (reopened, _) = await OpenPath(output);
        OtherFields(reopened).Rows.Should().HaveCount(start + 1, "the saved data holds the rows");
        Value(reopened.PdfCoreDocument!, second.Name).Should().Be(KeptValue);
    }

    /// <summary>Enough rows to flow onto a new page: the page count follows, and undo takes the page away again.</summary>
    [FixedAvaloniaFact]
    public async Task Ohio_RowsThatAddAPage_AndUndoingThem_KeepThePageCountAndPositionValid()
    {
        var (vm, toasts) = await OpenPath(Corpus(Ohio));
        var startPages = vm.TotalPages;
        startPages.Should().Be(vm.PdfCoreDocument!.PageCount);
        vm.CurrentPageIndex = startPages - 1;

        int added = 0;
        while (vm.TotalPages == startPages && added < 60)
        {
            await vm.FormFields.AddXfaRowCommand.Execute(OtherFields(vm));
            added++;
        }
        vm.TotalPages.Should().BeGreaterThan(startPages, $"fixture sanity: {added} rows flow onto a new page");
        vm.TotalPages.Should().Be(vm.PdfCoreDocument!.PageCount, "the view counts the pages the document has");

        vm.CurrentPageIndex = vm.TotalPages - 1;
        for (int i = 0; i < added; i++)
            await vm.History.UndoCommand.Execute();

        OtherFields(vm).Rows.Should().HaveCount(1);
        vm.TotalPages.Should().Be(startPages);
        vm.PdfCoreDocument!.PageCount.Should().Be(startPages);
        vm.CurrentPageIndex.Should().BeInRange(0, startPages - 1, "the shown page is one the document still has");
        vm.FileState.HasUnsavedChanges.Should().BeFalse();
        toasts.Where(t => t.Severity == ToastService.ToastSeverity.Error).Should().BeEmpty();
    }

    [FixedAvaloniaFact]
    public async Task AtOccurMax_AddIsDisabled_AndARefusedChangeChangesNothing()
    {
        var template = Excise.TestSupport.XfaTestForms.Template(
            "<subform name=\"Row\" layout=\"tb\" w=\"8in\"><occur min=\"1\" max=\"2\"/>"
            + "<field name=\"Item\" w=\"3in\" h=\"0.3in\"><ui><textEdit/></ui></field></subform>");
        var path = Path.Combine(_dir, "rows-max2.pdf");
        File.WriteAllBytes(path, Excise.TestSupport.XfaTestForms.BuildPdf(template, Excise.TestSupport.XfaTestForms.Data("<Row><Item>a</Item></Row>")));
        var (vm, toasts) = await OpenPath(path);

        var section = vm.FormFields.XfaRowSections.Should().ContainSingle().Subject;
        (section.CanAdd, section.Rows.Single().CanRemove).Should().Be((true, false));
        await vm.FormFields.AddXfaRowCommand.Execute(section);
        section = vm.FormFields.XfaRowSections.Single();
        section.Rows.Should().HaveCount(2);
        section.CanAdd.Should().BeFalse("two rows are occur max");
        section.AddToolTip.Should().Contain("at most 2");

        // A stale item (the button was enabled a moment ago) reaches the engine, which refuses.
        await vm.FormFields.AddXfaRowCommand.Execute(section);
        vm.FormFields.XfaRowSections.Single().Rows.Should().HaveCount(2);
        toasts.Should().Contain(t => t.Severity == ToastService.ToastSeverity.Error && t.Message.Contains("NOT changed"));

        await vm.History.UndoCommand.Execute();
        vm.FormFields.XfaRowSections.Single().Rows.Should().HaveCount(1, "the refused change left no undo step");
        vm.FileState.HasUnsavedChanges.Should().BeFalse();
    }

    /// <summary>
    /// #2553: a new row is scrolled into view below the open panel, and in a window too small for both
    /// the panel folds up.
    /// </summary>
    [FixedAvaloniaTheory]
    [InlineData("AVVendor", 900)]
    [InlineData("OtherFields", 900)]
    [InlineData("AVVendor", 520)]
    public async Task Window_AnAddedRow_IsOnScreen_ClearOfThePanel(string title, int height)
    {
        var (vm, _) = await OpenPath(Corpus(Ohio));
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = height };
        window.Show();
        try
        {
            var panel = window.FindControl<Border>("XfaRowsPanel")!;
            window.FindControl<Expander>("XfaRowsExpander")!.IsExpanded = true;
            window.UpdateLayout();

            await vm.FormFields.AddXfaRowCommand.Execute(vm.FormFields.XfaRowSections.First(s => s.Title == title));
            var area = vm.FormFields.XfaRowSections.First(s => s.Title == title).Rows[^1].Area;
            area.Should().NotBeNull("fixture sanity: the row shows fields");
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
            var rect = PdfCoordinateMapper
                .ToContentPoints(vm.PdfCoreDocument!.GetPage(area!.Value.PageNumber), area.Value).ToPdfRectangle();

            Rect? Row() => viewer.GetViewerPositionForPageRect(area.Value.PageNumber, rect);
            Rect Panel() => new(panel.TranslatePoint(default, viewer)!.Value, panel.Bounds.Size);
            (await UiWait.UntilAsync(
                () => Row() is { } row && row.Top >= 0 && row.Top < viewer.Bounds.Height && !row.Intersects(Panel()), window))
                .Should().BeTrue($"row {Row()} is on screen and clear of the panel {Panel()}");
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaFact]
    public async Task Window_ThePanelShowsTheSections_AndItsButtonsAddAndRemove()
    {
        var (vm, _) = await OpenPath(Corpus(Ohio));
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            var panel = window.FindControl<Border>("XfaRowsPanel")!;
            panel.IsVisible.Should().BeTrue();
            var expander = window.FindControl<Expander>("XfaRowsExpander")!;
            expander.IsExpanded = true;
            window.UpdateLayout();

            Button[] Buttons(string cls) => panel.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains(cls)).ToArray();
            // Ohio has two sections named OtherFields: a row is told apart by its SOM path.
            bool OfFirstSection(Button b) => b.DataContext is XfaRow row && OtherFields(vm).Rows.Any(r => r.SomPath == row.SomPath);
            var start = OtherFields(vm).Rows.Count;
            var add = Buttons("xfaAddRow").First(b => b.DataContext is XfaRowSection s && s.Expression == OtherFields(vm).Expression);
            add.IsEffectivelyEnabled.Should().BeTrue();
            Buttons("xfaRemoveRow").Where(OfFirstSection)
                .Should().NotBeEmpty().And.OnlyContain(b => !b.IsEffectivelyEnabled, "Remove is disabled at occur min");

            add.Command!.Execute(add.CommandParameter);
            for (int i = 0; i < 100 && OtherFields(vm).Rows.Count == start; i++)
                await Task.Delay(20);
            OtherFields(vm).Rows.Should().HaveCount(start + 1, "the Add row button added a row");
            window.UpdateLayout();

            var remove = Buttons("xfaRemoveRow").Last(OfFirstSection);
            remove.IsEffectivelyEnabled.Should().BeTrue();
            remove.Command!.Execute(remove.CommandParameter);
            for (int i = 0; i < 100 && OtherFields(vm).Rows.Count != start; i++)
                await Task.Delay(20);
            OtherFields(vm).Rows.Should().HaveCount(start, "the Remove button removed the row");
        }
        finally
        {
            window.Close();
        }
    }
}
