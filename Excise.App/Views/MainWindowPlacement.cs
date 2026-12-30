using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Excise.App.ViewModels;
using Excise.Avalonia.Controls;
using System;
using System.Linq;
using Excise.Core.Document;

namespace Excise.App.Views;

/// <summary>
/// The click-to-place frame over the page (#2586): lays it where its page rectangle is on the
/// screen, and turns the pointer into content points for <see cref="PagePlacementViewModel"/>.
/// </summary>
internal sealed class MainWindowPlacement
{
    private readonly MainWindow _window;

    internal MainWindowPlacement(MainWindow window) => _window = window;

    private PagePlacementViewModel? _shownPlacement;

    /// <summary>Where the pointer last was over the viewer while an item followed it.</summary>
    private Point? _placementPointer;

    internal void WirePlacement(Control documentArea)
    {
        documentArea.AddHandler(InputElement.PointerMovedEvent, OnPlacementMoved, RoutingStrategies.Tunnel);
        documentArea.AddHandler(InputElement.PointerReleasedEvent, OnPlacementReleased, RoutingStrategies.Tunnel);
        documentArea.AddHandler(InputElement.PointerReleasedEvent, _window.OnSignatureFieldReleased, RoutingStrategies.Tunnel);
        documentArea.PointerCaptureLost += (_, _) => (_window.DataContext as MainWindowViewModel)?.Placing.Placement?.EndDrag();
    }

    internal void OnPlacementViewChanged(MainWindowViewModel viewModel, string? propertyName)
    {
        if (!ReferenceEquals(_shownPlacement, viewModel.Placing.Placement))
        {
            if (_shownPlacement != null)
                _shownPlacement.FrameChanged -= OnPlacementChanged;
            _shownPlacement = viewModel.Placing.Placement;
            _placementPointer = null;
            if (_shownPlacement != null)
            {
                _shownPlacement.FrameChanged += OnPlacementChanged;
                StartPlacementInView(_shownPlacement);
                // The host builds its view when the binding runs, which may be after this.
                Dispatcher.UIThread.Post(HookPlacementKeys);
            }
            else if (propertyName == nameof(viewModel.Placing.Placement))
            {
                _window.Viewer?.Focus();
            }
        }

        if (_shownPlacement == null)
            return;
        RepositionPlacement(viewModel);
        // Zoom and view changes reach the page's transform only at the next layout.
        Dispatcher.UIThread.Post(() => FollowPlacementAfterScroll(viewModel), DispatcherPriority.Loaded);
    }

    private void OnPlacementChanged(object? sender, EventArgs e)
    {
        if (_window.DataContext is MainWindowViewModel viewModel)
            RepositionPlacement(viewModel);
    }

    /// <summary>An item that follows the pointer starts in the middle of what is on the screen, so the keyboard alone can place it.</summary>
    private void StartPlacementInView(PagePlacementViewModel placement)
    {
        if (placement.IsPlaced || _window.Viewer is not { } viewer)
            return;
        var size = viewer.Bounds.Size;
        if (viewer.TryGetPagePoint(new Point(size.Width / 2, size.Height / 2), out var page, out var x, out var y))
            placement.PointerAt(page, x, y);
    }

    private PagePlacementView? PlacementView() =>
        _window.FindControl<Border>("PlacementHost")?.GetVisualDescendants().OfType<PagePlacementView>().FirstOrDefault();

    private void HookPlacementKeys()
    {
        _window.UpdateLayout();
        if (PlacementView() is not { } view)
            return;
        view.FinishRequested -= OnPlacementFinish;
        view.FinishRequested += OnPlacementFinish;
        view.EscapeRequested -= OnPlacementEscape;
        view.EscapeRequested += OnPlacementEscape;
        view.DeleteRequested -= OnPlacementDelete;
        view.DeleteRequested += OnPlacementDelete;
        view.Focus();
    }

    private void OnPlacementFinish(object? sender, EventArgs e) => (_window.DataContext as MainWindowViewModel)?.Placing.Finish();

