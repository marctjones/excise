using System;
using System.Collections.Specialized;
using System.Linq;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// Builds the macOS application menu — the bold app-name menu that hosts
/// "About Excise" and "Settings…" (the macOS 13+ name; Avalonia appends the standard
/// Services / Hide / Quit items automatically).
///
/// This menu MUST be set on the Application during <see cref="App.Initialize"/>,
/// before Avalonia constructs its one-shot <c>MenuTarget.Application</c> exporter
/// — otherwise the exporter installs its built-in default ("About Avalonia" →
/// AboutAvaloniaDialog) and never re-reads (#834). Because that is earlier than
/// any window, the items cannot capture a view-model; they resolve the current
/// main window's view-model lazily at click time via <paramref name="currentViewModel"/>.
/// </summary>
internal static class MacApplicationMenu
{
    public static NativeMenu Build(Func<MainWindowViewModel?> currentViewModel)
    {
        ArgumentNullException.ThrowIfNull(currentViewModel);

        var menu = new NativeMenu();

        var about = new NativeMenuItem(Strings.AboutExcise);
        about.Click += (_, _) => Invoke(currentViewModel, vm => vm.Help.AboutCommand);
        menu.Add(about);

        menu.Add(new NativeMenuItemSeparator());

        var preferences = new NativeMenuItem(Strings.Settings2)
        {
            Gesture = new KeyGesture(Key.OemComma, KeyModifiers.Meta)
        };
        preferences.Click += (_, _) => Invoke(currentViewModel, vm => vm.Preferences.ShowPreferencesCommand);
        menu.Add(preferences);

        // See issue #2514: Avalonia.Native appends the standard items (Services, Hide, Hide
        // Others, Show All, Quit) when it exports this menu, and gives Hide Others ⌥⌘Q.
        if (menu.Items is INotifyCollectionChanged items)
            items.CollectionChanged += (_, _) => CorrectStandardItems(menu);

        return menu;
    }

    internal static readonly KeyGesture HideOthersGesture = new(Key.H, KeyModifiers.Alt | KeyModifiers.Meta);

    /// <summary>Gives the standard Hide Others item AppKit's key equivalent, ⌥⌘H (#2514).</summary>
    internal static void CorrectStandardItems(NativeMenu menu)
    {
        foreach (var item in menu.Items.OfType<NativeMenuItem>())
        {
            if (item.Header == "Hide Others" && !Equals(item.Gesture, HideOthersGesture))
                item.Gesture = HideOthersGesture;
        }
    }

    private static void Invoke(
        Func<MainWindowViewModel?> currentViewModel,
        Func<MainWindowViewModel, ICommand?> pick)
    {
        if (currentViewModel() is { } vm
            && pick(vm) is { } command
            && command.CanExecute(null))
        {
            command.Execute(null);
        }
    }
}
