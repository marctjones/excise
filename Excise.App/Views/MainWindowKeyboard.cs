using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Excise.App.ViewModels;
using Excise.App.Services.Input;

namespace Excise.App.Views;

/// <summary>
/// Window shortcuts, the page box, and whether Cut or Paste has a focused text box (#1888, #1962, #2315, #2840).
/// <see cref="MainWindow"/> keeps <c>MainWindow_KeyDown</c> for the tests that look it up by name.
/// </summary>
internal sealed class MainWindowKeyboard
{
    private readonly MainWindow _window;

    internal MainWindowKeyboard(MainWindow window) => _window = window;

    internal void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _window.DataContext is not MainWindowViewModel viewModel)
            return;

        var focused = _window.FocusManager?.GetFocusedElement();
        var action = Excise.App.Services.Input.WindowShortcutResolver.Resolve(e.Key, e.KeyModifiers,
            new(viewModel.Search.IsSearchVisible, viewModel.IsRedactionMode, viewModel.CanCopyText,
                focused is TextBox, focused is ComboBox, viewModel.ArmedAnnotationTool is not null || viewModel.IsCropMode || viewModel.IsCopyAreaMode || viewModel.Placing.Placement is not null, viewModel.FullScreen.IsOn,
                viewModel.AnnotationSelection.Selected is not null),
            OperatingSystem.IsMacOS());
        if (action == Excise.App.Services.Input.WindowShortcut.None)
            return;

        if (!_window.TryMoveBetweenAreas(action))
            viewModel.ExecuteWindowShortcut(action);

        e.Handled = true;
    }

    /// <summary>#2315: Go to Page puts the caret in the status bar's page box, its text selected.</summary>
    internal void FocusPageBox()
    {
        var box = _window.FindControl<TextBox>("PageNumberBox");
        if (box is not { IsEffectivelyVisible: true })
            return;
        box.Focus();
        box.SelectAll();
    }

    /// <summary>#2315: leaving the page box without Enter shows the current page again.</summary>
    internal void OnPageNumberBoxLostFocus(object? sender, RoutedEventArgs e) =>
        (_window.DataContext as MainWindowViewModel)?.Navigation.RefreshPageBox();

    internal void OnAnyControlGotFocus(object? sender, FocusChangedEventArgs e) =>
        NoteWhetherTyping(e.NewFocusedElement);

    internal void NoteWhetherTyping(IInputElement? focused)
    {
        if (_window.DataContext is MainWindowViewModel vm)
        {
            var editable = focused is TextBox { IsReadOnly: false, IsEffectivelyVisible: true };
            vm.ClipboardEdit.CanCutFocusedText = editable;
            vm.ClipboardEdit.CanPasteFocusedText = editable;
        }
    }
}
