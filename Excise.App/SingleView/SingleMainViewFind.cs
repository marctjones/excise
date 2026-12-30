using System;
using Avalonia.Interactivity;
using Excise.App.ViewModels;
using Excise.Core.Document;

namespace Excise.App.SingleView;

/// <summary>Find on the one-screen view: the bar and what it does to the rest of the screen (#2692).</summary>
internal sealed class SingleMainViewFind
{
    private readonly SingleMainView _view;
    private bool _wentToMatch;

    internal SingleMainViewFind(SingleMainView view) => _view = view;

    internal void Connect(MainWindowViewModel viewModel)
    {
        var search = viewModel.Search;
        EventHandler<PdfPageRect> matchReached = (_, _) => _wentToMatch = true;
        EventHandler focusField = (_, _) => _view.Find.FocusField();
        search.SearchMatchRevealRequested += matchReached;
        search.SearchFocusRequested += focusField;
        _view.Disconnect.Add(() =>
        {
            search.SearchMatchRevealRequested -= matchReached;
            search.SearchFocusRequested -= focusField;
        });
    }

    internal void ShowFind(bool show)
    {
        if (_view.Find.IsVisible == show)
            return;
        if (show && _view.FormBar.IsVisible)
            _view.FinishFillingIn();
        _view.Find.IsVisible = show;
        if (show)
            _view.PagesBeside &= _view.IsTablet; // there it comes back when Find closes
        else
        {
            _view.Viewer.Focus();
            if (_wentToMatch)
                _view.HideBars();
        }
        _wentToMatch = false;
        _view.UpdateLayout();
        _view.Arrange();
    }

    internal void OnFindCoverageChanged(object? sender, EventArgs e) => _view.Arrange();

    internal void OnFindTypingFinished(object? sender, EventArgs e) => _view.Viewer.Focus();

    internal void OnFindOptionsRequested(object? sender, EventArgs e) =>
        _ = _view.Panels.CreateSheet(Strings.FindOptions, new FindOptions()).ShowAsync<object?>();

    internal void OnSideFindClicked(object? sender, RoutedEventArgs e)
    {
        var command = _view.Find.IsVisible ? _view.Connected?.Search.CloseSearchCommand : _view.Connected?.Search.ShowSearchCommand;
        command?.Execute().Subscribe();
    }

    internal void OnFindSelectionClicked(object? sender, RoutedEventArgs e)
    {
        if (_view.Connected is not { } viewModel)
            return;
        viewModel.SelectionFind.UseSelectionForFindCommand.Execute().Subscribe();
        _view.Viewer.ClearTextSelection();
    }
}
