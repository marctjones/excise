using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Excise.App.Models;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// The Thumbnails pane: clicks, keys and drags in the strip, passed to the view model. The window
/// takes what is dropped on it, because it opens files too, and asks this pane whether the drop is
/// between two pages.
/// </summary>
internal partial class ThumbnailsPaneView : UserControl
{
    private readonly ThumbnailDropTarget _drop;
    private readonly ThumbnailReorder _reorder;
    private ThumbnailPress? _press;
    private TopLevel? _topLevel;

    /// <summary>
    /// A press on a thumbnail that may become a click or a drag of <paramref name="Pages"/>.
    /// <paramref name="ClickIsPending"/>: the click's selection rule waits for the release, so that
    /// pressing one of several selected pages can drag them all (#2462).
    /// </summary>
    private sealed record ThumbnailPress(
        PointerPressedEventArgs Args, int PageIndex, IReadOnlyList<int> Pages, bool ClickIsPending);

    public ThumbnailsPaneView()
    {
        InitializeComponent();
        PagesDrag = new ThumbnailDrag(this);
        _drop = new ThumbnailDropTarget(ThumbnailsItemsControl, ThumbnailDropLine);
        _reorder = new ThumbnailReorder(ThumbnailsItemsControl, _drop);

        // Thumbnail clicks and drag-to-reorder are driven from the thumbnails list with
        // handledEventsToo:true, so they see every press and release whatever the item
        // template does with them (#827). The list never changes its selection from input
        // (ViewModelSelectionListBox, #2472); these pass the gesture to the view model.
        //
        // Tunnel is load-bearing (do NOT reduce to Bubble): a modified click is handled on the
        // tunnel so nothing below it acts on it, and a drop is decided before anything else
        // sees the release.
        ThumbnailsItemsControl.AddHandler(PointerPressedEvent, OnThumbnailPointerPressed,
            RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        ThumbnailsItemsControl.AddHandler(PointerReleasedEvent, OnThumbnailPointerReleased,
            RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        ThumbnailsItemsControl.AddHandler(PointerMovedEvent, OnThumbnailPointerMoved,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        ThumbnailsItemsControl.AddHandler(KeyDownEvent, OnThumbnailKeyDown, RoutingStrategies.Tunnel);
        ThumbnailsItemsControl.PointerCaptureLost += (_, _) => _reorder.Cancel();

        DataContextChanged += (_, _) =>
        {
            _press = null;
            _reorder.Cancel();
        };
    }

    /// <summary>The pages being dragged out of these thumbnails.</summary>
    internal ThumbnailDrag PagesDrag { get; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // On the window, because the focus may be anywhere while pages are dragged.
        _topLevel = TopLevel.GetTopLevel(this);
        _topLevel?.AddHandler(KeyDownEvent, OnKeyDownWhileReordering, RoutingStrategies.Tunnel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _topLevel?.RemoveHandler(KeyDownEvent, OnKeyDownWhileReordering);
        _topLevel = null;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>The page index something dragged here would go to, with the line that shows it; null when it is not over the pages.</summary>
    internal int? DragOver(DragEventArgs e) => _drop.DragOver(e.GetPosition(ThumbnailsItemsControl));

    /// <summary>The page index for a drop here, or null when it is not over the pages; the line goes away.</summary>
    internal int? Drop(DragEventArgs e) => _drop.Drop(e.GetPosition(ThumbnailsItemsControl));

    internal void HideDropLine() => _drop.Hide();

    /// <summary>
    /// Fires whenever a thumbnail Image's effective visible area changes
    /// (item virtualisation, scrolling the strip, sidebar toggling). When
    /// the area is non-empty we ask the VM to ensure that page's thumbnail
    /// is loaded — VM dedupes already-loaded pages and coalesces concurrent
    /// requests, so we can call this freely.
    /// </summary>
    private void OnThumbnailViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (sender is not Image img) return;
        if (DataContext is not MainWindowViewModel vm) return;
        if (img.Tag is not int pageIndex) return;

        var visible = e.EffectiveViewport.Width > 0 && e.EffectiveViewport.Height > 0;

        // Both transitions feed the VM's viewport window: visible items anchor
        // the ±prefetch window (#688), items scrolled far out get their decoded
        // bitmap released (#687).
        vm.ThumbnailSession.NotifyViewport(pageIndex, visible);
        if (!visible) return;

        // Fire-and-forget — VM handles its own dispatching to the UI thread.
        _ = vm.ThumbnailSession.EnsureLoadedAsync(pageIndex);
    }

    /// <summary>
    /// #2440: the thumbnail strip follows the reader, as Preview's sidebar does: when the
    /// current page changes, its thumbnail is scrolled into view (the least scroll that shows it).
    /// Posted, so a page change made while the strip lays out lands after the layout.
    /// </summary>
    internal void KeepPageInView(int pageIndex)
    {
        if (!IsEffectivelyVisible || pageIndex < 0)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            if (pageIndex < ThumbnailsItemsControl.ItemCount)
                ThumbnailsItemsControl.ScrollIntoView(pageIndex);
        }, DispatcherPriority.Background);
    }

    private void OnThumbnailPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Route != RoutingStrategies.Tunnel)
            return;
        _press = null;
        _reorder.Cancel();
        if (DataContext is not MainWindowViewModel viewModel || ThumbnailUnderPointer(e) is not { } pressed)
            return;

        // #2411: Preview-style selection. The view model decides; this only passes the
        // modifiers. A Ctrl/Cmd- or Shift-click changes the selection and nothing else.
        var properties = e.GetCurrentPoint(this).Properties;
        if (properties.IsRightButtonPressed)
        {
            viewModel.PageSelection.ContextClick(pressed.PageIndex);
            return;
        }
        if (!properties.IsLeftButtonPressed)
            return;

        var toggle = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        var extend = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        var dragged = viewModel.PageSelection.DraggedWith(pressed.PageIndex);
        var clickIsPending = !toggle && !extend && dragged.Count > 1;
        if (!clickIsPending && !viewModel.PageCommands.SelectThumbnail(pressed.PageIndex, toggle, extend))
        {
            e.Handled = true;
            return;
        }

        // A plain press: the release goes to this page, unless the pointer moves first. Then the
        // pages are dragged to another place (#827), or out of the window (#2462).
        _press = new ThumbnailPress(e, pressed.PageIndex, dragged, clickIsPending);
    }

