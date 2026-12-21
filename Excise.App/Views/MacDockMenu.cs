using Avalonia.Controls;
using System.Collections.ObjectModel;
using System.Windows.Input;

namespace Excise.App.Views;

/// <summary>
/// #2476: the macOS Dock icon's menu lists the recent documents, as Preview's does. Set once
/// on the application with <see cref="NativeDock"/>; Avalonia.Native binds the Dock menu to
/// the first managed menu it is given (as it does a window's, #1584), so the items are
/// replaced, never the menu.
/// </summary>
internal static class MacDockMenu
{
    /// <summary>
    /// A menu that follows <paramref name="recentFiles"/> (the app's one shared list) and
    /// hands a chosen path to <paramref name="open"/>.
    /// </summary>
    public static NativeMenu Create(ObservableCollection<string> recentFiles, Action<string> open)
    {
        ArgumentNullException.ThrowIfNull(recentFiles);
        ArgumentNullException.ThrowIfNull(open);

        var menu = new NativeMenu();
        var command = new OpenPathCommand(open);
        recentFiles.CollectionChanged += (_, _) => Rebuild(menu, recentFiles, command);
        Rebuild(menu, recentFiles, command);
        return menu;
    }

    private static void Rebuild(NativeMenu menu, ObservableCollection<string> recentFiles, ICommand command)
    {
        // One at a time: Clear() raises Reset without the old items, leaving their Parent set.
        while (menu.Items.Count > 0)
            menu.Items.RemoveAt(menu.Items.Count - 1);

        var paths = recentFiles.ToArray();
        var labels = Services.RecentFilesList.MenuLabels(paths);
        for (var i = 0; i < paths.Length; i++)
        {
            menu.Items.Add(new NativeMenuItem(labels[i])
            {
                ToolTip = paths[i],
                Command = command,
                CommandParameter = paths[i],
            });
        }
    }

    /// <summary>Opens the item's path; always available, as a Finder open is.</summary>
    private sealed class OpenPathCommand(Action<string> open) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => parameter is string;

        public void Execute(object? parameter)
        {
            if (parameter is string path)
                open(path);
        }
    }
}
