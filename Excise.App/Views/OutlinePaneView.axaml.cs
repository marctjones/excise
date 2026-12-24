using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Excise.App.Models;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>The Outline pane: the document's own table of contents.</summary>
internal partial class OutlinePaneView : UserControl
{
    public OutlinePaneView()
    {
        InitializeComponent();

        // #2445: only a left click follows an outline entry. TreeViewItem selects on a right press
        // too, and selecting navigates, so the press is stopped on the tunnel, before the row sees it.
        OutlineTree.AddHandler(PointerPressedEvent, (_, e) =>
            e.Handled |= !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// A click on the outline entry that is already selected goes to its page again (the reader
    /// scrolled away and wants to go back): the selection binding only sees changes. A click on
    /// the arrow that opens an entry only opens it.
    /// </summary>
    private void OnOutlineEntryTapped(object? sender, TappedEventArgs e)
    {
        var source = e.Source as Visual;
        if (DataContext is MainWindowViewModel vm
            && source?.FindAncestorOfType<ToggleButton>(includeSelf: true) == null
            && source?.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext is OutlineNode node)
            vm.JumpToOutline(node);
    }
}
