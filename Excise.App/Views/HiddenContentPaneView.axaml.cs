using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>The Hidden Content pane (#2687): what the document holds and does not show.</summary>
internal partial class HiddenContentPaneView : UserControl
{
    public HiddenContentPaneView() => InitializeComponent();

    /// <summary>A click on the finding already chosen goes back to it: the selection does not change, so the binding says nothing.</summary>
    private void OnFindingTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) != null)
            viewModel.HiddenContent.RevealSelected();
    }
}
