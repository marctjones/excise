using Microsoft.Extensions.Logging;
using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace Excise.App.Services.Recovery;

/// <summary>One row of the "Unsaved work" list (#2664).</summary>
internal sealed record UnsavedWorkItem(UnsavedWork Work, string? Problem)
{
    public string Name => Work.Name;
    public bool CanRecover => Problem == null;

    /// <summary>When it was kept, or why it cannot be put back.</summary>
    public string Details => Problem == null
        ? UiText.Format(Strings.LastKept, KeptAt)
        : UiText.Format(Strings.LastKept2, Problem, KeptAt);

    public string RecoverName => UiText.Format(Strings.RecoverUnsavedWorkOn, Name);
    public string DeleteName => UiText.Format(Strings.DeleteUnsavedWorkOn, Name);

    private string KeptAt => Work.Header.KeptAtUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
}

/// <summary>
/// The work earlier runs left behind, shared by every window (#2664). Read once, after the first window
/// is drawn.
/// </summary>
internal sealed class UnsavedWorkList(RecoveryStore store, ILogger<UnsavedWorkList> logger)
{
    private Task? _reading;

    internal RecoveryStore Store => store;

    public ObservableCollection<UnsavedWorkItem> Items { get; } = [];

    /// <summary>Read the folder, off the UI thread; the first call does it. Call on the UI thread.</summary>
    internal Task ReadOnceAsync() => _reading ??= ReadAsync();

    internal async Task ReadAsync()
    {
        try
        {
            var found = await Task.Run(() => store.FindLeftBehind(DateTime.UtcNow)
                .Select(work => new UnsavedWorkItem(work, work.Problem())).ToList());
            Items.Clear();
            foreach (var item in found)
                Items.Add(item);
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            logger.LogWarning(ex, "Could not look for unsaved work");
        }
    }

    internal void Remove(UnsavedWork work)
    {
        if (Items.FirstOrDefault(i => i.Work == work) is { } item)
            Items.Remove(item);
    }

    /// <summary>Delete one copy; it leaves the list when it is gone.</summary>
    internal bool Delete(UnsavedWork work)
    {
        if (!store.Delete(work.CopyPath))
            return false;
        Remove(work);
        return true;
    }

    /// <summary>The switch in Preferences was turned off: every copy goes, of open documents too.</summary>
    internal void DeleteAll()
    {
        store.DeleteAll();
        Items.Clear();
    }
}
