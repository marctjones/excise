using System;
using System.Collections.Generic;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Excise.App.ViewModels;
using Excise.Core.Document;

namespace Excise.App.SingleView;

/// <summary>Find on the one-screen view: the bar, the matches, and the match marks (#2692).</summary>
internal sealed class SingleMainViewFind
{
    private readonly SingleMainView _view;
    private bool _wentToMatch;

    internal SingleMainViewFind(SingleMainView view) => _view = view;

    internal void ConnectMarks(MainWindowViewModel viewModel)
    {
        var search = viewModel.Search;
        var comments = viewModel.CommentsPane;
        EventHandler matchesChanged = (_, _) => UpdateMarks(viewModel);
        System.ComponentModel.PropertyChangedEventHandler commentsChanged = (_, e) =>
        {
            if (e.PropertyName == nameof(CommentsPaneViewModel.SelectedArea))
                UpdateMarks(viewModel);
        };
        EventHandler<PdfPageRect> reveal = (_, area) =>
            Dispatcher.UIThread.Post(() => _view.Viewer.RevealPageArea(area), DispatcherPriority.Background);
        EventHandler<PdfPageRect> matchReached = (_, _) => _wentToMatch = true;
        EventHandler focusField = (_, _) => _view.Find.FocusField();

        search.SearchHighlightsChanged += matchesChanged;
        search.SearchMatchRevealRequested += reveal;
        search.SearchMatchRevealRequested += matchReached;
        search.SearchFocusRequested += focusField;
        comments.PropertyChanged += commentsChanged;
        comments.RevealRequested += reveal;
        _view.Disconnect.Add(() =>
        {
            search.SearchHighlightsChanged -= matchesChanged;
            search.SearchMatchRevealRequested -= reveal;
            search.SearchMatchRevealRequested -= matchReached;
            search.SearchFocusRequested -= focusField;
            comments.PropertyChanged -= commentsChanged;
            comments.RevealRequested -= reveal;
        });
        UpdateMarks(viewModel);
    }

    internal void UpdateMarks(MainWindowViewModel viewModel)
    {
        var (marksOn, current) = Marks(viewModel);
        _view.Viewer.SetSearchHighlights(marksOn, current);
        UpdateSinglePageMarks(viewModel);
    }

    internal void UpdateSinglePageMarks(MainWindowViewModel viewModel)
    {
        var (marksOn, current) = Marks(viewModel);
        _view.Viewer.SetCurrentPageSearchHighlights(marksOn?.Invoke(viewModel.DisplayPageNumber) ?? [], current);
    }

    private static (Func<int, IReadOnlyList<PdfPageRect>>? On, IReadOnlyList<PdfPageRect> Current) Marks(MainWindowViewModel viewModel)
    {
        var search = viewModel.Search;
        if (search.SearchMatches.Count > 0)
            return (search.GetPageSearchHighlights, search.CurrentSearchMatchArea);
        if (viewModel.CommentsPane.SelectedArea is { } comment)
            return (page => page == comment.PageNumber ? [comment] : [], [comment]);
        return (null, []);
    }

    internal void ShowFind(bool show)
    {
        if (_view.Find.IsVisible == show)
            return;
        if (show && _view.FormBar.IsVisible)
            _view.FinishFillingIn();
        _view.Find.IsVisible = show;
        if (show)
            _view.PagesBeside = false;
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
        _ = _view.Panels.CreateSheet("Find options", new FindOptions()).ShowAsync<object?>();

    internal void OnSideFindClicked(object? sender, RoutedEventArgs e)
    {
        var command = _view.Find.IsVisible ? _view.Connected?.CloseSearchCommand : _view.Connected?.ShowSearchCommand;
        command?.Execute().Subscribe();
    }

    internal void OnFindSelectionClicked(object? sender, RoutedEventArgs e)
    {
        if (_view.Connected is not { } viewModel)
            return;
        viewModel.UseSelectionForFindCommand.Execute().Subscribe();
        _view.Viewer.ClearTextSelection();
    }
}
