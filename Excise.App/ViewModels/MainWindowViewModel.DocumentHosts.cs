using System.Threading.Tasks;
using Excise.App.Services.Recovery;
using ReactiveUI;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.ViewModels;

/// <summary>The window's own part in opening, saving and closing a document.</summary>
internal partial class MainWindowViewModel : IDocumentReloadHost, IDocumentSaveHost, IDocumentLoadHost, IDocumentCloseHost
{
    void IDocumentViewHost.RaiseStatusBarText() => this.RaisePropertyChanged(nameof(StatusBarText));

    void IDocumentViewHost.RefreshCurrentPageBindings() => RefreshCurrentPageBindings();

    void IDocumentReloadHost.RaiseDocumentStructureChanged() => DocumentStructureChanged?.Invoke(this, EventArgs.Empty);

    void IDocumentReloadHost.RaiseKeepPagesOnScreen(PdfCoreDocument saved) =>
        KeepPagesOnScreenRequested?.Invoke(this, saved);

    Task IDocumentSaveHost.ApplyAllRedactionsAsync() => ApplyAllRedactionsAsync();

    void IDocumentReplaceHost.ClearAreaAndTextSelection()
    {
        CurrentRedactionArea = default;
        TextSelection.Clear();
    }

    Task IDocumentLoadHost.RestoreUnsavedWorkAsync(RecoveredWork work) => RestoreUnsavedWorkAsync(work);

    Task IDocumentLoadHost.ShowErrorDialogAsync(string title, string message) => ShowErrorDialogAsync(title, message);

    Task IDocumentLoadHost.OfferToSaveSignedContentAsync(string signedPath, byte[] content) =>
        SignedFileContents.OfferToSaveAsync(signedPath, content);

    void IDocumentCloseHost.ClearSearch()
    {
        SearchText = string.Empty;
        // #1562: ClearSearch (not SearchMatches.Clear()) so the per-page match
        // index is emptied too, and drop the current page's highlight rects —
        // nothing else clears them when the page index is already 0.
        Search.ClearSearch();
        CurrentPageSearchHighlights.Clear();
        IsSearchVisible = false;
    }

    void IDocumentCloseHost.RaiseClosedDocumentState()
    {
        this.RaisePropertyChanged(nameof(CurrentRedactionArea));
        this.RaisePropertyChanged(nameof(CurrentTextSelectionPageArea));
        this.RaisePropertyChanged(nameof(IsRedactionMode));
        this.RaisePropertyChanged(nameof(ShowsExtendedOptionalContent));
        this.RaisePropertyChanged(nameof(ShowsDarkPages));
        this.RaisePropertyChanged(nameof(IsTypewriterMode));
    }
}
