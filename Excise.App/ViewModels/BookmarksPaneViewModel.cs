using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive;
using Excise.App.Models;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The reader's own bookmarks (#2379): bookmark the current page, list them in the sidebar, go to
/// one, rename and delete. One per page, stored by file path in the app's data
/// (<see cref="BookmarkStore"/>), so the PDF is never changed and a read-only one can be bookmarked.
/// </summary>
/// <remarks>
/// A bookmark follows its page when pages move. The stored page numbers are those of the file on
/// disk, so while page changes are unsaved nothing is stored; the save stores them for the file it
/// wrote, and closing without saving leaves the old ones, which still fit the old file.
/// </remarks>
internal sealed class BookmarksPaneViewModel : ViewModelBase
{
    private readonly BookmarkStore _store;
    private readonly ToastService _toastService;
    private readonly OpenDocument _document;
    private readonly PageNavigationViewModel _navigation;

    /// <summary>Every bookmark, those of removed pages included.</summary>
    private readonly List<ReaderBookmark> _all = [];
    private bool _pagesChanged;

    public BookmarksPaneViewModel(
        BookmarkStore store, ToastService toastService, OpenDocument document,
        PageNavigationViewModel navigation, DocumentLifecycle lifecycle)
    {
        _store = store;
        _toastService = toastService;
        _document = document;
        _navigation = navigation;
        lifecycle.Closing += (_, _) => Clear();

        ToggleCurrentPageCommand = ReactiveCommand.Create(ToggleCurrentPage);
        RenameCommand = ReactiveCommand.Create(BeginRename);
        DeleteCommand = ReactiveCommand.Create(DeleteSelected);
    }

    /// <summary>Pages were added, removed, moved or edited since the file was last saved.</summary>
    private bool HasUnsavedPageChanges =>
        _document.FileState is { RemovedPagesCount: > 0 } or { PageEditsCount: > 0 } or { UndoneSavedEditsCount: > 0 };

    /// <summary>Bookmark the current page, or remove its bookmark (Ctrl+D).</summary>
    public ReactiveCommand<Unit, Unit> ToggleCurrentPageCommand { get; }

    /// <summary>Type a name for the chosen bookmark, in its row.</summary>
    public ReactiveCommand<Unit, Unit> RenameCommand { get; }

    public ReactiveCommand<Unit, Unit> DeleteCommand { get; }

    private IReadOnlyList<ReaderBookmark> _rows = [];

    /// <summary>The bookmarks in page order.</summary>
    public IReadOnlyList<ReaderBookmark> Rows
    {
        get => _rows;
        private set => this.RaiseAndSetIfChanged(ref _rows, value);
    }

    /// <summary>The sidebar offers the pane only when there is a bookmark to show.</summary>
    public bool HasBookmarks => _rows.Count > 0;

    /// <summary>The current page has a bookmark: the menu item's check mark.</summary>
    public bool IsCurrentPageBookmarked => OnPage(_navigation.CurrentPageIndex + 1) != null;

    private ReaderBookmark? _selected;

