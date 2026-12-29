using System;
using System.Collections.Generic;
using System.ComponentModel;
using Avalonia;
using Avalonia.Threading;
using Excise.App.Models;
using Excise.App.ViewModels;
using Excise.Avalonia.Controls;
using Excise.Core.Document;

namespace Excise.App.Views;

/// <summary>
/// Connects one session to the <see cref="PdfViewerControl"/> that shows it: everything that the desktop's window
/// and the one-screen view (#2678) both need. Each of them adds what only it has. The viewer's properties and
/// commands are bound in XAML; this is what a binding cannot do.
/// </summary>
internal sealed class ViewerConnection
{
    private readonly PdfViewerControl _viewer;
    private readonly MainWindowViewModel _viewModel;
    private readonly Func<PdfPageRect?> _markedPlace;
    private PdfPageRect? _shownMarkedPlace;
    private bool _pageMarksPending;
    private bool _connected = true;

    /// <param name="markedPlace">The place to mark on its page while there are no search matches, such as the chosen comment's.</param>
    /// <param name="remember">Takes what to do when the session is no longer shown in this viewer.</param>
    internal ViewerConnection(
        PdfViewerControl viewer, MainWindowViewModel viewModel, Func<PdfPageRect?> markedPlace, Action<Action> remember)
    {
        _viewer = viewer;
        _viewModel = viewModel;
        _markedPlace = markedPlace;
        remember(() => _connected = false);

        viewer.DocumentWorkTracker = viewModel.DocumentWork;
        viewer.FormFieldRefusal = viewModel.RefusalToFill;
        viewer.FormFieldStore = viewModel.FormFields.StoreXfaValue;
        ConnectViewport(remember);
        ConnectDocument(remember);
        ConnectTyping(remember);
        ConnectMarks(remember);
    }

    private void ConnectViewport(Action<Action> remember)
    {
        // #1650: the page a "current page" command acts on, which is the page
        // filling the viewport rather than the one owning its top edge.
        Func<int?> mostVisiblePage = () => _viewer.MostVisiblePage;
        _viewModel.ViewerMostVisiblePageProvider = mostVisiblePage;
        remember(() =>
        {
            // The next view of this session may already have taken over.
            if (_viewModel.ViewerMostVisiblePageProvider == mostVisiblePage)
                _viewModel.ViewerMostVisiblePageProvider = null;
        });

        // Push the viewer's *visible* viewport (inside-the-scrollbars)
        // into the VM so Fit Width / Fit Page fit against what the user
        // actually sees, not the outer control bounds. Using outer
        // bounds gave a result ~16-20 DIPs too big — exactly the strip
        // a vertical scrollbar reserves — which made Fit Width pop a
        // horizontal scrollbar that then stole more space and broke
        // the fit recursively.
        void SetViewport(Size size)
        {
            _viewModel.ViewportWidth = size.Width;
            _viewModel.ViewportHeight = size.Height;
        }
        EventHandler<Size> viewportChanged = (_, size) => SetViewport(size);
        SetViewport(_viewer.GetVisibleViewportSize());
        _viewer.VisibleViewportChanged += viewportChanged;
        remember(() => _viewer.VisibleViewportChanged -= viewportChanged);
    }

    private void ConnectDocument(Action<Action> remember)
    {
        EventHandler preserveReadingPosition = (_, _) => _viewer.PreserveContinuousReadingPositionOnNextRebuild();
        _viewModel.PreserveReadingPositionRequested += preserveReadingPosition;
        remember(() => _viewModel.PreserveReadingPositionRequested -= preserveReadingPosition);

        EventHandler<PdfDocument> keepPagesOnScreen = (_, reopened) => _viewer.KeepPagesOnScreenUntilRendered(reopened);
        _viewModel.KeepPagesOnScreenRequested += keepPagesOnScreen;
        remember(() => _viewModel.KeepPagesOnScreenRequested -= keepPagesOnScreen);

        EventHandler structureChanged = (_, _) => _viewer.RefreshAfterStructureChange();
        _viewModel.DocumentStructureChanged += structureChanged;
        remember(() => _viewModel.DocumentStructureChanged -= structureChanged);
    }

