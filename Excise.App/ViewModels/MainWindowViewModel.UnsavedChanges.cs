using System.ComponentModel;
using Excise.App.Services;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// #1233: the window's dirty state and title. The prompt itself is <see cref="UnsavedChangesGuard"/> (#2381).
/// </summary>
internal partial class MainWindowViewModel
{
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
    /// deliberately outlive a document close. A document a save or an import works on
    /// counts too (#2890), so that closing it waits.
    /// </remarks>
    public bool HasUnsavedDocumentChanges => _files.HasUnsavedDocumentChanges;

    /// <summary>
    /// The text of the system title bar (#1664, #1552/#1553): the document's
    /// name, marked when it has unsaved edits in the way each platform does
    /// (see <see cref="Workspace.DocumentWindowTitle"/>); the app name with no
    /// document. The window binds to this.
    /// </summary>
    public string WindowTitle => Workspace.DocumentWindowTitle.For(
        IsDocumentLoaded ? DocumentName : null,
        HasUnsavedDocumentChanges);

    private void RaiseWindowTitleWithDocumentState(PropertyChangedEventArgs e)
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
    public Task<bool> ConfirmDiscardUnsavedChangesAsync(string actionDescription) =>
        _files.ConfirmDiscardUnsavedChangesAsync(actionDescription);

    /// <inheritdoc cref="UnsavedChangesGuard.AskAsync"/>
    public Task<UnsavedChangesDecision> AskAboutUnsavedChangesAsync(string actionDescription) =>
        _files.AskAboutUnsavedChangesAsync(actionDescription);
}
