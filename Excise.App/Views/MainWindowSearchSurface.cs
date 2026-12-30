using System.Reactive;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Excise.App.Models;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// Search on the window (#2447, #2600, #2840): focus the field, jump from a result,
/// Enter and Escape in the box. XAML still binds the window's handler names.
/// </summary>
internal sealed class MainWindowSearchSurface
{
    private readonly MainWindow _window;

    internal MainWindowSearchSurface(MainWindow window) => _window = window;

    /// <summary>#2447: Find puts the caret in the search field, its text selected, however it was asked for.</summary>
    internal void FocusSearchField(MainWindowViewModel viewModel)
    {
        if (!viewModel.Search.IsSearchVisible)
            return;
        var searchBox = _window.FindControl<TextBox>("SearchTextBox");
        // Visibility just changed: retain the original deferred focus/select-all after layout.
        Dispatcher.UIThread.Post(() =>
        {
            searchBox?.Focus();
            searchBox?.SelectAll();
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// A click on a search result jumps to it even when the row is already the selected one
    /// (the user scrolled away and wants to go back): the selection binding only sees changes.
    /// </summary>
    internal void OnSearchResultTapped(object? sender, TappedEventArgs e)
    {
        if (_window.DataContext is MainWindowViewModel vm
            && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is SearchMatch match)
            vm.Search.JumpToSearchMatch(match);
    }

    /// <summary>
    /// Enter inside the search box searches at once (skips the debounce), then goes to
    /// the next match, or with Shift the previous one (#2600). Escape closes the search bar.
    /// </summary>
    internal void OnSearchTextBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (_window.DataContext is not MainWindowViewModel vm) return;

        if (e.Key == Key.Enter)
        {
            vm.Search.FindFromSearchBox(backwards: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.Search.CloseSearchCommand?.Execute().Subscribe();
            e.Handled = true;
        }
    }
}
