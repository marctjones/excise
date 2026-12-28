using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.Services.Recovery;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.ViewModels;

/// <summary>What replacing the document on screen, for any reason, asks of the window.</summary>
internal interface IDocumentViewHost
{
    void RaiseStatusBarText();

    /// <summary>Publish what is derived from the current page again: the pages changed, or the instance did.</summary>
    void RefreshCurrentPageBindings();
}

/// <summary>What <see cref="DocumentReloadActions"/> needs from the window: its viewer.</summary>
internal interface IDocumentReloadHost : IDocumentViewHost
{
    /// <summary>The pages changed but the instance did not (#917): the viewer lays them out again.</summary>
    void RaiseDocumentStructureChanged();

    /// <summary><paramref name="saved"/> has the pages now drawn, so they stay up until it has drawn its own (#1876).</summary>
    void RaiseKeepPagesOnScreen(PdfCoreDocument saved);
}

/// <summary>What <see cref="DocumentSaveActions"/> needs from the window.</summary>
internal interface IDocumentSaveHost
{
    /// <summary>Write a redacted copy instead: an original is never saved with its marks applied.</summary>
    Task ApplyAllRedactionsAsync();
}

/// <summary>Asking about unsaved changes before a step that would lose them.</summary>
internal interface IUnsavedChangesPrompt
{
    /// <inheritdoc cref="UnsavedChangesGuard.ConfirmDiscardUnsavedChangesAsync"/>
    Task<bool> ConfirmDiscardUnsavedChangesAsync(string actionDescription);

    /// <inheritdoc cref="UnsavedChangesGuard.AskAsync"/>
    Task<UnsavedChangesDecision> AskAboutUnsavedChangesAsync(string actionDescription);
}

/// <summary>What opening and closing a document both ask of the window.</summary>
internal interface IDocumentReplaceHost : IDocumentViewHost
{
    /// <summary>The status line's text for work in progress.</summary>
    string OperationStatus { get; set; }

    void ClearAreaAndTextSelection();
}

/// <summary>What <see cref="DocumentLoadActions"/> needs from the window.</summary>
internal interface IDocumentLoadHost : IDocumentReplaceHost
{
    /// <summary>The search bar is open, so the new document's text is wanted at once (#2311).</summary>
    bool IsSearchVisible { get; }

    /// <summary>Put the unsaved work a crash left behind over the file just loaded (#2664).</summary>
    Task RestoreUnsavedWorkAsync(RecoveredWork work);

    Task ShowErrorDialogAsync(string title, string message);

    /// <inheritdoc cref="SignedFileContentActions.OfferToSaveAsync"/>
    Task OfferToSaveSignedContentAsync(string signedPath, byte[] content);
}

/// <summary>What <see cref="DocumentCloseActions"/> needs from the window: emptying the state that is its own.</summary>
internal interface IDocumentCloseHost : IDocumentReplaceHost
{
    /// <summary>Empty the search and close its bar.</summary>
    void ClearSearch();

    /// <summary>Raise the window's own properties that a closed document changes.</summary>
    void RaiseClosedDocumentState();
}
