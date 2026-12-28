using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Excise.App.ViewModels;
using Excise.Avalonia.Controls;
using Excise.Core.Document;

namespace Excise.App.Views;

/// <summary>
/// Connect the session this window shows to its <see cref="PdfViewerControl"/>:
/// work tracking, form-field refusal, viewport, scroll, structure changes, and
/// the search, comment, hidden-content and redaction overlays drawn on the page.
/// Overlay drawing is view wiring that cannot be bound; the connection owns
/// talking to the viewer.
/// </summary>
internal sealed class MainWindowViewerConnection
{
    private readonly MainWindow _window;
    private bool _searchHighlightsCanvasPending;
    private PdfPageRect? _markedPlace;

    public MainWindowViewerConnection(MainWindow window) => _window = window;

    internal void Connect(MainWindowViewModel viewModel)
    {
        var viewer = _window.Viewer;
        if (viewer != null)
        {
            viewer.DocumentWorkTracker = viewModel.DocumentWork;
            viewer.FormFieldRefusal = viewModel.RefusalToFill;
        }

        var highlights = viewModel.CurrentPageSearchHighlights;
        highlights.CollectionChanged += OnSearchHighlightsChanged;
        _window.SessionBinding.Remember(() => highlights.CollectionChanged -= OnSearchHighlightsChanged);

        var search = viewModel.Search;
        search.SearchHighlightsChanged += OnSearchResultsChanged;
        search.SearchMatchRevealRequested += OnSearchMatchRevealRequested;
        _window.SessionBinding.Remember(() =>
        {
            search.SearchHighlightsChanged -= OnSearchResultsChanged;
            search.SearchMatchRevealRequested -= OnSearchMatchRevealRequested;
        });

        var comments = viewModel.CommentsPane;
        comments.RevealRequested += OnSearchMatchRevealRequested;
        viewModel.PropertyChanged += OnMarkedPlaceChanged;
        _window.SessionBinding.Remember(() =>
        {
            comments.RevealRequested -= OnSearchMatchRevealRequested;
            viewModel.PropertyChanged -= OnMarkedPlaceChanged;
        });

        var hidden = viewModel.HiddenContent;
        hidden.RevealRequested += OnSearchMatchRevealRequested;
        _window.SessionBinding.Remember(() => hidden.RevealRequested -= OnSearchMatchRevealRequested);

        var review = viewModel.RedactionReview;
        review.HighlightsChanged += OnSearchResultsChanged;
        review.RevealRequested += OnSearchMatchRevealRequested;
        review.ListReady += _window.OnRedactionReviewReady;
        _window.SessionBinding.Remember(() =>
        {
            review.HighlightsChanged -= OnSearchResultsChanged;
            review.RevealRequested -= OnSearchMatchRevealRequested;
            review.ListReady -= _window.OnRedactionReviewReady;
        });

        var formFields = viewModel.FormFields;
        formFields.XfaRowRevealRequested += OnXfaRowRevealRequested;
        _window.SessionBinding.Remember(() => formFields.XfaRowRevealRequested -= OnXfaRowRevealRequested);

        var pending = viewModel.RedactionWorkflow.PendingRedactions;
        var applied = viewModel.RedactionWorkflow.AppliedRedactions;
        pending.CollectionChanged += OnRedactionsChanged;
        applied.CollectionChanged += OnRedactionsChanged;
        _window.SessionBinding.Remember(() =>
        {
            pending.CollectionChanged -= OnRedactionsChanged;
            applied.CollectionChanged -= OnRedactionsChanged;
        });

        viewModel.AnnotationEdits.Changed += OnAnnotationsChanged;
        _window.SessionBinding.Remember(() => viewModel.AnnotationEdits.Changed -= OnAnnotationsChanged);

        EventHandler preserveReadingPosition = (_, _) =>
            _window.Viewer?.PreserveContinuousReadingPositionOnNextRebuild();
        viewModel.PreserveReadingPositionRequested += preserveReadingPosition;
        _window.SessionBinding.Remember(() => viewModel.PreserveReadingPositionRequested -= preserveReadingPosition);

        EventHandler<PdfDocument> keepPagesOnScreen = (_, reopened) =>
            _window.Viewer?.KeepPagesOnScreenUntilRendered(reopened);
        viewModel.KeepPagesOnScreenRequested += keepPagesOnScreen;
        _window.SessionBinding.Remember(() => viewModel.KeepPagesOnScreenRequested -= keepPagesOnScreen);

        EventHandler commitFormFieldTyping = (_, _) => _window.Viewer?.CommitFormFieldTyping();
        viewModel.PageTyping.CommitFormFieldTypingRequested += commitFormFieldTyping;
        _window.SessionBinding.Remember(() => viewModel.PageTyping.CommitFormFieldTypingRequested -= commitFormFieldTyping);
        viewModel.ReadUncommittedFormFieldText = () => _window.Viewer?.UncommittedFormFieldText() ?? [];
        _window.SessionBinding.Remember(() => viewModel.ReadUncommittedFormFieldText = null);

        EventHandler<int> finishDrawing = (_, minimumPoints) => _window.Viewer?.FinishPathInProgress(minimumPoints);
        viewModel.PageTyping.FinishDrawingRequested += finishDrawing;
        _window.SessionBinding.Remember(() => viewModel.PageTyping.FinishDrawingRequested -= finishDrawing);

        EventHandler structureChanged = (_, _) => _window.Viewer?.RefreshAfterStructureChange();
        viewModel.DocumentStructureChanged += structureChanged;
        _window.SessionBinding.Remember(() => viewModel.DocumentStructureChanged -= structureChanged);

        EventHandler selectAllRequested = (_, _) =>
        {
            if (_window.FocusManager?.GetFocusedElement() is TextBox box)
                box.SelectAll();
            else
                viewModel.ClipboardEdit.SelectAllPageText(() => _window.Viewer?.SelectAllText());
        };
        viewModel.ClipboardEdit.SelectAllTextRequested += selectAllRequested;
        _window.SessionBinding.Remember(() => viewModel.ClipboardEdit.SelectAllTextRequested -= selectAllRequested);

        viewModel.PageAreaRevealRequested += OnSearchMatchRevealRequested;
        _window.SessionBinding.Remember(() => viewModel.PageAreaRevealRequested -= OnSearchMatchRevealRequested);

        if (viewer != null)
        {
            EventHandler<Size> viewportChanged = (_, size) =>
            {
                viewModel.ViewportWidth = size.Width;
                viewModel.ViewportHeight = size.Height;
            };
            viewer.VisibleViewportChanged += viewportChanged;
            _window.SessionBinding.Remember(() => viewer.VisibleViewportChanged -= viewportChanged);

            EventHandler<ScrollChangedEventArgs> scrolled = (_, _) =>
            {
                _window.RepositionStickyNotePopup(viewModel);
                _window.RepositionFreeTextEditor(viewModel);
                _window.FollowPlacementAfterScroll(viewModel);
            };
            viewer.AddHandler(ScrollViewer.ScrollChangedEvent, scrolled);
            _window.SessionBinding.Remember(() => viewer.RemoveHandler(ScrollViewer.ScrollChangedEvent, scrolled));
        }
    }

