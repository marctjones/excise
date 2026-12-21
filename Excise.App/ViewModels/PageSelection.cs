using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Excise.App.Models;

namespace Excise.App.ViewModels;

/// <summary>
/// The thumbnails marked for a page command (#2411), and which thumbnail shows the current
/// page. The marks live on the <see cref="PageThumbnail"/> items the sidebar binds; this owns
/// the rules for changing them. Moved out of the main view-model (#2381).
/// </summary>
internal sealed class PageSelection
{
    private readonly ObservableCollection<PageThumbnail> _thumbnails;

    public PageSelection(ObservableCollection<PageThumbnail> thumbnails)
    {
        _thumbnails = thumbnails;
    }

    /// <summary>Raised whenever a page is marked or unmarked, and after a clear or restore.</summary>
    public event EventHandler? Changed;

    /// <summary>The marked pages' 0-based indices, ascending.</summary>
    public IReadOnlyList<int> Indices =>
        _thumbnails
            .Where(t => t.IsMarkedForPageOperation)
            .Select(t => t.PageIndex)
            .OrderBy(i => i)
            .ToList();

    public int Count => Indices.Count;

    /// <summary>
    /// What a page command acts on, for its menu label (#2411): "Page" with no selection
    /// (the current page), "Page 3" for one selected page, "4 Pages" for several.
    /// </summary>
    public string CommandTarget
    {
        get
        {
            var selected = Indices;
            return selected.Count switch
            {
                0 => "Page",
                1 => $"Page {selected[0] + 1}",
                _ => $"{selected.Count} Pages",
            };
        }
    }

    public string Summary => Count == 0 ? "No pages selected" : $"{Count} selected";

    /// <summary>Report this thumbnail's mark changes through <see cref="Changed"/>.</summary>
    public void Track(PageThumbnail thumbnail)
    {
        thumbnail.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(PageThumbnail.IsMarkedForPageOperation))
                Changed?.Invoke(this, EventArgs.Empty);
        };
    }

    /// <summary>
    /// A click on a thumbnail (#2411, Preview style). A plain click clears the page selection, so
    /// the page commands act on the page it shows; <paramref name="toggle"/> (Ctrl, Cmd on macOS)
    /// adds or removes the page, starting from the current page; <paramref name="extend"/> (Shift)
    /// selects the run from the current page to this one. Returns whether the click should also
    /// go to the page: only a plain click does.
    /// </summary>
    public bool Click(int pageIndex, bool toggle, bool extend, int currentPageIndex)
    {
        if (pageIndex < 0 || pageIndex >= _thumbnails.Count)
            return false;

        if (extend)
        {
            var anchor = Indices is { Count: > 0 } current ? current[0] : currentPageIndex;
            var (from, to) = anchor <= pageIndex ? (anchor, pageIndex) : (pageIndex, anchor);
            Restore(Enumerable.Range(from, to - from + 1));
            return false;
        }

        if (toggle)
        {
            if (Count == 0 && currentPageIndex != pageIndex)
                Mark(currentPageIndex, true);
            Mark(pageIndex, !_thumbnails[pageIndex].IsMarkedForPageOperation);
            return false;
        }

        if (Count > 0)
            Clear();
        return true;
    }

    /// <summary>
    /// A right-click on a thumbnail (#2411): a page outside the selection becomes the selection,
    /// so the context menu's commands act on the page that was clicked.
    /// </summary>
    public void ContextClick(int pageIndex)
    {
        if (pageIndex < 0 || pageIndex >= _thumbnails.Count)
            return;
        if (!_thumbnails[pageIndex].IsMarkedForPageOperation)
            Restore([pageIndex]);
    }

    public void Mark(int pageIndex, bool isSelected)
    {
        if (pageIndex < 0 || pageIndex >= _thumbnails.Count)
            return;

        _thumbnails[pageIndex].IsMarkedForPageOperation = isSelected;
    }

    public void Clear()
    {
        foreach (var thumbnail in _thumbnails)
            thumbnail.IsMarkedForPageOperation = false;

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Restore(IEnumerable<int> pageIndices)
    {
        var selected = pageIndices.ToHashSet();
        foreach (var thumbnail in _thumbnails)
            thumbnail.IsMarkedForPageOperation = selected.Contains(thumbnail.PageIndex);

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Highlight the thumbnail of the page on screen.</summary>
    public void ShowCurrentPage(int currentPageIndex)
    {
        foreach (var thumbnail in _thumbnails)
            thumbnail.IsSelected = thumbnail.PageIndex == currentPageIndex;
    }
}
