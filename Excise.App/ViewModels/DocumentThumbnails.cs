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

    public void Reset() => _session.Reset();

    /// <inheritdoc cref="ThumbnailSidebarSession.NotifyActivity"/>
    public void NotifyActivity() => _session.NotifyActivity();
}
