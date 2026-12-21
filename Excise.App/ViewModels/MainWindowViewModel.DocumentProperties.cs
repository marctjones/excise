using System;
using System.Threading.Tasks;
using Excise.Core.Encryption;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Document Properties (#2498): the file's description, which can be edited, and what the file is.
/// An edit is one undo step and counts as a change, so Save writes it.
/// </summary>
internal partial class MainWindowViewModel
{
    private async Task ShowDocumentPropertiesAsync()
    {
        var document = _documentService.GetCurrentDocument();
        if (document == null)
            return;

        var canEdit = IgnoreDocumentPermissions || document.EffectivePermissions.Allows(DocumentAction.ModifyContents);
        var dialog = new DocumentPropertiesDialogViewModel(
            DocumentDescription.Of(document),
            DocumentPropertiesDialogViewModel.DescribeFile(document, _currentFilePath, Security.HasOpenPassword),
            canEdit);
        if (!await ShowAppDialogAsync(dialog) || !dialog.HasChanges)
            return;

        // The dialog is modal, but the document can still change under it (a tab closed by a
        // script): only write into the document the dialog described.
        if (!ReferenceEquals(document, _documentService.GetCurrentDocument()))
            return;

        ApplyDocumentDescription(dialog.Edited, dialog.Original, +1);
        var before = dialog.Original;
        var after = dialog.Edited;
        _history.Push("Document properties",
            undo: () => ApplyDocumentDescription(before, after, -1),
            redo: () => ApplyDocumentDescription(after, before, +1));
        _logger.LogInformation("Document properties changed");
    }

    private void ApplyDocumentDescription(DocumentDescription target, DocumentDescription current, int direction)
    {
        var document = _documentService.GetCurrentDocument()
            ?? throw new InvalidOperationException("No document is open.");
        target.ApplyTo(document, current);
        FileState.PageEditsCount = Math.Max(0, FileState.PageEditsCount + direction);
        this.RaisePropertyChanged(nameof(SaveButtonText));
        this.RaisePropertyChanged(nameof(StatusBarText));
    }
}
