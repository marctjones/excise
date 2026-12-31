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
using Excise.App.Models;
using Excise.Core.Document;

namespace Excise.App.Views;

/// <summary>
/// What the main window adds to the <see cref="ViewerConnection"/> it shares with the one-screen view: redaction
/// marks, annotations drawn on the page, unfinished drawings, the filled-in XFA rows, and what the panes and
/// cards over the page need when it scrolls.
/// </summary>
internal sealed class MainWindowViewerConnection
{
    private readonly MainWindow _window;

    public MainWindowViewerConnection(MainWindow window) => _window = window;

    internal void Connect(MainWindowViewModel viewModel)
    {
        if (_window.Viewer is not { } viewer)
            return;
        Action<Action> remember = _window.SessionBinding.Remember;
        var shared = new ViewerConnection(
            viewer, viewModel, () => viewModel.MarkedCommentArea ?? viewModel.MarkedHiddenContentArea ?? viewModel.MarkedRedactionAuditArea, remember);

        EventHandler<PdfPageRect> reveal = (_, area) => shared.Reveal(area);
        var hidden = viewModel.HiddenContent;
        var review = viewModel.RedactionReview;
        var redactions = viewModel.RedactionAudit;
        hidden.RevealRequested += reveal;
        redactions.RevealRequested += reveal;
        review.RevealRequested += reveal;
        review.ListReady += _window.OnRedactionReviewReady;
        viewModel.ViewerRequests.PageAreaRevealRequested += reveal;
        remember(() =>
        {
            hidden.RevealRequested -= reveal;
            redactions.RevealRequested -= reveal;
            review.RevealRequested -= reveal;
            review.ListReady -= _window.OnRedactionReviewReady;
            viewModel.ViewerRequests.PageAreaRevealRequested -= reveal;
        });

        // The pane's findings at their boxes, while it is open.
        void ShowNotes(object? sender, EventArgs e) =>
            viewer.SetMarkNotes(viewModel.Sidebar.IsRedactionAuditSidebarVisible && redactions.HasResult ? redactions.NotesOn : null);
        void OnPaneShown(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainWindowViewModel.MarkedRedactionAuditArea))
                ShowNotes(sender, e);
        }
        void OpenNote(object? sender, PageMarkNote note) => redactions.OpenNote(note);
        redactions.NotesChanged += ShowNotes;
        viewModel.PropertyChanged += OnPaneShown;
        viewer.MarkNotePressed += OpenNote;
        remember(() =>
        {
            redactions.NotesChanged -= ShowNotes;
            viewModel.PropertyChanged -= OnPaneShown;
            viewer.MarkNotePressed -= OpenNote;
        });

        var formFields = viewModel.FormFields;
        formFields.XfaRowRevealRequested += OnXfaRowRevealRequested;
        remember(() => formFields.XfaRowRevealRequested -= OnXfaRowRevealRequested);

        var pending = viewModel.RedactionWorkflow.PendingRedactions;
        var applied = viewModel.RedactionWorkflow.AppliedRedactions;
        pending.CollectionChanged += OnRedactionsChanged;
        applied.CollectionChanged += OnRedactionsChanged;
        remember(() =>
        {
            pending.CollectionChanged -= OnRedactionsChanged;
            applied.CollectionChanged -= OnRedactionsChanged;
        });

        viewModel.AnnotationEdits.Changed += OnAnnotationsChanged;
        remember(() => viewModel.AnnotationEdits.Changed -= OnAnnotationsChanged);

        EventHandler<int> finishDrawing = (_, minimumPoints) => viewer.FinishPathInProgress(minimumPoints);
        viewModel.PageTyping.FinishDrawingRequested += finishDrawing;
        remember(() => viewModel.PageTyping.FinishDrawingRequested -= finishDrawing);

        EventHandler selectAllRequested = (_, _) =>
        {
            if (_window.FocusManager?.GetFocusedElement() is TextBox box)
                box.SelectAll();
            else
                viewModel.ClipboardEdit.SelectAllPageText(() => viewer.SelectAllText());
        };
        viewModel.ClipboardEdit.SelectAllTextRequested += selectAllRequested;
        remember(() => viewModel.ClipboardEdit.SelectAllTextRequested -= selectAllRequested);

        EventHandler<ScrollChangedEventArgs> scrolled = (_, _) =>
        {
            _window.RepositionStickyNotePopup(viewModel);
            _window.RepositionFreeTextEditor(viewModel);
            _window.FollowPlacementAfterScroll(viewModel);
        };
        viewer.AddHandler(ScrollViewer.ScrollChangedEvent, scrolled);
        remember(() => viewer.RemoveHandler(ScrollViewer.ScrollChangedEvent, scrolled));

        UpdateRedactionOverlays();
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

    private void OnAnnotationsChanged(object? sender, EventArgs e)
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

        foreach (var applied in viewModel.RedactionWorkflow.AppliedRedactions)
            viewer.AddAppliedRedaction(applied.PageArea);
    }
}
