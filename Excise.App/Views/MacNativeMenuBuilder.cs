using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Utilities;
using Excise.App.Automation;
using Excise.App.ViewModels;
using Excise.Core.Automation;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Windows.Input;

namespace Excise.App.Views;

/// <summary>
/// #2473: the macOS menu bar, generated from the one menu definition, <c>MainMenuBar</c> in
/// MainWindow.axaml. Every item mirrors its XAML item live: title, command, parameter,
/// enabled and checked state, tooltip. The key equivalent comes from the item's command id
/// through <see cref="Services.Input.CommandShortcutPolicy"/>, so macOS gets ⌘ and Preview's
/// keys where Windows and Linux get Ctrl. What macOS names or places differently is said on
/// the XAML item with <see cref="MacMenu"/>; only the Window menu is built here, because it
/// carries AppKit integration the in-window menu has no counterpart for.
/// </summary>
/// <remarks>
/// <para>One generated menu per window, for the window's life (#1584): Avalonia.Native
/// binds a window's native menu to the first managed menu it is given and throws "The menu
/// being updated does not match" when handed another, and the same check applies to every
/// submenu. A tab switch changes the window's DataContext; the XAML bindings follow it and
/// the mirror follows them, so no menu or submenu is ever replaced.</para>
/// <para>#1551: the mirror holds the window's own controls and listens to view models and
/// commands only through weak subscriptions, so a closed tab's view model is not kept
/// alive by the window that showed it.</para>
/// </remarks>
internal static class MacNativeMenuBuilder
{
    /// <summary>The macOS menu bar for the window whose in-window menu is <paramref name="source"/>.</summary>
    public static NativeMenu Create(Menu source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new MenuMirror(source).Menu;
    }

    /// <summary>The title an item shows on macOS: its <see cref="MacMenu"/> title, or its own without access keys.</summary>
    internal static string? MacTitle(MenuItem item) =>
        MacMenu.GetHeader(item) ?? StripAccessKeys(item.Header as string ?? item.Header?.ToString());

    /// <summary>"Save _As..." reads "Save As..."; "__" is a literal underscore.</summary>
    internal static string? StripAccessKeys(string? header)
    {
        if (header is null || !header.Contains('_', StringComparison.Ordinal))
            return header;
        var text = new StringBuilder(header.Length);
        for (var i = 0; i < header.Length; i++)
        {
            if (header[i] != '_')
                text.Append(header[i]);
            else if (i + 1 < header.Length && header[i + 1] == '_')
                text.Append(header[++i]);
        }
        return text.ToString();
    }

    internal static KeyGesture? GestureFor(string? commandId) =>
        commandId is not null && PdfCommandRegistry.TryGet(commandId, out var command)
            ? Services.Input.CommandShortcutPolicy.GetGesture(command, mac: true)
            : null;

    private sealed class MenuMirror
    {
        private readonly WindowMenu _windowMenu;

        public MenuMirror(Menu source)
        {
            _windowMenu = new WindowMenu(source);
            AddAll(Menu, MirrorChildren(source.Items));
            Menu.NeedsUpdate += (_, _) => _windowMenu.Refresh();
        }

        public NativeMenu Menu { get; } = new();

        /// <summary>The native items for one level of the XAML menu, after the <see cref="MacMenu"/> hints.</summary>
        public List<NativeMenuItemBase> MirrorChildren(IEnumerable items)
        {
            var sources = items.OfType<Control>().Where(c => !MacMenu.GetOmit(c)).ToList();
            PlaceItems(sources);

            var result = new List<NativeMenuItemBase>();
            for (var i = 0; i < sources.Count; i++)
            {
                if (MacMenu.GetSubmenu(sources[i]) is not { } group)
                {
                    result.Add(MirrorItem(sources[i]));
                    continue;
                }

                var submenu = new NativeMenuItem(group) { Menu = new NativeMenu() };
                var run = new List<NativeMenuItemBase>();
                for (; i < sources.Count && MacMenu.GetSubmenu(sources[i]) == group; i++)
                    run.Add(MirrorItem(sources[i]));
                i--;
                AddAll(submenu.Menu, run);
                result.Add(submenu);
            }
            return result;
        }

