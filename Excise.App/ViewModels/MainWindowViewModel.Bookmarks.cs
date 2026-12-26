using System.ComponentModel;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>The reader's own bookmarks (#2379) on the main view-model: they live in <see cref="BookmarksPaneViewModel"/>.</summary>
internal partial class MainWindowViewModel : IBookmarksPaneHost
{
    /// <summary>The Bookmarks pane; XAML binds to it directly.</summary>
    public BookmarksPaneViewModel BookmarksPane { get; private set; }

    /// <inheritdoc cref="BookmarksPaneViewModel.HasBookmarks"/>
    public bool HasBookmarks => BookmarksPane.HasBookmarks;

    private void OnBookmarksPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BookmarksPaneViewModel.HasBookmarks))
            this.RaisePropertyChanged(nameof(HasBookmarks));
    }

    string IBookmarksPaneHost.CurrentFilePath => DocumentPath;

    void IBookmarksPaneHost.JumpToPage(int pageIndex) => Navigation.JumpTo(pageIndex);

    string IBookmarksPaneHost.PageLabel(int pageNumber) => Navigation.LabelOf(pageNumber);

    bool IBookmarksPaneHost.HasUnsavedPageChanges =>
        FileState.RemovedPagesCount > 0 || FileState.PageEditsCount > 0 || FileState.UndoneSavedEditsCount > 0;
}
