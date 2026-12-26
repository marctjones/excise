using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// Full screen and dark pages on the window (#2316, #2324, #2840). The window keeps
/// <see cref="MainWindow.IsFullScreen"/> and <see cref="MainWindow.DarkPages"/>.
/// </summary>
internal sealed class MainWindowFullScreen
{
    private readonly MainWindow _window;
    private bool _isFullScreen;
    private bool? _isDarkPages; // null until the first session has restored it
    private WindowState _stateBeforeFullScreen;

    internal MainWindowFullScreen(MainWindow window) => _window = window;

    internal bool IsFullScreen => _isFullScreen;

    internal bool? DarkPages
    {
        get => _isDarkPages;
        set => _isDarkPages = value;
    }

    /// <summary>
    /// The window follows View ▸ Full Screen (#2316). Leaving puts back the state it had, which on
    /// macOS can be full screen too: the green button keeps the toolbar, this command hides it.
    /// </summary>
    internal void OnViewingModeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.IsDarkPages))
            _isDarkPages = (sender as MainWindowViewModel)?.IsDarkPages;
        if (e.PropertyName == nameof(MainWindowViewModel.ShownViewRotation))
        {
            // #2324: these are laid out once, where the page was; the viewer turns it in this same turn.
            Dispatcher.UIThread.Post(() =>
            {
                _window.ViewerConnection.UpdateSearchHighlightsCanvas();
                _window.ViewerConnection.UpdateRedactionOverlays();
            });
        }
        if (e.PropertyName != nameof(MainWindowViewModel.IsFullScreen)
            || sender is not MainWindowViewModel viewModel || viewModel.IsFullScreen == _isFullScreen)
            return;
        _isFullScreen = viewModel.IsFullScreen;
        if (_isFullScreen)
        {
            _stateBeforeFullScreen = _window.WindowState;
            _window.WindowState = WindowState.FullScreen;
            // The control that had the focus may be hidden now, and the keys go to the focused one.
            _window.Viewer?.Focus();
        }
        else if (_window.WindowState == WindowState.FullScreen)
        {
            _window.WindowState = _stateBeforeFullScreen;
        }
    }

    /// <summary>The system took the window out of full screen (a gesture, the green button): bring the toolbar back.</summary>
    internal void LeaveFullScreenWithTheWindow(AvaloniaPropertyChangedEventArgs e)
    {
        if (_isFullScreen && e.Property == Window.WindowStateProperty
            && e.GetOldValue<WindowState>() == WindowState.FullScreen
            && _window.DataContext is MainWindowViewModel viewModel)
            viewModel.IsFullScreen = false;
    }
}