        private static void PlaceItems(List<Control> sources)
        {
            foreach (var moving in sources.Where(c => MacMenu.GetPlaceAfter(c) is not null).ToList())
            {
                var anchorId = MacMenu.GetPlaceAfter(moving);
                var anchor = sources.FirstOrDefault(c => CommandAccessibility.GetCommandId(c) == anchorId);
                if (anchor is null)
                    continue;
                sources.Remove(moving);
                sources.Insert(sources.IndexOf(anchor) + 1, moving);
            }
        }

        private NativeMenuItemBase MirrorItem(Control source) => source switch
        {
            MenuItem item when MacMenu.GetIsWindowMenu(item) => _windowMenu.Item,
            MenuItem item => new MirroredItem(item, this).Native,
            _ => new NativeMenuItemSeparator(),
        };
    }

    /// <summary>
    /// Adds <paramref name="items"/> without a leading, trailing or doubled separator, which
    /// the <see cref="MacMenu"/> omissions and moves would otherwise leave behind.
    /// </summary>
    private static void AddAll(NativeMenu menu, IEnumerable<NativeMenuItemBase> items)
    {
        foreach (var item in items)
        {
            if (item is NativeMenuItemSeparator
                && (menu.Items.Count == 0 || menu.Items[^1] is NativeMenuItemSeparator))
            {
                continue;
            }
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0 && menu.Items[^1] is NativeMenuItemSeparator)
            menu.Items.RemoveAt(menu.Items.Count - 1);
    }

    /// <summary>
    /// Removes every item one at a time: <c>Clear()</c> raises Reset without the old items,
    /// so <see cref="NativeMenu"/> would leave each item's Parent set.
    /// </summary>
    private static void RemoveAll(NativeMenu menu)
    {
        while (menu.Items.Count > 0)
            menu.Items.RemoveAt(menu.Items.Count - 1);
    }

    /// <summary>One XAML <see cref="MenuItem"/> and the native item that mirrors it.</summary>
    private sealed class MirroredItem : IWeakEventSubscriber<EventArgs>
    {
        private readonly MenuItem _source;
        private readonly bool _isLeaf;
        private ICommand? _command;
        private INotifyCollectionChanged? _entries;
        private bool _enabled = true;

        public MirroredItem(MenuItem source, MenuMirror owner)
        {
            _source = source;
            Native = new NativeMenuItem();

            if (source.ItemsSource is not null || source.Classes.Contains("menu-entries"))
            {
                // Open Recent: the view model's entries (MenuEntry records), rebuilt on every change.
                Native.Menu = new NativeMenu();
                ObserveEntries();
            }
            else if (source.Items.Count > 0)
            {
                Native.Menu = new NativeMenu();
                AddAll(Native.Menu, owner.MirrorChildren(source.Items));
            }
            else
            {
                _isLeaf = true;
                // A key equivalent belongs to a command, not to one value of its parameter (the stamps).
                if (source.CommandParameter is null)
                    Native.Gesture = GestureFor(CommandAccessibility.GetCommandId(source));
            }

            Native.ToggleType = source.ToggleType;
            UpdateHeader();
            UpdateToolTip();
            UpdateChecked();
            UpdateCommand();

            source.PropertyChanged += OnSourcePropertyChanged;
            for (var ancestor = source.Parent as MenuItem; ancestor is not null; ancestor = ancestor.Parent as MenuItem)
                ancestor.PropertyChanged += OnAncestorPropertyChanged;
            // NativeMenuItem sets IsEnabled from Command.CanExecute alone whenever the command
            // raises CanExecuteChanged; the XAML item's IsEnabled binding has the last word.
            Native.PropertyChanged += OnNativePropertyChanged;
        }

        public NativeMenuItem Native { get; }

