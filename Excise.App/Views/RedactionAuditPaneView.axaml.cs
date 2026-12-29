using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>The Redactions pane (#2962): what can still be read under each box.</summary>
internal partial class RedactionAuditPaneView : UserControl
{
    public RedactionAuditPaneView() => InitializeComponent();

    /// <summary>A click on the row already chosen goes back to it: the selection does not change, so the binding says nothing.</summary>
    private void OnRowTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) != null)
            viewModel.RedactionAudit.RevealSelected();
    }
}
