using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Excise.App.Models;
using Excise.App.ViewModels;

namespace Excise.App.SingleView;

/// <summary>Three thumbnails side by side: Avalonia has no panel that wraps and also makes only what is on screen.</summary>
internal sealed record ThumbnailRow(IReadOnlyList<PageThumbnail> Pages);

/// <summary>An outline entry in the flat list, which makes only the rows on screen.</summary>
internal sealed record OutlineRow(OutlineNode Node, int Depth, bool IsCurrent)
{
    public bool IsTopLevel => Depth == 0;
    public bool GoesSomewhere => Node.PageNumber != null;

    // Deeper levels stop moving in, or a phone has no room left for their words.
    public double Indent => 16 * Math.Min(Depth, 5);
}

/// <summary>
/// The Pages panel (#2692): thumbnails, outline, bookmarks and comments, each to go to a place in
/// the document. It keeps up with the document, for beside the page it stays open (#2696).
/// </summary>
internal partial class PagesSheet : UserControl
{
    private const int ThumbnailsInRow = 3;

    private readonly MainWindowViewModel _viewModel;
    private readonly Action<Action> _go;
    private readonly Dictionary<Control, ThumbnailRow> _shownRows = [];
    private readonly ObservableCollection<OutlineRow> _outline = [];
    private bool _fillPosted;

    /// <param name="viewModel">The open document's.</param>
    /// <param name="tab">The tab to start on.</param>
    /// <param name="go">Is given the way to the chosen place, so that it can close the panel first.</param>
    public PagesSheet(MainWindowViewModel viewModel, int tab, Action<Action> go)
    {
        _viewModel = viewModel;
        _go = go;
        InitializeComponent();

        Thumbnails.ContainerPrepared += OnThumbnailRowShown;
        Thumbnails.ContainerClearing += (_, e) => HideThumbnailRow(e.Container);
        Outline.ItemsSource = _outline;
        Fill();

        Tabs.SelectedIndex = tab;
        ShowTab();
        Tabs.SelectionChanged += (_, _) =>
        {
            ShowTab();
            ScrollToCurrentPage();
        };
    }

    internal const int ThumbnailsTab = 0, OutlineTab = 1;

    internal int SelectedTab
    {
        get => Tabs.SelectedIndex;
        set => Tabs.SelectedIndex = value;
    }

    private void Fill()
    {
        Thumbnails.ItemsSource = _viewModel.PageThumbnails.Chunk(ThumbnailsInRow).Select(pages => new ThumbnailRow(pages)).ToList();
        _outline.Clear();
        foreach (var row in OutlineRows(_viewModel.Outline.Nodes, _viewModel.DisplayPageNumber))
            _outline.Add(row);
        Bookmarks.ItemsSource = _viewModel.BookmarksPane.Rows;
        Comments.ItemsSource = _viewModel.CommentsPane.Rows;
        NoOutline.IsVisible = _outline.Count == 0;
        NoBookmarks.IsVisible = !_viewModel.BookmarksPane.HasBookmarks;
        NoComments.IsVisible = !_viewModel.CommentsPane.HasComments;
    }

