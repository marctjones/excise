using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Excise.App.Models;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>The Bookmarks pane (#2379): the reader's own bookmarks, renamed in their rows.</summary>
internal partial class BookmarksPaneView : UserControl
{
    public BookmarksPaneView() => InitializeComponent();

    /// <summary>A click on the bookmark already chosen goes back to it (#2379), as for comments.</summary>
    private void OnBookmarkTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel && e.Source is Visual source
            && source.FindAncestorOfType<TextBox>(includeSelf: true) == null
            && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) != null)
            viewModel.BookmarksPane.RevealSelected();
    }

    private void OnBookmarkDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel && e.Source is Visual source
            && source.FindAncestorOfType<TextBox>(includeSelf: true) == null
            && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) != null)
            viewModel.BookmarksPane.RenameCommand.Execute().Subscribe();
    }

    /// <summary>
    /// The Bookmarks list's keys (#2379). A handler and not key bindings: Avalonia runs those before
    /// the focused text box sees the key, so Delete would remove the bookmark being renamed.
    /// </summary>
    private void OnBookmarksListKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { BookmarksPane: var pane } || e.KeyModifiers != KeyModifiers.None)
            return;
        if (e.Source is TextBox { DataContext: ReaderBookmark bookmark })
        {
            if (e.Key is not (Key.Enter or Key.Escape))
                return;
            if (e.Key == Key.Enter)
                pane.CommitRename(bookmark);
            else
                bookmark.IsRenaming = false;
            BookmarksList.ContainerFromItem(bookmark)?.Focus();
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.Delete or Key.Back:
                pane.DeleteCommand.Execute().Subscribe();
                break;
            case Key.F2:
                pane.RenameCommand.Execute().Subscribe();
                break;
            case Key.Enter:
                pane.RevealSelected();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>The name box takes the caret, with the old name selected, when it appears.</summary>
    private void OnBookmarkNameBoxPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty && sender is TextBox { IsVisible: true, DataContext: ReaderBookmark { IsRenaming: true } } box)
            Dispatcher.UIThread.Post(() =>
            {
                box.Focus();
                box.SelectAll();
            });
    }

    /// <summary>Clicking elsewhere keeps what was typed.</summary>
    private void OnBookmarkNameBoxLostFocus(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel && sender is TextBox { DataContext: ReaderBookmark bookmark })
            viewModel.BookmarksPane.CommitRename(bookmark);
    }
}
