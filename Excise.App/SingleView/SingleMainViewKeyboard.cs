using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Excise.App.Services.Input;
using Excise.App.ViewModels;

namespace Excise.App.SingleView;

/// <summary>
/// A keyboard and a mouse on the one-screen view, as people attach them to a tablet: the desktop's shortcuts, for
/// what this screen has, and a menu for the right button.
/// </summary>
internal sealed class SingleMainViewKeyboard(SingleMainView view)
{
    private bool _menuIsForMouse;

    internal void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || view.Connected is not { } viewModel)
            return;
        if (e.Key == Key.Escape)
        {
            // Android makes a Back of an Escape that nobody took, and that would close the document.
            e.Handled = view.CloseOnTop() || viewModel.IsDocumentLoaded;
            return;
        }
        if (view.Panels.IsVisible || view.Placement != null)
            return;

        var focused = TopLevel.GetTopLevel(view)?.FocusManager?.GetFocusedElement();
        var shortcut = WindowShortcutResolver.Resolve(e.Key, e.KeyModifiers,
            new(viewModel.Search.IsSearchVisible, RedactionMode: false, viewModel.CanCopyText, focused is TextBox, focused is ComboBox));
        e.Handled = Run(viewModel, shortcut);
    }

    /// <summary>False for a shortcut of something that only the desktop has.</summary>
    private bool Run(MainWindowViewModel viewModel, WindowShortcut shortcut)
    {
        switch (shortcut)
        {
            case WindowShortcut.OpenFile:
            case WindowShortcut.OpenInNewTab: // every document opens beside the others here
                viewModel.ExecuteWindowShortcut(WindowShortcut.OpenFile);
                return true;
            case WindowShortcut.ShowPreferences:
                view.ShowSettings();
                return true;
            case WindowShortcut.ShowDocumentation:
            case WindowShortcut.ShowShortcuts:
                view.ShowHelp();
                return true;
        }
        if (!viewModel.IsDocumentLoaded)
            return false;
        switch (shortcut)
        {
            case WindowShortcut.CloseDocument:
                view.CloseDocument();
                return true;
            case WindowShortcut.FocusPageBox:
                view.GoToPage();
                return true;
            case WindowShortcut.ToggleThumbnails:
                view.TogglePages(PagesSheet.ThumbnailsTab);
                return true;
            case WindowShortcut.ToggleOutline:
                view.TogglePages(PagesSheet.OutlineTab);
                return true;
            case WindowShortcut.SaveFile:
            case WindowShortcut.SaveAs:
            case WindowShortcut.Print:
            case WindowShortcut.ToggleSearch:
            case WindowShortcut.UseSelectionForFind:
            case WindowShortcut.FindNext:
            case WindowShortcut.FindPrevious:
            case WindowShortcut.BookmarkPage:
            case WindowShortcut.GoBack:
            case WindowShortcut.GoForward:
            case WindowShortcut.RotateViewLeft:
            case WindowShortcut.RotateViewRight:
            case WindowShortcut.ZoomActualSize:
            case WindowShortcut.ZoomFitWidth:
            case WindowShortcut.ZoomFitPage:
            case WindowShortcut.ZoomIn:
            case WindowShortcut.ZoomOut:
            case WindowShortcut.NextPage:
            case WindowShortcut.PreviousPage:
            case WindowShortcut.FirstPage:
            case WindowShortcut.LastPage:
            case WindowShortcut.Undo:
            case WindowShortcut.Redo:
            case WindowShortcut.SelectAllText:
            case WindowShortcut.CopyText:
                viewModel.ExecuteWindowShortcut(shortcut);
                return true;
            default:
                return false;
        }
    }

    /// <summary>The right button brings the menu that a finger gets with its selection. Any other press takes it away.</summary>
    internal void OnPagePressed(object? sender, PointerPressedEventArgs e)
    {
        if (_menuIsForMouse)
            HideMenu();
        if (e.Pointer.Type != PointerType.Mouse || !e.GetCurrentPoint(view.Viewer).Properties.IsRightButtonPressed
            || view.Placement != null || (e.Source as Visual)?.FindAncestorOfType<TextBox>(includeSelf: true) != null)
            return;
        e.Handled = true;
        _menuIsForMouse = true;
        view.ShowSelectionMenuAt(e.GetPosition(view.Overlay));
    }

    /// <summary>After a choice in it, or when the page moves away under it.</summary>
    internal void HideMenu()
    {
        if (!_menuIsForMouse)
            return;
        _menuIsForMouse = false;
        view.SelectionMenu.IsVisible = false;
    }
}
