using System.Reactive;
using Excise.App.Services.Input;

namespace Excise.App.ViewModels;

/// <summary>
/// Runs the command a window shortcut stands for (#1962, #2814). Which key is which
/// shortcut stays on <see cref="WindowShortcutResolver"/>.
/// </summary>
internal sealed class WindowShortcutActions
{
    private readonly MainWindowViewModel _vm;

    internal WindowShortcutActions(MainWindowViewModel vm) => _vm = vm;

    internal void Execute(WindowShortcut action)
    {
        if (ExecuteFile(action) || ExecuteView(action) || ExecuteFind(action)
            || ExecutePage(action) || ExecuteEdit(action))
            return;
    }

    private bool ExecuteFile(WindowShortcut action)
    {
        switch (action)
        {
            case WindowShortcut.OpenFile:
                _vm.OpenFileCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.OpenInNewTab:
                _vm.Session.OpenInNewTabCommand.Execute().Subscribe();
                return true;
            case WindowShortcut.SaveFile:
                _vm.SaveFileCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.SaveAs:
                _vm.SaveAsCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.CloseDocument:
                _vm.CloseDocumentCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.Print:
                _vm.Printing.PrintCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.Quit:
                _vm.ExitCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.ShowPreferences:
                _vm.Preferences.ShowPreferencesCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.ShowShortcuts:
                _vm.Help.ShowShortcutsCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.ShowDocumentation:
                _vm.Help.ShowDocumentationCommand?.Execute().Subscribe();
                return true;
            default:
                return false;
        }
    }

    private bool ExecuteView(WindowShortcut action)
    {
        switch (action)
        {
            case WindowShortcut.ToggleOutline:
                _vm.Sidebar.ToggleOutlineCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.ToggleThumbnails:
                _vm.Sidebar.ToggleThumbnailsCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.ToggleFullScreen:
                _vm.FullScreen.ToggleFullScreenCommand.Execute().Subscribe();
                return true;
            case WindowShortcut.RotateViewLeft:
                _vm.ViewTurn.RotateViewLeftCommand.Execute().Subscribe();
                return true;
            case WindowShortcut.RotateViewRight:
                _vm.ViewTurn.RotateViewRightCommand.Execute().Subscribe();
                return true;
            case WindowShortcut.ZoomActualSize:
                _vm.Navigation.ZoomActualSizeCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.ZoomFitWidth:
                _vm.Navigation.ZoomFitWidthCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.ZoomFitPage:
                _vm.Navigation.ZoomFitPageCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.ZoomIn:
                _vm.Navigation.ZoomInCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.ZoomOut:
                _vm.Navigation.ZoomOutCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.ToggleContinuousView:
                _vm.PageLayout.ToggleContinuousViewCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.FocusPageBox:
                _vm.FocusPageBox();
                return true;
            case WindowShortcut.BookmarkPage:
                _vm.BookmarksPane.ToggleCurrentPageCommand.Execute().Subscribe();
                return true;
            default:
                return false;
        }
    }

    private bool ExecuteFind(WindowShortcut action)
    {
        switch (action)
        {
            case WindowShortcut.UseSelectionForFind:
                _vm.SelectionFind.UseSelectionForFindCommand.Execute().Subscribe();
                return true;
            case WindowShortcut.ToggleSearch:
                _vm.Search.ShowSearchCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.FindNext:
                _vm.Search.FindNextCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.FindPrevious:
                _vm.Search.FindPreviousCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.CloseSearch:
                _vm.Search.CloseSearchCommand?.Execute().Subscribe();
                return true;
            default:
                return false;
        }
    }

    private bool ExecutePage(WindowShortcut action)
    {
        switch (action)
        {
            case WindowShortcut.GoBack:
                _vm.Navigation.GoBackCommand.Execute().Subscribe();
                return true;
            case WindowShortcut.GoForward:
                _vm.Navigation.GoForwardCommand.Execute().Subscribe();
                return true;
            case WindowShortcut.NextPage:
                _vm.Navigation.NextPageCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.PreviousPage:
                _vm.Navigation.PreviousPageCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.FirstPage:
                _vm.Navigation.GoToFirstPage();
                return true;
            case WindowShortcut.LastPage:
                _vm.Navigation.GoToLastPage();
                return true;
            case WindowShortcut.RotatePageLeft:
                _vm.PageOrganization.RotatePageLeftCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.RotatePageRight:
                _vm.PageOrganization.RotatePageRightCommand?.Execute().Subscribe();
                return true;
            default:
                return false;
        }
    }

    private bool ExecuteEdit(WindowShortcut action)
    {
        switch (action)
        {
            case WindowShortcut.DisarmAnnotationTool:
                _vm.AnnotationGestures.DisarmAnnotationTool();
                return true;
            case WindowShortcut.ApplyRedaction:
                _vm.ApplyRedactionCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.ToggleRedactionMode:
                _vm.ToggleRedactionModeCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.ToggleTextSelectionMode:
                _vm.ClipboardEdit.ToggleTextSelectionModeCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.Undo:
                _vm.History.UndoCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.Redo:
                _vm.History.RedoCommand?.Execute().Subscribe();
                return true;
            case WindowShortcut.SelectAllText:
                _vm.ClipboardEdit.SelectAllTextCommand.Execute().Subscribe();
                return true;
            case WindowShortcut.CopyText:
                _vm.ClipboardEdit.CopyTextCommand.Execute().Subscribe();
                return true;
            case WindowShortcut.Cut:
                _vm.ClipboardEdit.CutFocusedTextCommand.Execute().Subscribe();
                return true;
            case WindowShortcut.Paste:
                _vm.ClipboardEdit.PasteFocusedTextCommand.Execute().Subscribe();
                return true;
            case WindowShortcut.DeleteAnnotation:
                _ = _vm.AnnotationSelection.DeleteAsync();
                return true;
            default:
                return false;
        }
    }
}
