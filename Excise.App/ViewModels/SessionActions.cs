using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Reactive;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Workspace;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>What <see cref="SessionActions"/> needs from the window beyond the document service.</summary>
internal interface ISessionActionsHost
{
    /// <summary>Re-raise HasRecentFiles, RecentFileMenuItems and StartScreenFiles.</summary>
    void RaiseRecentFileBindings();
}

/// <summary>
/// This view model is one document session (#1551, #2814): the workspace host, the Window menu,
/// open-mode and appearance preferences, and watching the shared recent-files list. Android's
/// several open documents live on <c>SingleViewSession</c>, not here. Moved out of the main
/// view-model so the session owns its state.
/// </summary>
internal sealed class SessionActions : ViewModelBase
{
    private readonly PdfDocumentService _documentService;
    private readonly RecentFilesList _recentFilesList;
    private readonly ISessionActionsHost _host;
    private NotifyCollectionChangedEventHandler? _recentFilesChangedHandler;
    private ObservableCollection<string>? _observedRecentFiles;
    private DocumentOpenMode _documentOpenMode = DocumentOpenMode.Automatic;
    private string? _openDocumentsSignature;
    private AppearanceMode _appearance = AppearanceMode.System;
    private bool _reduceMotion;
    private bool _translucentSidebar;