    private void OnThumbnailPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Route != RoutingStrategies.Tunnel || sender is not Control strip || DataContext is not MainWindowViewModel vm)
            return;

        if (_reorder.IsActive)
        {
            _press = null;
            e.Handled = true;
            if (_reorder.Drop(e.GetPosition(strip)) is { } drop)
                _ = MovePagesAsync(vm, drop.Pages, drop.InsertAt);
            return;
        }

        if (_press is not { } press)
            return;

        // A click, on the page that was pressed even when the pointer slipped onto the next (#2596).
        _press = null;
        e.Handled = true;
        if (!press.ClickIsPending || vm.PageCommands.SelectThumbnail(press.PageIndex, toggle: false, extend: false))
            vm.Navigation.GoToPageCommand.Execute(press.PageIndex).Subscribe();
    }

    /// <summary>
    /// A press that has clearly moved drags its pages (#2596): inside the strip the line shows where
    /// they would go, and out of it they become a drag the system carries, as a PDF for whatever they
    /// are dropped on (#2462).
    /// </summary>
    private void OnThumbnailPointerMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not Control strip || DataContext is not MainWindowViewModel viewModel)
            return;
        if (!e.GetCurrentPoint(strip).Properties.IsLeftButtonPressed)
        {
            _reorder.Cancel(); // the release went elsewhere
            return;
        }

        var at = e.GetPosition(strip);
        if (!_reorder.IsActive)
        {
            if (_press is not { } press || !ThumbnailReorder.IsClearMove(press.Args.GetPosition(strip), at))
                return;
            // A finger scrolls the strip; it can only take pages out of it.
            if (e.Pointer.Type != PointerType.Mouse && new Rect(strip.Bounds.Size).Contains(at))
                return;
            _reorder.Start(viewModel, press.Pages, e.Pointer);
        }

        e.Handled = true;
        if (_reorder.MoveTo(at))
            return;

        _reorder.Cancel();
        if (_press is { } dragged)
            _ = PagesDrag.StartAsync(viewModel, dragged.Args, dragged.Pages);
        _press = null;
    }

    private void OnKeyDownWhileReordering(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !_reorder.IsActive)
            return;
        _reorder.Cancel();
        _press = null; // so the release is not a click
        e.Handled = true;
    }

    /// <summary>
    /// Move pages dropped in the strip, and show them: the thumbnails are rebuilt after a move,
    /// which takes the strip back to its top.
    /// </summary>
    internal async Task MovePagesAsync(
        MainWindowViewModel viewModel, IReadOnlyList<int> pages, int insertAt)
    {
        await viewModel.PageOrganization.MovePagesToAsync(pages, insertAt);
        if (ReferenceEquals(DataContext, viewModel))
            KeepPageInView(insertAt - pages.Count(p => p < insertAt));
    }

    /// <summary>
    /// Keys in the thumbnail list (#2472), as in Preview's sidebar: Up/Down, Page Up/Down, Home
    /// and End go to that page (Shift extends the selection to it, Ctrl/Cmd only moves the
    /// focus), Space adds or removes the focused page, Enter goes to it, Escape clears the selection.
    /// </summary>
    private void OnThumbnailKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not ListBox list || DataContext is not MainWindowViewModel vm || list.ItemCount == 0)
            return;

        var focusedPage = (_topLevel?.FocusManager?.GetFocusedElement() as Control)
            ?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is PageThumbnail focused
            ? focused.PageIndex
            : vm.CurrentPageIndex;
        var shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        var focusOnly = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        var pageStep = Math.Max(1, list.GetRealizedContainers().Count() - 2);

        int? target = e.Key switch
        {
            Key.Up => focusedPage - 1,
            Key.Down => focusedPage + 1,
            Key.PageUp => focusedPage - pageStep,
            Key.PageDown => focusedPage + pageStep,
            Key.Home => 0,
            Key.End => list.ItemCount - 1,
            _ => null,
        };

        if (target is int page)
        {
            page = Math.Clamp(page, 0, list.ItemCount - 1);
            if (shift)
                vm.PageCommands.ActivateThumbnail(page, toggle: false, extend: true);
            else if (!focusOnly)
                vm.PageCommands.ActivateThumbnail(page, toggle: false, extend: false);
            FocusThumbnail(list, page);
            e.Handled = true;
        }
        else if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None)
        {
            vm.PageCommands.ActivateThumbnail(focusedPage, toggle: true, extend: false);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            vm.Navigation.GoToPageCommand.Execute(focusedPage).Subscribe();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            // Not a KeyBinding: those run before the window can end a drag with the same key (#2596).
            vm.PageCommands.ClearSelectedPagesCommand.Execute().Subscribe();
            e.Handled = true;
        }
    }

    private static void FocusThumbnail(ListBox list, int pageIndex)
    {
        list.ScrollIntoView(pageIndex);
        list.UpdateLayout();
        list.ContainerFromIndex(pageIndex)?.Focus(NavigationMethod.Directional);
    }

    /// <summary>
    /// The <see cref="PageThumbnail"/> whose visual sits under the pointer, or
    /// null when there is none.
    /// </summary>
    private PageThumbnail? ThumbnailUnderPointer(PointerEventArgs e)
    {
        var hit = this.InputHitTest(e.GetPosition(this)) as Visual;
        while (hit is not null)
        {
            if (hit is Control { DataContext: PageThumbnail thumbnail })
                return thumbnail;
            hit = hit.GetVisualParent();
        }
        return null;
    }
}