    private void ConnectTyping(Action<Action> remember)
    {
        // Text typed in a field and not yet committed counts before a save or a close.
        EventHandler commitFormFieldTyping = (_, _) => _viewer.CommitFormFieldTyping();
        _viewModel.PageTyping.CommitFormFieldTypingRequested += commitFormFieldTyping;
        remember(() => _viewModel.PageTyping.CommitFormFieldTypingRequested -= commitFormFieldTyping);

        // #2664: what is being typed is unsaved work too.
        Func<IReadOnlyList<(PdfField Field, string Text)>> typing = _viewer.UncommittedFormFieldText;
        _viewModel.ReadUncommittedFormFieldText = typing;
        remember(() =>
        {
            if (_viewModel.ReadUncommittedFormFieldText == typing)
                _viewModel.ReadUncommittedFormFieldText = null;
        });
    }

    // ── marks: search matches, the matches listed to redact, or one place ──────────────────

    private void ConnectMarks(Action<Action> remember)
    {
        EventHandler marksChanged = (_, _) => UpdateMarks();
        EventHandler<PdfPageRect> reveal = (_, area) => Reveal(area);
        var search = _viewModel.Search;
        var comments = _viewModel.CommentsPane;
        var review = _viewModel.RedactionReview;
        search.SearchHighlightsChanged += marksChanged;
        search.SearchMatchRevealRequested += reveal;
        comments.RevealRequested += reveal;
        review.HighlightsChanged += marksChanged;
        _viewModel.PropertyChanged += OnViewModelChanged;
        remember(() =>
        {
            search.SearchHighlightsChanged -= marksChanged;
            search.SearchMatchRevealRequested -= reveal;
            comments.RevealRequested -= reveal;
            review.HighlightsChanged -= marksChanged;
            _viewModel.PropertyChanged -= OnViewModelChanged;
        });
        UpdateMarks();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainWindowViewModel.MarkedCommentArea) or nameof(MainWindowViewModel.MarkedHiddenContentArea):
                if (_markedPlace() != _shownMarkedPlace)
                    UpdateMarks();
                break;
            // The single-page view's marks are laid out once, for the page shown and the way it is turned (#2324).
            case nameof(MainWindowViewModel.DisplayPageNumber) or nameof(MainWindowViewModel.ShownViewRotation):
                UpdatePageMarksSoon();
                break;
        }
    }

    /// <summary>Scrolls to a place once a page gone to for it is laid out.</summary>
    internal void Reveal(PdfPageRect area) =>
        Dispatcher.UIThread.Post(() => _viewer.RevealPageArea(area), DispatcherPriority.Background);

    private void UpdateMarks()
    {
        _shownMarkedPlace = _markedPlace();
        var (marksOn, current) = Marks();
        _viewer.SetSearchHighlights(marksOn, current);
        _viewer.SetCurrentPageSearchHighlights(marksOn?.Invoke(_viewModel.DisplayPageNumber) ?? [], current);
    }

    /// <summary>After this turn, in which the viewer goes to the page or turns it.</summary>
    private void UpdatePageMarksSoon()
    {
        if (_pageMarksPending)
            return;
        _pageMarksPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _pageMarksPending = false;
            if (!_connected)
                return;
            var (marksOn, current) = Marks();
            _viewer.SetCurrentPageSearchHighlights(marksOn?.Invoke(_viewModel.DisplayPageNumber) ?? [], current);
        });
    }

    private (Func<int, IReadOnlyList<PdfPageRect>>? On, IReadOnlyList<PdfPageRect> Current) Marks()
    {
        if (_viewModel.RedactionReview is { IsListed: true } review)
            return (review.AreasOn, review.SelectedArea is { } selected ? [selected] : []);
        if (_viewModel.Search is { SearchMatches.Count: > 0 } search)
            return (search.GetPageSearchHighlights, search.CurrentSearchMatchArea);
        if (_markedPlace() is { } place)
            return (page => page == place.PageNumber ? [place] : [], [place]);
        return (null, []);
    }

    /// <summary>Preferences → Performance: tile budget, single-page cache and render concurrency.</summary>
    internal static void ApplyPerformance(PdfViewerControl viewer, PerformanceSettings settings)
    {
        viewer.ContinuousTileCacheByteBudget = settings.TileCacheBudgetBytes;
        if (viewer.SharedTileBudget is { } shared)
            shared.ByteBudget = settings.TileCacheBudgetBytes;
        viewer.SinglePageCacheCapacity = settings.SinglePageCachedPages;
        viewer.ContinuousRenderConcurrency = settings.RenderThreads;
    }
}
