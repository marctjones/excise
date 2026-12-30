using System;
using System.Linq;
using System.Reactive;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// What the page commands act on and which of them can run (#2411): the marked thumbnails, or the page
/// on screen when none is marked. The thumbnails' clicks and keys come here too.
/// </summary>
internal sealed class PageCommandsViewModel : ViewModelBase
{
    private readonly OpenDocument _document;
    private readonly PageSelection _selection;
    private readonly PageNavigationViewModel _navigation;
    private readonly Func<int> _pageOnScreen;

    /// <param name="pageOnScreen">The 0-based index of the page a command takes when none is marked (#1650).</param>
    public PageCommandsViewModel(
        OpenDocument document, PageSelection selection, PageNavigationViewModel navigation, Func<int> pageOnScreen)
    {
        _document = document;
        _selection = selection;
        _navigation = navigation;
        _pageOnScreen = pageOnScreen;
        ClearSelectedPagesCommand = ReactiveCommand.Create(selection.Clear);
        selection.Changed += (_, _) => RaiseSelectionChanged();
    }

    /// <summary>Escape in the thumbnails clears the page selection (#2411).</summary>
    public ReactiveCommand<Unit, Unit> ClearSelectedPagesCommand { get; }

    public int SelectedPageCount => _selection.Count;
    public bool HasSelectedPages => SelectedPageCount > 0;

    /// <inheritdoc cref="PageSelection.Summary"/>
    public string PageSelectionSummary => _selection.Summary;

    /// <inheritdoc cref="PageSelection.CommandTarget"/>
    public string PageCommandTarget => _selection.CommandTarget;

    /// <summary>Remove Pages is enabled while at least one page would remain (#2411).</summary>
    public bool CanRemovePages => _document.IsLoaded && Math.Max(1, SelectedPageCount) < _document.PageCount;

    /// <summary>
    /// Move Pages Earlier: a selected page can move, or (no selection) the page the command acts on
    /// is not the first (#2441).
    /// </summary>
    public bool CanMovePagesEarlier => _document.IsLoaded
        && (HasSelectedPages ? _selection.Indices.Any(i => i > 0) : _pageOnScreen() > 0);

    /// <summary>
    /// Move Pages Later: a selected page can move, or (no selection) the page the command acts on
    /// is not the last (#2441).
    /// </summary>
    public bool CanMovePagesLater => _document.IsLoaded
        && (HasSelectedPages
            ? _selection.Indices.Any(i => i < _document.PageCount - 1)
            : _pageOnScreen() < _document.PageCount - 1);

    /// <summary>Move Pages To (#2597): at least one page stays put for the others to move past.</summary>
    public bool CanMovePagesTo => _document.IsLoaded && Math.Max(1, SelectedPageCount) < _document.PageCount;

    /// <inheritdoc cref="PageSelection.Click"/>
    internal bool SelectThumbnail(int pageIndex, bool toggle, bool extend) =>
        _selection.Click(pageIndex, toggle, extend, _navigation.CurrentPageIndex);

    /// <summary>
    /// A click or key on a thumbnail (#2472): select by <see cref="PageSelection.Click"/>'s rules,
    /// and go to the page when they say a plain click does.
    /// </summary>
    internal void ActivateThumbnail(int pageIndex, bool toggle, bool extend)
    {
        if (SelectThumbnail(pageIndex, toggle, extend))
            _navigation.GoToPage(pageIndex);
    }

    /// <summary>The document, its number of pages or the page on screen changed.</summary>
    internal void RaiseAvailability()
    {
        this.RaisePropertyChanged(nameof(CanRemovePages));
        this.RaisePropertyChanged(nameof(CanMovePagesEarlier));
        this.RaisePropertyChanged(nameof(CanMovePagesLater));
        this.RaisePropertyChanged(nameof(CanMovePagesTo));
    }

    private void RaiseSelectionChanged()
    {
        this.RaisePropertyChanged(nameof(SelectedPageCount));
        this.RaisePropertyChanged(nameof(HasSelectedPages));
        this.RaisePropertyChanged(nameof(PageSelectionSummary));
        this.RaisePropertyChanged(nameof(PageCommandTarget));
        RaiseAvailability();
    }
}
