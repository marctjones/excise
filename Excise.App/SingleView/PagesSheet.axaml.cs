using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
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
/// the document. Made for one showing.
/// </summary>
internal partial class PagesSheet : UserControl
{
    private const int ThumbnailsInRow = 3;

    private readonly MainWindowViewModel _viewModel;
    private readonly Action<Action> _go;
    private readonly Dictionary<Control, ThumbnailRow> _shownRows = [];

    /// <param name="viewModel">The open document's.</param>
    /// <param name="tab">The tab to start on.</param>
    /// <param name="go">Is given the way to the chosen place, to close the panel first.</param>
    public PagesSheet(MainWindowViewModel viewModel, int tab, Action<Action> go)
    {
        _viewModel = viewModel;
        _go = go;
        InitializeComponent();

        Thumbnails.ContainerPrepared += OnThumbnailRowShown;
        Thumbnails.ContainerClearing += (_, e) => HideThumbnailRow(e.Container);
        Thumbnails.ItemsSource = viewModel.PageThumbnails.Chunk(ThumbnailsInRow).Select(pages => new ThumbnailRow(pages)).ToList();

        var outline = OutlineRows(viewModel.OutlineNodes, viewModel.DisplayPageNumber);
        Outline.ItemsSource = outline;
        Bookmarks.ItemsSource = viewModel.BookmarksPane.Rows;
        Comments.ItemsSource = viewModel.CommentsPane.Rows;
        NoOutline.IsVisible = outline.Count == 0;
        NoBookmarks.IsVisible = !viewModel.HasBookmarks;
        NoComments.IsVisible = !viewModel.HasComments;

        Tabs.SelectedIndex = tab;
        ShowTab();
        Tabs.SelectionChanged += (_, _) =>
        {
            ShowTab();
            ScrollToCurrentPage();
        };
    }

    internal int SelectedTab => Tabs.SelectedIndex;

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

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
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
            _viewModel.NotifyThumbnailViewport(page.PageIndex, isVisible: true);
            _ = _viewModel.EnsureThumbnailLoadedAsync(page.PageIndex);
        }
    }

    private void HideThumbnailRow(Control container)
    {
        if (!_shownRows.Remove(container, out var row))
            return;
        foreach (var page in row.Pages)
            _viewModel.NotifyThumbnailViewport(page.PageIndex, isVisible: false);
    }

    private void OnThumbnailClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: PageThumbnail page })
            _go(() => _viewModel.GoToPageCommand.Execute(page.PageIndex).Subscribe());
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