    private void OnSearchHighlightsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_searchHighlightsCanvasPending)
            return;
        _searchHighlightsCanvasPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _searchHighlightsCanvasPending = false;
            UpdateSearchHighlightsCanvas();
        });
    }

    internal void UpdateSearchHighlightsCanvas()
    {
        if (_window.Viewer is not { } viewer)
            return;

        if (_window.DataContext is not MainWindowViewModel viewModel)
        {
            viewer.ClearSearchHighlights();
            return;
        }

        if (viewModel.RedactionReview is { IsListed: true } review)
        {
            viewer.SetCurrentPageSearchHighlights(review.AreasOn(viewModel.DisplayPageNumber), review.SelectedArea);
            return;
        }

        if (MarkedPlace(viewModel) is { } place)
        {
            viewer.SetCurrentPageSearchHighlights(
                place.PageNumber == viewModel.DisplayPageNumber ? [place] : [], place);
            return;
        }

        viewer.SetCurrentPageSearchHighlights(
            viewModel.CurrentPageSearchHighlights, viewModel.Search.CurrentSearchMatchArea);
    }

    internal void OnSearchResultsChanged(object? sender, EventArgs e)
    {
        UpdateContinuousSearchHighlights();
        UpdateSearchHighlightsCanvas();
    }

    internal void UpdateContinuousSearchHighlights()
    {
        if (_window.Viewer is not { } viewer || _window.DataContext is not MainWindowViewModel viewModel)
            return;
        if (viewModel.RedactionReview is { IsListed: true } review)
        {
            viewer.SetSearchHighlights(review.AreasOn, review.SelectedArea);
            return;
        }
        if (MarkedPlace(viewModel) is { } place)
        {
            viewer.SetSearchHighlights(page => page == place.PageNumber ? [place] : [], place);
            return;
        }
        var search = viewModel.Search;
        viewer.SetSearchHighlights(
            search.SearchMatches.Count > 0 ? search.GetPageSearchHighlights : null,
            search.CurrentSearchMatchArea);
    }

    private static PdfPageRect? MarkedPlace(MainWindowViewModel viewModel) =>
        viewModel.Search.SearchMatches.Count > 0 ? null : viewModel.MarkedCommentArea ?? viewModel.MarkedHiddenContentArea;

    private void OnMarkedPlaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(MainWindowViewModel.MarkedCommentArea) or nameof(MainWindowViewModel.MarkedHiddenContentArea))
            || sender is not MainWindowViewModel viewModel)
        {
            return;
        }
        var place = viewModel.MarkedCommentArea ?? viewModel.MarkedHiddenContentArea;
        if (place == _markedPlace)
            return;
        _markedPlace = place;
        OnSearchResultsChanged(sender, EventArgs.Empty);
    }

    internal void OnSearchMatchRevealRequested(object? sender, PdfPageRect area)
    {
        Dispatcher.UIThread.Post(() => _window.Viewer?.RevealPageArea(area), DispatcherPriority.Background);
    }

    private void OnXfaRowRevealRequested(object? sender, PdfPageRect area)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_window.Viewer is not { } viewer)
                return;
            const double gap = 8;
            var expander = _window.FindControl<Expander>("XfaRowsExpander");
            if (XfaRowsPanelInViewer() is { } open && expander is { IsExpanded: true } &&
                open.Bottom + gap + (XfaRowInViewer(area)?.Height ?? 0) > viewer.Bounds.Height)
            {
                expander.IsExpanded = false;
                _window.UpdateLayout();
            }
            viewer.RevealPageArea(area, XfaRowsPanelInViewer() is { } panel ? panel.Bottom + gap : 0);

            Dispatcher.UIThread.Post(() =>
            {
                if (XfaRowsPanelInViewer() is { } panel && XfaRowInViewer(area) is { } row && row.Intersects(panel)
                    && expander != null)
                    expander.IsExpanded = false;
            }, DispatcherPriority.Background);
        }, DispatcherPriority.Background);
    }

    private Rect? XfaRowInViewer(PdfPageRect area) =>
        _window.Viewer?.Document is { } document && area.PageNumber <= document.PageCount
            ? _window.Viewer.GetViewerPositionForPageRect(
                area.PageNumber,
                PdfCoordinateMapper.ToContentPoints(document.GetPage(area.PageNumber), area).ToPdfRectangle())
            : null;

    private Rect? XfaRowsPanelInViewer()
    {
        var panel = _window.FindControl<Border>("XfaRowsPanel");
        return _window.Viewer != null && panel is { IsEffectivelyVisible: true } &&
            panel.TranslatePoint(default, _window.Viewer) is { } topLeft
                ? new Rect(topLeft, panel.Bounds.Size)
                : null;
    }

    private void OnRedactionsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        UpdateRedactionOverlays();

    internal void OnAnnotationsChanged(object? sender, EventArgs e)
    {
        if (_window.Viewer is not { } viewer)
            return;
        if (viewer.Document == null ||
            viewer.CurrentPage < 1 ||
            viewer.CurrentPage > viewer.Document.PageCount)
        {
            viewer.Annotations = null;
            return;
        }

        viewer.Annotations = viewer.Document
            .GetPage(viewer.CurrentPage)
            .GetAnnotations();
    }

    internal void UpdateRedactionOverlays()
    {
        if (_window.Viewer is not { } viewer)
            return;

        viewer.ClearPendingRedactions();
        viewer.ClearAppliedRedactions();

        if (_window.DataContext is not MainWindowViewModel viewModel)
        {
            viewer.SetRedactionMarks(null);
            return;
        }

        var workflow = viewModel.RedactionWorkflow;
        viewer.SetRedactionMarks(workflow.HasPendingRedactions
            ? page => workflow.GetPendingForPage(page).SelectMany(p => p.DrawnAreas).ToArray()
            : null);

        var currentPage = viewModel.CurrentPageIndex + 1;

        foreach (var pending in viewModel.RedactionWorkflow.GetPendingForPage(currentPage))
        {
            foreach (var area in pending.DrawnAreas)
                viewer.AddPendingRedaction(area);
        }

        foreach (var applied in viewModel.RedactionWorkflow.GetAppliedForPage(currentPage))
        {
            viewer.AddAppliedRedaction(applied.PageArea);
        }
    }
}