    public SessionActions(PdfDocumentService documentService, RecentFilesList recentFilesList, ISessionActionsHost host)
    {
        _documentService = documentService;
        _recentFilesList = recentFilesList;
        _host = host;
        ActivateOpenDocumentCommand = ReactiveCommand.Create<OpenDocumentEntry>(
            entry => SessionHost?.ActivateDocument(entry));
        MoveToNewWindowCommand = ReactiveCommand.Create(() => SessionHost?.MoveToNewWindow());
        OpenInNewTabCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            if (SessionHost is { } workspace)
                await workspace.OpenInNewTabAsync();
        });
        MergeAllWindowsCommand = ReactiveCommand.Create(() => SessionHost?.MergeAllWindows());
    }

    /// <summary>
    /// The workspace-facing host of this session, or null when the view model
    /// stands alone.
    /// </summary>
    internal IDocumentSessionHost? SessionHost { get; set; }

    /// <summary>
    /// Set by the window once it has applied the persisted preferences to this
    /// session, so binding the session to a window again (a tab switch) does not
    /// reset its view mode or performance settings.
    /// </summary>
    internal bool WindowPreferencesApplied { get; set; }

    /// <summary>
    /// Where a document opened from this session goes when it already shows
    /// one. App-wide like every preference; the workspace reads it from the
    /// requesting session.
    /// </summary>
    internal DocumentOpenMode DocumentOpenMode
    {
        get => _documentOpenMode;
        set => this.RaiseAndSetIfChanged(ref _documentOpenMode, value);
    }

    /// <summary>
    /// Run a dynamic XFA form's scripts, FormCalc and JavaScript (#1570, #2754). App-wide like every
    /// preference; applies to the next document this session opens.
    /// </summary>
    internal bool RunFormCalc
    {
        get => _documentService.RunFormCalc;
        set
        {
            if (_documentService.RunFormCalc == value)
                return;
            _documentService.RunFormCalc = value;
            this.RaisePropertyChanged();
        }
    }

    /// <inheritdoc cref="Services.MacMetalPresent.FasterPageTurns"/>
    internal bool FasterPageTurns
    {
        get => Services.MacMetalPresent.FasterPageTurns;
        set => Services.MacMetalPresent.FasterPageTurns = value;
    }

    /// <summary>The language chosen for the interface (#2947), which the next start uses.</summary>
    internal InterfaceLanguage Language { get; set; }

    /// <summary>
    /// Light or dark chrome (#2002). The window applies it to the application
    /// (AppearanceService); the view model only holds the preference.
    /// </summary>
    internal AppearanceMode Appearance
    {
        get => _appearance;
        set => this.RaiseAndSetIfChanged(ref _appearance, value);
    }

    /// <summary>Preferences ▸ Reduce motion (#2546): the window drops its fades.</summary>
    public bool ReduceMotion
    {
        get => _reduceMotion;
        set => this.RaiseAndSetIfChanged(ref _reduceMotion, value);
    }

    /// <summary>Preferences ▸ Translucent sidebar (#2545). The view asks the system for the effect.</summary>
    public bool TranslucentSidebar
    {
        get => _translucentSidebar;
        set => this.RaiseAndSetIfChanged(ref _translucentSidebar, value);
    }

    /// <summary>
    /// Every open document (#1553), in opening order, this one marked current.
    /// Empty for a view model with no workspace.
    /// </summary>
    internal IReadOnlyList<OpenDocumentEntry> OpenDocuments =>
        SessionHost?.OpenDocuments ?? Array.Empty<OpenDocumentEntry>();

    /// <summary>Window ▸ &lt;document&gt;: bring that document's window forward.</summary>
    internal ReactiveCommand<OpenDocumentEntry, Unit> ActivateOpenDocumentCommand { get; }

    /// <summary>
    /// True when this window has more than one tab, so Window ▸ Show Next/
    /// Previous Tab does something (#1598). False for a view model with no
    /// session host, which is every plain unit test.
    /// </summary>
    internal bool CanSwitchTabs => SessionHost?.CanSwitchTabs == true;

    /// <summary>
    /// Window ▸ Show Next Tab (+1) / Show Previous Tab (-1) (#1598): the
    /// in-app document tabs of THIS window.
    /// </summary>
    /// <remarks>
    /// This exists on the view model because on macOS the only thing that can
    /// receive Control-Tab is the native menu, which is built from a view model
    /// (<c>MacNativeMenuBuilder</c>). AppKit consumes Control-Tab as a
    /// key-view/key-equivalent keystroke before Avalonia's tunnelling KeyDown
    /// handler ever sees it.
    /// </remarks>
    internal void SwitchTab(int step) => SessionHost?.SwitchTab(step);

    /// <summary>Window ▸ Move Tab to New Window (#1554).</summary>
    internal ReactiveCommand<Unit, Unit> MoveToNewWindowCommand { get; }

    /// <summary>
    /// The tab strip's "+" (#1628) and File ▸ Open in New Tab (#2457): open another document into THIS window's
    /// tabs, whatever the open-mode preference says. The preference decides
    /// where File ▸ Open lands; this command has already told the user where
    /// this one lands, and doing anything else would make the
    /// affordance a lie.
    /// </summary>
    internal ReactiveCommand<Unit, Unit> OpenInNewTabCommand { get; }

    /// <summary>Window ▸ Merge All Windows (#1554).</summary>
    internal ReactiveCommand<Unit, Unit> MergeAllWindowsCommand { get; }

    /// <summary>
    /// The in-window Window menu (Windows and Linux; macOS builds its native
    /// menu from <see cref="OpenDocuments"/>). Built fresh on every read, like
    /// the recent-files menu. Plain records the view templates (#2150).
    /// </summary>
    public ObservableCollection<MenuEntry> OpenDocumentMenuItems
    {
        get
        {
            var items = new ObservableCollection<MenuEntry>();
            var documents = OpenDocuments;
            if (documents.Count == 0)
            {
                items.Add(new MenuEntry(Strings.NoOpenDocuments) { IsEnabled = false });
                return items;
            }

            items.Add(new MenuEntry(Strings.MoveTabToNewWindow)
            {
                Command = MoveToNewWindowCommand,
                IsEnabled = SessionHost?.CanMoveToNewWindow == true,
            });
            items.Add(new MenuEntry(Strings.MergeAllWindows)
            {
                Command = MergeAllWindowsCommand,
                IsEnabled = SessionHost?.CanMergeAllWindows == true,
            });
            items.Add(MenuEntry.Separator);

            foreach (var document in documents)
            {
                items.Add(new MenuEntry(OpenDocumentMenuHeader(document))
                {
                    Command = ActivateOpenDocumentCommand,
                    CommandParameter = document,
                    IsRadio = true,
                    IsChecked = document.IsCurrent,
                    ToolTip = document.FilePath,
                    AccessibleName = OpenDocumentAccessibleName(document),
                });
            }

            return items;
        }
    }

    /// <summary>The menu label: the file name, with a marker for unsaved edits.</summary>
    internal static string OpenDocumentMenuHeader(OpenDocumentEntry document) =>
        document.HasUnsavedChanges ? $"{document.Title} \u2022" : document.Title;

    /// <summary>What a screen reader says for a Window menu entry.</summary>
    internal static string OpenDocumentAccessibleName(OpenDocumentEntry document) =>
        document.HasUnsavedChanges ? UiText.Format(Strings.UnsavedChanges3, document.Title) : document.Title;

    /// <summary>
    /// The workspace's list of documents, or a name or unsaved state in it,
    /// changed. Raises only when what the menu shows actually differs, because
    /// the workspace forwards every status-bar change (a link hover included).
    /// </summary>
    internal void NotifyOpenDocumentsChanged()
    {
        var signature = string.Join('\n', OpenDocuments.Select(d =>
            $"{d.Title}|{d.FilePath}|{d.IsCurrent}|{d.HasUnsavedChanges}"))
            + $"|{SessionHost?.CanMoveToNewWindow}|{SessionHost?.CanMergeAllWindows}";
        if (signature == _openDocumentsSignature)
            return;
        _openDocumentsSignature = signature;
        this.RaisePropertyChanged(nameof(OpenDocuments));
        this.RaisePropertyChanged(nameof(OpenDocumentMenuItems));
    }

    /// <summary>Apply the persisted open mode; an unknown value keeps the default.</summary>
    internal void ApplyDocumentOpenModePreference(string? mode)
    {
        if (Enum.TryParse<DocumentOpenMode>(mode, out var parsed) && Enum.IsDefined(parsed))
            DocumentOpenMode = parsed;
    }

    internal void ApplyAppearancePreference(string? mode)
    {
        if (Enum.TryParse<AppearanceMode>(mode, out var parsed) && Enum.IsDefined(parsed))
            Appearance = parsed;
    }

    /// <summary>
    /// Keep HasRecentFiles and RecentFileMenuItems current when the collection
    /// changes from anywhere. With one shared recent-files list per application,
    /// the session that adds a file is not necessarily the one whose menu is open.
    /// </summary>
    internal void Initialize() => ObserveRecentFiles(_recentFilesList.Files);

    /// <summary>Stop watching the shared recent-files list.</summary>
    internal void Release() => ObserveRecentFiles(null);

    private void ObserveRecentFiles(ObservableCollection<string>? collection)
    {
        if (ReferenceEquals(collection, _observedRecentFiles))
            return;

        if (_observedRecentFiles != null && _recentFilesChangedHandler != null)
            _observedRecentFiles.CollectionChanged -= _recentFilesChangedHandler;

        _observedRecentFiles = collection;
        if (collection == null)
            return;

        _recentFilesChangedHandler ??= (_, _) => _host.RaiseRecentFileBindings();
        collection.CollectionChanged += _recentFilesChangedHandler;
    }
}