    /// <summary>The chosen row. Choosing one goes to its page.</summary>
    public ReaderBookmark? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(value, _selected))
                return;
            SetSelected(value);
            RevealSelected();
        }
    }

    public bool HasSelection => _selected != null;

    /// <summary>Go to the chosen bookmark, also when it is chosen already and the reader has moved on.</summary>
    public void RevealSelected()
    {
        if (_selected is { PageNumber: > 0 } bookmark)
            _navigation.JumpTo(bookmark.PageNumber - 1);
    }

    /// <summary>Read the bookmarks of the document that just opened.</summary>
    internal void LoadForOpenDocument()
    {
        _all.Clear();
        _pagesChanged = false;
        var pageCount = _document.Pdf?.PageCount ?? 0;
        // A page past the end: another program shortened the file. It stays stored until the next change.
        foreach (var stored in _store.Load(_document.FilePath).Where(b => b.Page >= 1 && b.Page <= pageCount))
            _all.Add(Create(stored.Page, stored.Name ?? string.Empty));
        Refresh();
    }

    internal void RaiseCurrentPageChanged() => this.RaisePropertyChanged(nameof(IsCurrentPageBookmarked));

    /// <summary>After pages moved, were added or removed, or an undo of that: each bookmark follows its page.</summary>
    internal void SyncPages(PdfDocument document)
    {
        _pagesChanged = HasUnsavedPageChanges;
        if (_all.Count == 0)
            return;

        var numbers = new Dictionary<PdfDictionary, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < document.PageCount; i++)
            numbers[document.Pages[i].Dictionary] = i + 1;
        foreach (var bookmark in _all)
        {
            var page = bookmark.PageIdentity is { } identity ? numbers.GetValueOrDefault(identity) : 0;
            bookmark.MoveTo(page, page == 0 ? string.Empty : _navigation.LabelOf(page));
        }
        Refresh();
        Store();
    }

    /// <summary>
    /// The document was written to <paramref name="filePath"/> as it is now: store the bookmarks for
    /// that file. Save reopened the document, so each page has a new node.
    /// </summary>
    internal void DocumentSaved(string filePath, PdfDocument saved)
    {
        ShowInstance(saved);
        _pagesChanged = false;
        Store(filePath);
    }

    /// <summary>
    /// The document on screen is another instance with the same pages: after a save, or an undo or
    /// redo past one (#2617). A bookmark of a removed page keeps its old node, where undo finds it.
    /// </summary>
    internal void ShowInstance(PdfDocument document)
    {
        _pagesChanged = HasUnsavedPageChanges;
        foreach (var bookmark in _all.Where(b => b.PageNumber > 0 && b.PageNumber <= document.PageCount))
            bookmark.PageIdentity = document.Pages[bookmark.PageNumber - 1].Dictionary;
    }

    /// <summary>Put <paramref name="bookmark"/>'s typed name in place; blank goes back to the page number.</summary>
    internal void CommitRename(ReaderBookmark bookmark)
    {
        if (!bookmark.IsRenaming)
            return;
        bookmark.IsRenaming = false;
        var name = bookmark.EditedName.Trim();
        if (name == bookmark.Name)
            return;
        bookmark.Name = name;
        Store();
    }

    private void ToggleCurrentPage()
    {
        if (_document.Pdf is null)
            return;
        var page = _navigation.CurrentPageIndex + 1;
        if (OnPage(page) is { } existing)
        {
            Remove(existing);
            _toastService.ShowInfo(UiText.Format(Strings.BookmarkRemoved, existing.Heading));
            return;
        }

        var added = Create(page, string.Empty);
        _all.Add(added);
        Refresh();
        if (Store())
            _toastService.ShowSuccess(UiText.Format(Strings.Bookmarked, added.Heading));
    }

    private void BeginRename()
    {
        if (_selected is not { } bookmark)
            return;
        bookmark.EditedName = bookmark.Name;
        bookmark.IsRenaming = true;
    }

    private void DeleteSelected()
    {
        if (_selected is { } bookmark)
            Remove(bookmark);
    }

    private void Remove(ReaderBookmark bookmark)
    {
        _all.Remove(bookmark);
        Refresh();
        Store();
    }

    private ReaderBookmark Create(int pageNumber, string name) =>
        new(pageNumber, name, _navigation.LabelOf(pageNumber), _document.Pdf!.Pages[pageNumber - 1].Dictionary);

    private ReaderBookmark? OnPage(int pageNumber) => _rows.FirstOrDefault(b => b.PageNumber == pageNumber);

    private bool Store(string? filePath = null)
    {
        if (_pagesChanged)
            return true;
        var stored = _all.Where(b => b.PageNumber > 0)
            .OrderBy(b => b.PageNumber)
            .Select(b => new StoredBookmark(b.PageNumber, b.Name))
            .ToList();
        if (_store.Save(filePath ?? _document.FilePath, stored))
            return true;
        _toastService.ShowError(Strings.CouldNotSaveTheBookmarks, Strings.TheyWillBeGoneWhenThis);
        return false;
    }

    private void Clear()
    {
        _all.Clear();
        _pagesChanged = false;
        Refresh();
    }

    private void Refresh()
    {
        // Replacing the rows makes the list box drop its selection through the binding, so the
        // choice is taken before and put back after, without going to the page again.
        var chosen = _selected;
        SetSelected(null);
        Rows = _all.Where(b => b.PageNumber > 0).OrderBy(b => b.PageNumber).ToList();
        if (chosen != null && Rows.Contains(chosen))
            SetSelected(chosen);
        this.RaisePropertyChanged(nameof(HasBookmarks));
        RaiseCurrentPageChanged();
    }

    private void SetSelected(ReaderBookmark? bookmark)
    {
        _selected = bookmark;
        this.RaisePropertyChanged(nameof(Selected));
        this.RaisePropertyChanged(nameof(HasSelection));
    }
}
