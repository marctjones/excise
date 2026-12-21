using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Avalonia.Controls;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Core.Document;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2498: File > Document Properties shows what the file is and edits its title, author,
/// subject and keywords as one undoable change that Save writes.
/// </summary>
public sealed class DocumentPropertiesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "excise-docprops-" + Guid.NewGuid().ToString("N"));

    private readonly PdfDocumentService _service = new(NullLogger<PdfDocumentService>.Instance);

    public DocumentPropertiesTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [FixedAvaloniaFact]
    public async Task DocumentProperties_ShowsWhatTheFileIs()
    {
        var (vm, window) = await OpenAsync("facts.pdf", pages: 3);
        DocumentPropertiesDialogViewModel? shown = null;
        vm.AnswerDialog<DocumentPropertiesDialogViewModel>(async dialog =>
        {
            shown = dialog;
            await dialog.CancelCommand.Execute();
        });

        await vm.DocumentPropertiesCommand.Execute();

        var rows = shown!.Details.ToDictionary(r => r.Label, r => r.Value);
        rows["Pages"].Should().Be("3");
        rows["PDF version"].Should().Be(vm.PdfCoreDocument!.Version);
        rows["Security"].Should().Be("None");
        rows.Should().ContainKey("Page size");
        rows.Should().ContainKey("File size");
        shown.CanEdit.Should().BeTrue("an unrestricted document's description can be edited");
        vm.CanUndo.Should().BeFalse("Cancel changes nothing");

        window.Close();
    }

    [FixedAvaloniaFact]
    public async Task DocumentProperties_EditIsUndoableAndSaved()
    {
        var (vm, window) = await OpenAsync("edit.pdf", pages: 1);
        var originalTitle = vm.PdfCoreDocument!.Title ?? string.Empty;
        vm.AnswerDialog<DocumentPropertiesDialogViewModel>(async dialog =>
        {
            dialog.Title = "  Settlement agreement  ";
            dialog.Keywords = "contract, draft";
            await dialog.ConfirmCommand.Execute();
        });

        await vm.DocumentPropertiesCommand.Execute();

        var document = _service.GetCurrentDocument()!;
        document.Title.Should().Be("Settlement agreement", "the fields are trimmed");
        document.Keywords.Should().Be("contract, draft");
        vm.FileState.HasUnsavedChanges.Should().BeTrue("the edit is a change Save must write");
        vm.UndoMenuHeader.Should().Be("_Undo Document properties");

        await vm.UndoCommand.Execute();
        (document.Title ?? string.Empty).Should().Be(originalTitle);
        vm.FileState.HasUnsavedChanges.Should().BeFalse("undoing the only edit leaves nothing unsaved");

        await vm.RedoCommand.Execute();
        var output = Path.Combine(_dir, "edit-out.pdf");
        await vm.SaveFileAsAsync(output);
        using (var saved = PdfDocument.Open(output))
        {
            saved.Title.Should().Be("Settlement agreement");
            saved.Keywords.Should().Be("contract, draft");
        }

        window.Close();
    }

    [FixedAvaloniaFact]
    public async Task DocumentProperties_OkWithoutChanges_IsNotAnEdit()
    {
        var (vm, window) = await OpenAsync("noop.pdf", pages: 1);
        vm.AnswerDialog<DocumentPropertiesDialogViewModel>(async dialog => await dialog.ConfirmCommand.Execute());

        await vm.DocumentPropertiesCommand.Execute();

        vm.CanUndo.Should().BeFalse();
        vm.FileState.HasUnsavedChanges.Should().BeFalse();

        window.Close();
    }

    [FixedAvaloniaFact]
    public async Task DocumentPropertiesDialog_LoadsWithItsFields()
    {
        var vm = new DocumentPropertiesDialogViewModel(
            new DocumentDescription("Title", "Author", "", ""),
            [new DocumentPropertyRow("Pages", "3")],
            canEdit: false);
        var dialog = new DocumentPropertiesDialog { DataContext = vm };
        dialog.Show();
        await Task.Yield();

        dialog.FindControl<TextBox>("DocumentPropertiesTitleBox")!.IsReadOnly
            .Should().BeTrue("a restricted document's description is shown, not edited");

        vm.CancelCommand.Execute().Subscribe();
        dialog.IsVisible.Should().BeFalse("Cancel closes the dialog");
    }

    private async Task<(MainWindowViewModel vm, MainWindow window)> OpenAsync(string name, int pages)
    {
        var path = Path.Combine(_dir, name);
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: pages);
        var vm = MainWindowViewModelTestFactory.Create(documentService: _service);
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
        window.Show();
        await vm.LoadDocumentAsync(path);
        return (vm, window);
    }
}