    // Posted: the button runs its command after this event, and a closed list has no command to run.
    internal void OnStampChosen(object? sender, RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(() => _window.FindControl<Excise.App.Controls.ToolbarToggleButton>("AnnotationToolbarStampButton")!.Flyout?.Hide());

    private void OnPlacementEscape(object? sender, EventArgs e) => (_window.DataContext as MainWindowViewModel)?.Placing.Escape();

    private void OnPlacementDelete(object? sender, EventArgs e) => (_window.DataContext as MainWindowViewModel)?.Placing.Delete();

    private void RepositionPlacement(MainWindowViewModel viewModel)
    {
        if (viewModel.Placing.Placement is not { } placement || _window.Viewer is not { } viewer)
            return;
        if (_window.FindControl<Border>("PlacementHost") is not { } host || _window.FindControl<Control>("DocumentArea") is not { } area)
            return;

        // The whole page's place gives the scale and the origin: unlike a small rectangle, the
        // viewer never enlarges it to a minimum size.
        var document = viewer.Document;
        var pageShown = document != null && placement.PageNumber <= document.PageCount
            && (viewer.ViewMode == PdfViewMode.Continuous || viewer.CurrentPage == placement.PageNumber);
        var page = pageShown ? document!.GetPage(placement.PageNumber) : null;
        if (page == null
            || viewer.GetViewerPositionForPageRect(placement.PageNumber, page.EffectiveCropBox) is not { Width: > 0 } onScreen
            || viewer.TranslatePoint(onScreen.TopLeft, area) is not { } origin)
        {
            host.Opacity = 0;
            return;
        }

        var scale = onScreen.Width / PagePlacementViewModel.VisualSize(page).Width;
        host.Opacity = 1;
        // Until it is down, clicks and the wheel go through it to the page.
        host.IsHitTestVisible = placement.IsPlaced;
        host.Margin = new Thickness(
            origin.X + placement.X * scale - PagePlacementView.CornerOverhang,
            origin.Y + placement.Y * scale - PagePlacementView.CornerOverhang, 0, 0);
        placement.WidthDips = placement.Width * scale;
        placement.HeightDips = placement.Height * scale;
    }

    /// <summary>The page moved under the pointer: an item still following it stays with the pointer, one put down stays with its page.</summary>
    internal void FollowPlacementAfterScroll(MainWindowViewModel viewModel)
    {
        if (viewModel.Placing.Placement is not { } placement)
            return;
        if (!placement.IsPlaced && _placementPointer is { } point
            && _window.Viewer?.TryGetPagePoint(point, out var page, out var x, out var y) == true)
        {
            placement.PointerAt(page, x, y);
        }
        RepositionPlacement(viewModel);
    }

    private void OnPlacementMoved(object? sender, PointerEventArgs e)
    {
        if (_window.DataContext is not MainWindowViewModel { Placing.Placement: { } placement } || _window.Viewer is not { } viewer)
            return;
        var point = e.GetPosition(viewer);
        if (!placement.IsPlaced)
            _placementPointer = point;
        if (viewer.TryGetPagePoint(point, out var page, out var x, out var y))
            placement.PointerAt(page, x, y);
        if (placement.IsDragging)
            e.Handled = true;
    }

    private void OnPlacementReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_window.DataContext is not MainWindowViewModel { Placing.Placement: { IsDragging: true } placement })
            return;
        placement.EndDrag();
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    /// <summary>A press while the frame is open. One on the page is the frame's; a scroll bar, a notice or another button's press is not.</summary>
    internal void OnPlacementPressed(MainWindowViewModel viewModel, PointerPressedEventArgs e)
    {
        if (viewModel.Placing.Placement is not { } placement || _window.Viewer is not { } viewer
            || _window.FindControl<Control>("DocumentArea") is not { } area
            || e.Source is not Visual source || !e.GetCurrentPoint(viewer).Properties.IsLeftButtonPressed)
            return;

        var onFrame = _window.PressedInside("PlacementHost", e);
        var onPage = ReferenceEquals(source, viewer) || source.GetVisualAncestors().Contains(viewer);
        if (!onFrame && (!onPage || source.FindAncestorOfType<global::Avalonia.Controls.Primitives.ScrollBar>(includeSelf: true) != null))
            return;

        e.Handled = true;
        if (!viewer.TryGetPagePoint(e.GetPosition(viewer), out var page, out var x, out var y))
        {
            // Between pages: nothing to put down on, but an item already down is finished.
            if (placement.IsPlaced && !onFrame)
                viewModel.Placing.Finish();
            return;
        }

        if (onFrame)
        {
            placement.BeginDrag(page, x, y, CornerOf(source));
            if (placement.IsDragging)
                e.Pointer.Capture(area);
        }
        else
        {
            viewModel.Placing.ClickPage(page, x, y);
        }
        Dispatcher.UIThread.Post(() => PlacementView()?.Focus());
    }

    private static PlacementCorner? CornerOf(Visual source) => (source as Control)?.Name switch
    {
        "PlacementCornerTopLeft" => PlacementCorner.TopLeft,
        "PlacementCornerTopRight" => PlacementCorner.TopRight,
        "PlacementCornerBottomLeft" => PlacementCorner.BottomLeft,
        "PlacementCornerBottomRight" => PlacementCorner.BottomRight,
        _ => null,
    };
}
