using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Windows.Input;
using Excise.App.Services;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The files opened lately, for File ▸ Recent Files and the start screen, and whether that screen shows.
/// The list is one for the whole app, so it also changes when another window opens a file.
/// </summary>
internal sealed class RecentFilesViewModel : ViewModelBase, IDisposable
{
    private readonly RecentFilesList _list;
    private readonly OpenDocument _document;
    private readonly Func<ICommand> _load;
    private bool _isStartScreenAllowed;

    /// <param name="load">Opens the path it is given.</param>
    internal RecentFilesViewModel(RecentFilesList list, OpenDocument document, Func<ICommand> load)
    {
        _list = list;
        _document = document;
        _load = load;
        list.Files.CollectionChanged += OnFilesChanged;
        document.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(OpenDocument.IsLoaded) or nameof(OpenDocument.Name) or nameof(OpenDocument.Pdf))
                this.RaisePropertyChanged(nameof(IsStartScreenVisible));
        };
    }

    /// <summary>Stop watching the shared list.</summary>
    public void Dispose() => _list.Files.CollectionChanged -= OnFilesChanged;

    private void OnFilesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        this.RaisePropertyChanged(nameof(HasFiles));
        this.RaisePropertyChanged(nameof(MenuItems));
        this.RaisePropertyChanged(nameof(StartScreenFiles));
    }

    /// <summary>The app's one recent-files list (#1551), shared by every window.</summary>
    public ObservableCollection<string> Files => _list.Files;

    public bool HasFiles => Files.Count > 0;

    /// <summary>
    /// File ▸ Recent Files: one entry per recent file (its name, the full path as the tooltip), or a
    /// disabled placeholder. Plain records the view templates (#2150); built fresh on every read.
    /// </summary>
    public ObservableCollection<MenuEntry> MenuItems
    {
        get
        {
            var items = new ObservableCollection<MenuEntry>();

            if (Files.Count == 0)
            {
                // Show placeholder when no recent files
                items.Add(new MenuEntry(Strings.NoRecentFiles) { IsEnabled = false });
                return items;
            }

            var files = Files.ToList();
            var labels = RecentFilesList.MenuLabels(files);
            for (var i = 0; i < files.Count; i++)
            {
                var filePath = files[i];
                items.Add(new MenuEntry(labels[i])
                {
                    Command = _load(),
                    CommandParameter = filePath,
                    ToolTip = filePath, // the full path
                });
            }
            return items;
        }
    }

    /// <summary>
    /// No document is open and none is on its way (#2547). False until the window allows it, so
    /// launching with a PDF never spends time building a screen the page would replace.
    /// </summary>
    public bool IsStartScreenVisible =>
        _isStartScreenAllowed && !_document.IsLoaded && string.IsNullOrEmpty(_document.WorkingPath);

    internal void AllowStartScreen()
    {
        _isStartScreenAllowed = true;
        this.RaisePropertyChanged(nameof(IsStartScreenVisible));
    }

    /// <summary>
    /// The start screen's recent files (#2547): the newest few, so the list fits a small window.
    /// Names and folders only; a preview would open every file at launch.
    /// </summary>
    public IReadOnlyList<RecentDocument> StartScreenFiles =>
        Files.Take(6).Select(RecentDocument.FromPath).ToList();
}
