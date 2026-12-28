using System;
using System.Threading.Tasks;
using Excise.Core.Encryption;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>Document Properties (#2498).</summary>
internal sealed class DocumentPropertyActions
{
    private readonly MainWindowViewModel _vm;
    private readonly OpenDocument _document;

    internal DocumentPropertyActions(MainWindowViewModel vm, OpenDocument document)
    {
        _vm = vm;
        _document = document;
    }

    internal async Task ShowDocumentPropertiesAsync()
    {
        var document = _vm._documentService.GetCurrentDocument();
        if (document == null)
            return;

        var canEdit = _vm.IgnoreDocumentPermissions || document.EffectivePermissions.Allows(DocumentAction.ModifyContents);
        var dialog = new DocumentPropertiesDialogViewModel(
            DocumentDescription.Of(document),
            DocumentPropertiesDialogViewModel.DescribeFile(document, _document.FilePath, _vm.Security.HasOpenPassword),
            canEdit);
        if (!await _vm.ShowAppDialogAsync(dialog) || !dialog.HasChanges)
            return;

        if (!ReferenceEquals(document, _vm._documentService.GetCurrentDocument()))
            return;

        ApplyDocumentDescription(dialog.Edited, dialog.Original, +1);
        var before = dialog.Original;
        var after = dialog.Edited;
        _vm._history.Push("Document properties",
            undo: () => ApplyDocumentDescription(before, after, -1),
            redo: () => ApplyDocumentDescription(after, before, +1));
        _vm._logger.LogInformation("Document properties changed");
    }

    private void ApplyDocumentDescription(DocumentDescription target, DocumentDescription current, int direction)
    {
        var document = _vm._documentService.GetCurrentDocument()
            ?? throw new InvalidOperationException("No document is open.");
        target.ApplyTo(document, current);
        _document.FileState.PageEditsCount = Math.Max(0, _document.FileState.PageEditsCount + direction);
        _document.RaiseEditsChanged();
    }
}
