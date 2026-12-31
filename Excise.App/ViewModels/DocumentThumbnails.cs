using Excise.App.Models;
using Excise.Core.Document;

namespace Excise.App.ViewModels;

/// <summary>
/// The sidebar's thumbnails for the open document: they start again whenever its pages or its
/// instance change, and the selection starts again with them.
/// </summary>
internal sealed class DocumentThumbnails
{
    private readonly ThumbnailSidebarSession _session;
    private readonly PageSelection _selection;
    private readonly PageNavigationViewModel _navigation;
    private long _unsavedVersion;

    public DocumentThumbnails(ThumbnailSidebarSession session, PageSelection selection, PageNavigationViewModel navigation)
    {
        _session = session;
        _selection = selection;
        _navigation = navigation;
    }

    public void Start(string filePath, PdfDocument document, string? cacheSalt = null)
    {
        _session.Start(filePath, document, document.PageCount, _selection.Track, cacheSalt);
        _selection.ShowCurrentPage(_navigation.CurrentPageIndex);
        _selection.RaiseChanged();
    }

    /// <summary>
    /// Show what an edit changed: only the changed pages are drawn again where the pages stayed the same, and everything
    /// starts again where they did not.
    /// </summary>
    public void Follow(string filePath, PdfDocument document, DocumentChange change)
    {
        const DocumentChangeKinds starts = DocumentChangeKinds.PageOrder | DocumentChangeKinds.Saved;
        if ((change.Kinds & starts) == 0 && _session.Shows(document))
            _session.PagesChanged(change.Pages);
        else if (string.IsNullOrWhiteSpace(filePath))
            Reset();
        else
            Start(filePath, document,
                (change.Kinds & DocumentChangeKinds.Saved) != 0 ? null : $"memory-version-{++_unsavedVersion}");
    }

    public void Reset() => _session.Reset();

    /// <inheritdoc cref="ThumbnailSidebarSession.NotifyActivity"/>
    public void NotifyActivity() => _session.NotifyActivity();
}
