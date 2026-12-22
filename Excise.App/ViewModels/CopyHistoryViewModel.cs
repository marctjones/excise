using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive;
using System.Threading.Tasks;
using Excise.App.Models;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The sidebar's Copy History pane (#2540): the last texts copied from the open document, newest
/// first. It lives in memory only, is never written to disk, and is cleared when the document closes.
/// </summary>
internal sealed class CopyHistoryViewModel : ViewModelBase
{
    /// <summary>How many copies are kept; the oldest goes first.</summary>
    internal const int Capacity = 20;

    private CopyHistoryEntry? _selected;

    /// <param name="lifecycle">Clears the list when the document closes.</param>
    /// <param name="copyAgain">Puts an entry's text back on the clipboard.</param>
    public CopyHistoryViewModel(DocumentLifecycle lifecycle, Func<CopyHistoryEntry, Task> copyAgain)
    {
        lifecycle.Closing += (_, _) => Clear();
        CopyAgainCommand = ReactiveCommand.CreateFromTask(() => Selected is { } entry ? copyAgain(entry) : Task.CompletedTask);
        ClearCommand = ReactiveCommand.Create(Clear);
    }

    public ObservableCollection<CopyHistoryEntry> Entries { get; } = [];

    public bool HasEntries => Entries.Count > 0;

    public CopyHistoryEntry? Selected
    {
        get => _selected;
        set => this.RaiseAndSetIfChanged(ref _selected, value);
    }

    /// <summary>Copy the selected entry again.</summary>
    public ReactiveCommand<Unit, Unit> CopyAgainCommand { get; }

    public ReactiveCommand<Unit, Unit> ClearCommand { get; }

    /// <summary>Put a copy at the top. The same text from the same page moves up instead of being listed twice.</summary>
    internal void Record(string text, int pageNumber)
    {
        var entry = new CopyHistoryEntry(text, pageNumber, DateTime.Now);
        var earlier = Entries.FirstOrDefault(e => e.PageNumber == pageNumber && e.Text == text);
        var wasSelected = earlier is not null && ReferenceEquals(earlier, Selected);
        if (earlier is not null)
            Entries.Remove(earlier);
        Entries.Insert(0, entry);
        if (Entries.Count > Capacity)
            Entries.RemoveAt(Entries.Count - 1);
        if (wasSelected)
            Selected = entry;
        this.RaisePropertyChanged(nameof(HasEntries));
    }

    private void Clear()
    {
        Selected = null;
        Entries.Clear();
        this.RaisePropertyChanged(nameof(HasEntries));
    }
}
