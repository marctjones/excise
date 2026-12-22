using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// Pages dragged to another place in their own thumbnail strip (#2596). The strip holds the
/// pointer, because the thumbnail that was pressed may be recycled as the strip scrolls.
/// </summary>
internal sealed class ThumbnailReorder(ListBox strip, ThumbnailDropTarget target)
{
    /// <summary>How far a press must move to be a drag. A shorter slip is still a click.</summary>
    internal const double StartDistance = 8;

    private MainWindowViewModel? _document;
    private IReadOnlyList<int> _pages = [];
    private bool _staysInStrip;

    internal bool IsActive => _document != null;

    internal static bool IsClearMove(Point pressed, Point now)
    {
        var moved = now - pressed;
        return moved.X * moved.X + moved.Y * moved.Y > StartDistance * StartDistance;
    }

    internal void Start(MainWindowViewModel document, IReadOnlyList<int> pages, IPointer pointer)
    {
        Cancel();
        _document = document;
        _pages = pages;
        _staysInStrip = false;
        document.PageThumbnails.CollectionChanged += OnPagesChanged;
        pointer.Capture(strip);
    }

    /// <summary>
    /// Show where the pages would go. False when the pointer has left the strip with pages that may
    /// go with it (#2462); pages that may not (#2561) can still come back and be dropped.
    /// </summary>
    internal bool MoveTo(Point pointer)
    {
        if (_document is not { } document || target.DragOver(pointer) != null || _staysInStrip)
            return true;
        if (new Rect(strip.Bounds.Size).Contains(pointer))
            return true;
        _staysInStrip = !document.PageOrganization.CanLeaveInADrag(_pages);
        return _staysInStrip;
    }

    /// <summary>The pages and the gap they were dropped in; null when they were dropped outside the strip.</summary>
    internal (IReadOnlyList<int> Pages, int InsertAt)? Drop(Point pointer)
    {
        var pages = _pages;
        var insertAt = IsActive ? target.Drop(pointer) : null;
        Cancel();
        return insertAt is { } index ? (pages, index) : null;
    }

    internal void Cancel()
    {
        if (_document is not { } document)
            return;
        _document = null;
        _pages = [];
        document.PageThumbnails.CollectionChanged -= OnPagesChanged;
        target.Hide();
    }

    // The page numbers being dragged no longer mean the same pages: undo or Delete was pressed.
    private void OnPagesChanged(object? sender, NotifyCollectionChangedEventArgs e) => Cancel();
}
