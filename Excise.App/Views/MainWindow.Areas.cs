using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Excise.App.Controls;
using Excise.App.Services.Input;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>F6 and Shift+F6 move the focus between the window's areas (#2465).</summary>
internal partial class MainWindow
{
    internal bool TryMoveBetweenAreas(WindowShortcut action)
    {
        if (action is not (WindowShortcut.NextArea or WindowShortcut.PreviousArea))
            return false;
        MoveToArea(action == WindowShortcut.NextArea ? 1 : -1);
        return true;
    }

    private void MoveToArea(int step)
    {
        Control[] areas = [ToolbarRows, LeftSidebarHost, DocumentArea, TaskPanelHost, SearchBar];
        var shown = areas.Where(area => area.IsEffectivelyVisible).ToList();
        // The open note card lies over the document, on a layer of its own (#1647).
        var at = shown.FindIndex(area => area.IsKeyboardFocusWithin ||
            (ReferenceEquals(area, DocumentArea) && StickyNoteLayer.IsKeyboardFocusWithin));
        // From anywhere else, such as the status bar: the first area, or backwards the last.
        if (at < 0 && step < 0)
            at = 0;

        // An area with nothing to focus, such as a toolbar with every button disabled, is passed over.
        for (var tried = 0; tried < shown.Count; tried++)
        {
            at = (at + step + shown.Count) % shown.Count;
            if (FocusArea(shown[at]))
                return;
        }
    }

    private bool FocusArea(Control area)
    {
        if (ReferenceEquals(area, DocumentArea) && _pdfViewerControl is { IsEffectivelyVisible: true } viewer)
            return viewer.Focus(NavigationMethod.Tab);

        if (ReferenceEquals(area, SearchBar))
        {
            SearchTextBox.SelectAll();
            return SearchTextBox.Focus(NavigationMethod.Tab);
        }

        // A pane's list is what the reader goes there for, not the buttons above it.
        if (ReferenceEquals(area, LeftSidebarHost) || ReferenceEquals(area, TaskPanelHost))
        {
            foreach (var list in area.GetVisualDescendants().OfType<ItemsControl>())
            {
                if (list is ListBox or TreeView && list.IsEffectivelyVisible && FocusCurrentItem(list))
                    return true;
            }
        }

        return ToolStrip.Reachable(area).FirstOrDefault()?.Focus(NavigationMethod.Tab) == true;
    }

    /// <summary>The list's selected row, or the thumbnail of the page being read; else the first row.</summary>
    private bool FocusCurrentItem(ItemsControl list)
    {
        if (list.ItemCount == 0)
            return false;

        if (list is TreeView tree)
        {
            var row = (tree.SelectedItem is { } selected ? tree.TreeContainerFromItem(selected) : null)
                ?? tree.ContainerFromIndex(0);
            return row?.Focus(NavigationMethod.Tab) == true;
        }

        var index = ReferenceEquals(list, ThumbnailsPanel.ThumbnailsItemsControl)
            ? (DataContext as MainWindowViewModel)?.CurrentPageIndex ?? 0
            : ((ListBox)list).SelectedIndex;
        if (index < 0 || index >= list.ItemCount)
            index = 0;
        list.ScrollIntoView(index);
        list.UpdateLayout();
        return list.ContainerFromIndex(index)?.Focus(NavigationMethod.Tab) == true;
    }

    /// <summary>
    /// Closing the find bar hides the control that had the focus, which leaves the focus nowhere and
    /// the reading keys dead: give it to the page.
    /// </summary>
    private void ReturnFocusToPageAfterSearch() => Dispatcher.UIThread.Post(() =>
    {
        if (FocusManager?.GetFocusedElement() is null && _pdfViewerControl is { IsEffectivelyVisible: true } viewer)
            viewer.Focus();
    }, DispatcherPriority.Input);
}
