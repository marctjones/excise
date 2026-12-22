using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Excise.App.Views;

/// <summary>Help > Keyboard Shortcuts: the <see cref="Models.KeyboardShortcutSheet"/> in a dialog.</summary>
internal partial class KeyboardShortcutsDialog : Window
{
    public KeyboardShortcutsDialog() => InitializeComponent();

    private void OnCloseClicked(object? sender, RoutedEventArgs e) => Close();
}
