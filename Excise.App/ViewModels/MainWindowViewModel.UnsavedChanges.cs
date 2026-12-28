using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Excise.App.Services;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// #1233: the window's dirty state and title. The prompt itself is <see cref="UnsavedChangesGuard"/> (#2381).
/// </summary>
internal partial class MainWindowViewModel : IUnsavedChangesHost, IUnsavedChangesPrompt
{
    internal UnsavedChangesGuard UnsavedChanges { get; private set; }

    /// <summary>
    /// Whether a destructive transition would lose work right now.
    /// </summary>
    /// <remarks>
    /// Exposed so the view's <c>Closing</c> handler can decide synchronously
    /// whether it must cancel the close at all — the prompt itself is async,
    /// but this question is not, and the overwhelmingly common case (nothing
    /// dirty) must close without a round trip through the dispatcher.
    /// Combines the document-loaded check with
    /// <c>DocumentStateManager.HasUnsavedChanges</c>, whose counters
    /// deliberately outlive a document close.
    /// </remarks>
    public bool HasUnsavedDocumentChanges =>
        _documentService.IsDocumentLoaded && FileState.HasUnsavedChanges;

    /// <summary>
    /// The text of the system title bar (#1664, #1552/#1553): the document's
    /// name, marked when it has unsaved edits in the way each platform does
    /// (see <see cref="Workspace.DocumentWindowTitle"/>); the app name with no
    /// document. The window binds to this.
    /// </summary>
    public string WindowTitle => Workspace.DocumentWindowTitle.For(
        IsDocumentLoaded ? DocumentName : null,
        HasUnsavedDocumentChanges);

    private void RaiseWindowTitleWithDocumentState(object? sender, PropertyChangedEventArgs e)
    {
        // Dirty-state changes raise SaveButtonText; a null name means "all".
        if (e.PropertyName is null
            or nameof(DocumentName)
            or nameof(IsDocumentLoaded)
            or nameof(SaveButtonText))
        {
            this.RaisePropertyChanged(nameof(WindowTitle));
            this.RaisePropertyChanged(nameof(HasUnsavedDocumentChanges));
        }
    }

    /// <inheritdoc cref="UnsavedChangesGuard.UnsavedChangesAnswer"/>
    internal Func<UnsavedChangesDecision>? UnsavedChangesAnswer
    {
        get => UnsavedChanges.UnsavedChangesAnswer;
        set => UnsavedChanges.UnsavedChangesAnswer = value;
    }

    /// <inheritdoc cref="UnsavedChangesGuard.ConfirmDiscardUnsavedChangesAsync"/>
    /// <remarks>
    /// A form field, text box or note still being typed is written first (#2284, #2455), so it
    /// counts as unsaved work rather than vanishing with the window.
    /// </remarks>
    public async Task<bool> ConfirmDiscardUnsavedChangesAsync(string actionDescription)
    {
        await CommitTypingAsync();
        return await UnsavedChanges.ConfirmDiscardUnsavedChangesAsync(actionDescription);
    }

    /// <inheritdoc cref="UnsavedChangesGuard.AskAsync"/>
    public async Task<UnsavedChangesDecision> AskAboutUnsavedChangesAsync(string actionDescription)
    {
        await CommitTypingAsync();
        return await UnsavedChanges.AskAsync(actionDescription);
    }

    private Task CommitTypingAsync()
    {
        CommitFormFieldTypingRequested?.Invoke(this, EventArgs.Empty);
        FinishDrawing();
        return CommitOpenOnPageEditorsAsync();
    }

    Task<bool> IUnsavedChangesHost.SaveFileAsync(SaveOverOriginalDecision? original, MarkedAreasDecision? marks) =>
        DocumentSave.SaveFileAsync(original, marks);

    int IUnsavedChangesHost.CountMarkedAreas() => OutgoingCopies.CountMarks();
}
