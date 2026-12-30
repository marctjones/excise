using System.Reactive;
using System;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>Document Properties (#2498).</summary>
internal sealed class DocumentPropertyActions
{
    private readonly ILogger _logger;
    private readonly OpenDocument _document;
    private readonly PdfDocumentService _documentService;
    private readonly DocumentPermissionGate _permissions;
    private readonly DocumentSecurityActions _security;
    private readonly EditHistoryService _history;
    private readonly Func<object, Task<bool>> _showDialog;

    internal DocumentPropertyActions(
        ILogger logger,
        OpenDocument document,
        PdfDocumentService documentService,
        DocumentPermissionGate permissions,
        DocumentSecurityActions security,
        EditHistoryService history,
        Func<object, Task<bool>> showDialog)
    {
        _logger = logger;
        _document = document;
        _documentService = documentService;
        _permissions = permissions;
        _security = security;
        _history = history;
        _showDialog = showDialog;
        DocumentPropertiesCommand = ReactiveCommand.CreateFromTask(ShowDocumentPropertiesAsync);
        DocumentPropertiesCommand.ThrownExceptions.Subscribe(ex =>
            _logger.LogError(ex, "DocumentPropertiesCommand threw exception"));
    }

    public ReactiveCommand<Unit, Unit> DocumentPropertiesCommand { get; }

    internal async Task ShowDocumentPropertiesAsync()
    {
        var document = _documentService.GetCurrentDocument();
        if (document == null)
            return;

        var canEdit = _permissions.IgnoreDocumentPermissions || document.EffectivePermissions.Allows(DocumentAction.ModifyContents);
        var dialog = new DocumentPropertiesDialogViewModel(
            DocumentDescription.Of(document),
            DocumentPropertiesDialogViewModel.DescribeFile(document, _document.FilePath, _security.HasOpenPassword),
            canEdit);
        if (!await _showDialog(dialog) || !dialog.HasChanges)
            return;

        if (!ReferenceEquals(document, _documentService.GetCurrentDocument()))
            return;

        ApplyDocumentDescription(dialog.Edited, dialog.Original, +1);
        var before = dialog.Original;
        var after = dialog.Edited;
        _history.Push(Strings.DocumentProperties2,
            undo: () => ApplyDocumentDescription(before, after, -1),
            redo: () => ApplyDocumentDescription(after, before, +1));
        _logger.LogInformation("Document properties changed");
    }

    private void ApplyDocumentDescription(DocumentDescription target, DocumentDescription current, int direction)
    {
        var document = _documentService.GetCurrentDocument()
            ?? throw new InvalidOperationException(Strings.NoDocumentIsOpen);
        target.ApplyTo(document, current);
        _document.FileState.PageEditsCount = Math.Max(0, _document.FileState.PageEditsCount + direction);
        _document.RaiseEditsChanged();
    }
}
