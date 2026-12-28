using System.Threading.Tasks;
using Excise.App.Services;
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

/// <summary>What <see cref="DocumentSaveActions"/> needs from the window before anything is written.</summary>
internal interface IDocumentSaveHost
{
    /// <summary>Text still being typed on the page becomes an edit (#2284).</summary>
    void FinishTypingOnPage();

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

/// <summary>What <see cref="DocumentCloseActions"/> needs from the window: emptying the state that is its own.</summary>
internal interface IDocumentCloseHost : IDocumentViewHost
{
    /// <summary>The status line's text for work in progress.</summary>
    string OperationStatus { get; set; }

    void ClearAreaAndTextSelection();

    /// <summary>Empty the search and close its bar.</summary>
    void ClearSearch();

    /// <summary>Raise the window's own properties that a closed document changes.</summary>
    void RaiseClosedDocumentState();
}