    /// <summary>Once for all that changes together, as when a saved document is read again.</summary>
    private void FillSoon(object? sender, EventArgs e)
    {
        if (_fillPosted)
            return;
        _fillPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _fillPosted = false;
            if (!this.IsAttachedToVisualTree())
                return;
            Fill();
            ScrollToCurrentPage();
        }, DispatcherPriority.Background);
    }

    private void OnRowsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BookmarksPaneViewModel.Rows) or nameof(CommentsPaneViewModel.Rows))
            FillSoon(sender, e);
    }

    private void OnDocumentChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainWindowViewModel.DisplayPageNumber))
            return;
        MarkCurrentEntry();
        ScrollToCurrentPage();
    }

    private void MarkCurrentEntry()
    {
        var now = OutlineRows(_viewModel.Outline.Nodes, _viewModel.DisplayPageNumber);
        for (var i = 0; i < Math.Min(now.Count, _outline.Count); i++)
        {
            if (_outline[i].IsCurrent != now[i].IsCurrent)
                _outline[i] = now[i];
        }
    }

    /// <summary>Every entry in reading order, with the first one on the page being read, or before it, marked.</summary>
    internal static IReadOnlyList<OutlineRow> OutlineRows(IEnumerable<OutlineNode> nodes, int currentPage)
    {
        var rows = new List<OutlineRow>();
        void Add(IEnumerable<OutlineNode> level, int depth)
        {
            foreach (var node in level)
            {
                rows.Add(new OutlineRow(node, depth, IsCurrent: false));
                Add(node.Children, depth + 1);
            }
        }
        Add(nodes, 0);

        var reached = rows.Max(row => row.Node.PageNumber <= currentPage ? row.Node.PageNumber : null);
        if (reached != null)
        {
            var current = rows.FindIndex(row => row.Node.PageNumber == reached);
            rows[current] = rows[current] with { IsCurrent = true };
        }
        return rows;
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        ScrollToCurrentPage();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _viewModel.PropertyChanged += OnDocumentChanged;
        _viewModel.PageThumbnails.CollectionChanged += FillSoon;
        _viewModel.Outline.Nodes.CollectionChanged += FillSoon;
        _viewModel.BookmarksPane.PropertyChanged += OnRowsChanged;
        _viewModel.CommentsPane.PropertyChanged += OnRowsChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _viewModel.PropertyChanged -= OnDocumentChanged;
        _viewModel.PageThumbnails.CollectionChanged -= FillSoon;
        _viewModel.Outline.Nodes.CollectionChanged -= FillSoon;
        _viewModel.BookmarksPane.PropertyChanged -= OnRowsChanged;
        _viewModel.CommentsPane.PropertyChanged -= OnRowsChanged;
        // Or their pictures would stay in memory until another document is opened.
        foreach (var row in _shownRows.Keys.ToList())
            HideThumbnailRow(row);
    }

    private void ShowTab()
    {
        for (var i = 0; i < Contents.Children.Count; i++)
            Contents.Children[i].IsVisible = i == Tabs.SelectedIndex;
    }

    private void ScrollToCurrentPage() => Dispatcher.UIThread.Post(() =>
    {
        if (Thumbnails.IsEffectivelyVisible)
            Thumbnails.ScrollIntoView(_viewModel.CurrentPageIndex / ThumbnailsInRow);
        else if (Outline.IsEffectivelyVisible && Outline.Items.OfType<OutlineRow>().FirstOrDefault(row => row.IsCurrent) is { } current)
            Outline.ScrollIntoView(current);
    }, DispatcherPriority.Background);

    private void OnThumbnailRowShown(object? sender, ContainerPreparedEventArgs e)
    {
        HideThumbnailRow(e.Container); // a container used again
        if (Thumbnails.Items[e.Index] is not ThumbnailRow row)
            return;
        _shownRows[e.Container] = row;
        foreach (var page in row.Pages)
        {
            _viewModel.ThumbnailSession.NotifyViewport(page.PageIndex, isVisible: true);
            _ = _viewModel.ThumbnailSession.EnsureLoadedAsync(page.PageIndex);
        }
    }

    private void HideThumbnailRow(Control container)
    {
        if (!_shownRows.Remove(container, out var row))
            return;
        foreach (var page in row.Pages)
            _viewModel.ThumbnailSession.NotifyViewport(page.PageIndex, isVisible: false);
    }

    private void OnThumbnailClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: PageThumbnail page })
            _go(() => _viewModel.Navigation.GoToPageCommand.Execute(page.PageIndex).Subscribe());
    }

    private void OnOutlineClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: OutlineRow row })
            _go(() => _viewModel.JumpToOutline(row.Node));
    }

    private void OnBookmarkClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: ReaderBookmark bookmark })
            return;
        _go(() =>
        {
            var pane = _viewModel.BookmarksPane;
            if (ReferenceEquals(pane.Selected, bookmark))
                pane.RevealSelected(); // choosing it again says nothing
            else
                pane.Selected = bookmark;
        });
    }

    private void OnCommentClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: CommentEntry comment })
            return;
        _go(() =>
        {
            var pane = _viewModel.CommentsPane;
            if (ReferenceEquals(pane.Selected, comment))
                pane.RevealSelected();
            else
                pane.Selected = comment;
        });
    }
}