        private void OnSourcePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == MenuItem.HeaderProperty)
                UpdateHeader();
            else if (e.Property == ToolTip.TipProperty)
                UpdateToolTip();
            else if (e.Property == MenuItem.IsCheckedProperty || e.Property == MenuItem.ToggleTypeProperty)
                UpdateChecked();
            else if (e.Property == MenuItem.CommandProperty || e.Property == MenuItem.CommandParameterProperty)
                UpdateCommand();
            else if (e.Property == InputElement.IsEnabledProperty)
                UpdateEnabled();
            else if (e.Property == ItemsControl.ItemsSourceProperty && Native.Menu is not null)
                ObserveEntries();
        }

        private void OnAncestorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == InputElement.IsEnabledProperty)
                UpdateEnabled();
        }

        private void OnNativePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == NativeMenuItem.IsEnabledProperty && Native.IsEnabled != _enabled)
                Native.IsEnabled = _enabled;
        }

        public void OnEvent(object? sender, WeakEvent ev, EventArgs e)
        {
            if (Dispatcher.UIThread.CheckAccess())
                UpdateEnabled();
            else
                Dispatcher.UIThread.Post(UpdateEnabled);
        }

        private void UpdateHeader() => Native.Header = MacTitle(_source);

        private void UpdateToolTip() => Native.ToolTip = ToolTip.GetTip(_source) as string;

        private void UpdateChecked()
        {
            Native.ToggleType = _source.ToggleType;
            Native.IsChecked = _source.ToggleType != MenuItemToggleType.None && _source.IsChecked;
        }

        private void UpdateCommand()
        {
            if (!ReferenceEquals(_command, _source.Command))
            {
                if (_command is not null)
                    WeakEvents.CommandCanExecuteChanged.Unsubscribe(_command, this);
                _command = _source.Command;
                if (_command is not null)
                    WeakEvents.CommandCanExecuteChanged.Subscribe(_command, this);
            }

            Native.CommandParameter = _source.CommandParameter;
            Native.Command = _command;
            UpdateEnabled();
        }

        private void UpdateEnabled()
        {
            var enabled = _source.IsEnabled;
            if (_isLeaf)
            {
                for (var ancestor = _source.Parent as MenuItem; enabled && ancestor is not null; ancestor = ancestor.Parent as MenuItem)
                    enabled = ancestor.IsEnabled;
                enabled = enabled && (_command?.CanExecute(_source.CommandParameter) ?? true);
            }
            _enabled = enabled;
            Native.IsEnabled = enabled;
        }

        private void ObserveEntries()
        {
            if (_entries is not null)
                _entries.CollectionChanged -= OnEntriesChanged;
            _entries = _source.ItemsSource as INotifyCollectionChanged;
            if (_entries is not null)
                _entries.CollectionChanged += OnEntriesChanged;
            RebuildEntries();
        }

        private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildEntries();

        private void RebuildEntries()
        {
            var menu = Native.Menu!;
            RemoveAll(menu);
            foreach (var entry in (_source.ItemsSource ?? Array.Empty<object>()).OfType<MenuEntry>())
            {
                if (entry.Header == MenuEntry.Separator.Header)
                {
                    menu.Items.Add(new NativeMenuItemSeparator());
                    continue;
                }
                var item = new NativeMenuItem(entry.Header)
                {
                    Command = entry.Command,
                    CommandParameter = entry.CommandParameter,
                    ToolTip = entry.ToolTip,
                    ToggleType = entry.IsRadio ? MenuItemToggleType.Radio : MenuItemToggleType.None,
                    IsChecked = entry.IsChecked,
                };
                item.IsEnabled = entry.IsEnabled;
                menu.Items.Add(item);
            }
        }
    }

    /// <summary>
    /// The macOS Window menu (#1598, #1553): this window's document tabs with Safari's
    /// Control-Tab key equivalents, AppKit's window-tab actions, then the open documents.
    /// It follows the window's DataContext, the session the window shows.
    /// </summary>
    private sealed class WindowMenu : IWeakEventSubscriber<PropertyChangedEventArgs>
    {
        private readonly Menu _source;
        private readonly List<NativeMenuItem> _tabActionItems = new();
        private readonly List<DocumentTabSwitchCommand> _documentTabCommands = new();
        private readonly int _fixedItemCount;
        private WeakReference<MainWindowViewModel>? _observed;
        private string? _documentsSnapshot;

        public WindowMenu(Menu source)
        {
            _source = source;
            // ⚠️ The first two items are THE ONLY WAY Control-Tab reaches the in-app tabs on
            // macOS. MainWindow.OnTabSwitchKeyDown handles the same gesture through a
            // tunnelling KeyDown handler, which works on Windows and Linux and never fires
            // here: AppKit takes Control-Tab as a key-view/key-equivalent keystroke, so
            // Avalonia is not told (#1598, measured with a real CGEvent). Avalonia maps
            // Key.Tab to the NSMenuItem key equivalent "\t" (KeyTransform.mm), and an item's
            // native validation asks its IsEnabled, which Avalonia keeps in step with
            // Command.CanExecute — hence the live CanExecute on DocumentTabSwitchCommand.
            //
            // The macOS actions below them keep AppKit's own names with "Window" added: they
            // switch the NSWindow tab group (several excise WINDOWS merged into one), which is
            // a different thing from the document tabs of one window.
            Item = new NativeMenuItem("Window") { Menu = new NativeMenu() };
            var menu = Item.Menu;
            // The standard window commands come first, as in every Mac app (Apple HIG, Window menu).
            menu.Items.Add(new NativeMenuItem("Minimize")
            {
                Command = new WindowCommand(source, MinimizeWindow),
                Gesture = new KeyGesture(Key.M, KeyModifiers.Meta),
            });
            menu.Items.Add(new NativeMenuItem("Zoom") { Command = new WindowCommand(source, ZoomWindow) });
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(DocumentTabItem("Show Previous Tab", -1, new KeyGesture(Key.Tab, KeyModifiers.Control | KeyModifiers.Shift)));
            menu.Items.Add(DocumentTabItem("Show Next Tab", +1, new KeyGesture(Key.Tab, KeyModifiers.Control)));
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(TabActionItem("Show Previous Window Tab", Workspace.MacWindowTabbing.TabAction.SelectPreviousTab));
            menu.Items.Add(TabActionItem("Show Next Window Tab", Workspace.MacWindowTabbing.TabAction.SelectNextTab));
            // ⚠️ #1615: these two are the APPKIT actions on the NSWindow tab group, while the
            // in-window Window menu's identically titled items act on the in-app tabs.
            menu.Items.Add(TabActionItem("Move Tab to New Window", Workspace.MacWindowTabbing.TabAction.MoveTabToNewWindow));
            menu.Items.Add(TabActionItem("Merge All Windows", Workspace.MacWindowTabbing.TabAction.MergeAllWindows));
            // No "Show or Hide Tab Bar" (#1649): AppKit's toggleTabBar: acts on the NSWindow tab
            // bar, but excise draws its own in-window tab strip, so the item did nothing.
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(new NativeMenuItem("Bring All to Front") { Command = new WindowCommand(source, BringAllToFront) });
            _fixedItemCount = menu.Items.Count;

            source.PropertyChanged += (_, e) =>
            {
                if (e.Property == StyledElement.DataContextProperty)
                    Refresh();
            };
            Refresh();
        }

        public NativeMenuItem Item { get; }

        private MainWindowViewModel? ViewModel => _source.DataContext as MainWindowViewModel;

        public void OnEvent(object? sender, WeakEvent ev, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is not (null or nameof(MainWindowViewModel.OpenDocuments)))
                return;
            if (Dispatcher.UIThread.CheckAccess())
                Refresh();
            else
                Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Background);
        }

        /// <summary>Follow the shown session; rebuild the document list only when it changed.</summary>
        public void Refresh()
        {
            var viewModel = ViewModel;
            ObserveViewModel(viewModel);

            var documents = viewModel?.OpenDocuments ?? [];
            foreach (var item in _tabActionItems)
                item.IsEnabled = documents.Count > 1;
            // #1598: the tab-switch items take their enabled state from their command,
            // because that is what a native key equivalent is validated against.
            foreach (var command in _documentTabCommands)
                command.RaiseCanExecuteChanged();

            var snapshot = string.Join('\n', documents.Select(d =>
                $"{d.Title}|{d.FilePath}|{d.IsCurrent}|{d.HasUnsavedChanges}"));
            if (snapshot == _documentsSnapshot)
                return;
            _documentsSnapshot = snapshot;

            var menu = Item.Menu!;
            while (menu.Items.Count > _fixedItemCount)
                menu.Items.RemoveAt(menu.Items.Count - 1);
            if (documents.Count == 0 || viewModel is null)
                return;

            menu.Items.Add(new NativeMenuItemSeparator());
            foreach (var document in documents)
            {
                menu.Items.Add(new NativeMenuItem(MainWindowViewModel.OpenDocumentMenuHeader(document))
                {
                    ToolTip = document.FilePath,
                    Command = viewModel.ActivateOpenDocumentCommand,
                    CommandParameter = document,
                    ToggleType = MenuItemToggleType.CheckBox,
                    IsChecked = document.IsCurrent,
                });
            }
        }

        private void ObserveViewModel(MainWindowViewModel? viewModel)
        {
            MainWindowViewModel? observed = null;
            _observed?.TryGetTarget(out observed);
            if (ReferenceEquals(observed, viewModel))
                return;
            if (observed is not null)
                WeakEvents.ThreadSafePropertyChanged.Unsubscribe(observed, this);
            _observed = null;
            if (viewModel is null)
                return;
            WeakEvents.ThreadSafePropertyChanged.Subscribe(viewModel, this);
            _observed = new WeakReference<MainWindowViewModel>(viewModel);
        }

        private NativeMenuItem DocumentTabItem(string header, int step, KeyGesture gesture)
        {
            var command = new DocumentTabSwitchCommand(() => ViewModel, step);
            _documentTabCommands.Add(command);
            return new NativeMenuItem(header) { Command = command, Gesture = gesture };
        }

        private NativeMenuItem TabActionItem(string header, Workspace.MacWindowTabbing.TabAction action)
        {
            var item = new NativeMenuItem(header) { Command = new TabActionCommand(action) };
            _tabActionItems.Add(item);
            return item;
        }
    }

    private static void MinimizeWindow(Window window) => window.WindowState = WindowState.Minimized;

    /// <summary>Zoom toggles between the window's own size and filling the screen.</summary>
    private static void ZoomWindow(Window window) =>
        window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>Every open, unminimized window of the app comes forward; this one stays on top.</summary>
    private static void BringAllToFront(Window window)
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            foreach (var other in desktop.Windows.Where(w => w != window && w.IsVisible && w.WindowState != WindowState.Minimized).ToList())
                other.Activate();
        }
        window.Activate();
    }

    /// <summary>A Window menu command on the window that owns this menu bar.</summary>
    private sealed class WindowCommand(Control menu, Action<Window> action) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter)
        {
            if (TopLevel.GetTopLevel(menu) is Window window)
                action(window);
        }
    }

    /// <summary>
    /// Show the next or previous document tab of the window (#1598). Its enabled state is a
    /// property of the WINDOW, which the session does not own and can move between.
    /// </summary>
    private sealed class DocumentTabSwitchCommand(Func<MainWindowViewModel?> viewModel, int step) : ICommand
    {
        public event EventHandler? CanExecuteChanged;

        public bool CanExecute(object? parameter) => viewModel()?.CanSwitchTabs == true;

        public void Execute(object? parameter) => viewModel()?.SwitchTab(step);

        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// An AppKit tab action as a command, so every leaf of the menu has a command
    /// (CommandBindingSweepTests).
    /// </summary>
    private sealed class TabActionCommand(Workspace.MacWindowTabbing.TabAction action) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) =>
            Workspace.MacWindowTabbing.Perform(action, logger: null);
    }
}
