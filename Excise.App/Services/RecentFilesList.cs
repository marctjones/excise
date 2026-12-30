using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Excise.App.Services.Host;
using Microsoft.Extensions.Logging;

namespace Excise.App.Services;

/// <summary>
/// The app's one recent-files list (#1551, #2381): every document window shows and updates the
/// same collection, and this class owns its rules. At most <see cref="MaxCount"/> entries, newest
/// first, no duplicates, and an entry whose file no longer exists is dropped when the list loads
/// (#25). <see cref="IRecentFilesStore"/> is the persistence mechanism underneath.
/// </summary>
/// <remarks>
/// A failure to read or write <c>recent.txt</c> is logged and never stops an open: the list is
/// a convenience, and the document the user asked for matters more.
/// </remarks>
internal sealed class RecentFilesList
{
    internal const int MaxCount = 10;

    private readonly IRecentFilesStore _store;
    private readonly ILogger _logger;

    public RecentFilesList(IRecentFilesStore store, ILogger<RecentFilesList> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _logger = logger;
        Load();
    }

    /// <summary>Newest first. Bound by every window's File ▸ Recent Files menu.</summary>
    public ObservableCollection<string> Files { get; } = new();

    /// <summary>
    /// The menu text for each path, in order (#2446): the file name, and where two entries share
    /// one, the folder that tells them apart after a dash, as macOS apps show them
    /// ("irs-w9.pdf — smoke"). The full folder path is the fallback when the folder names match too.
    /// </summary>
    public static string[] MenuLabels(IReadOnlyList<string> paths)
    {
        var names = paths.Select(Path.GetFileName).ToArray();
        var labels = new string[paths.Count];
        for (var i = 0; i < paths.Count; i++)
        {
            var name = names[i] ?? paths[i];
            var twins = Enumerable.Range(0, paths.Count)
                .Where(j => j != i && string.Equals(names[j], name, StringComparison.Ordinal))
                .ToList();
            if (twins.Count == 0)
            {
                labels[i] = name;
                continue;
            }

            var folder = Path.GetDirectoryName(paths[i]) ?? string.Empty;
            var folderName = Path.GetFileName(folder);
            var folderTwins = twins.Any(j =>
                string.Equals(Path.GetFileName(Path.GetDirectoryName(paths[j]) ?? string.Empty), folderName, StringComparison.Ordinal));
            labels[i] = $"{name} — {(folderTwins || string.IsNullOrEmpty(folderName) ? folder : folderName)}";
        }

        return labels;
    }

    /// <summary>Put <paramref name="filePath"/> first, and save.</summary>
    public void Add(string filePath)
    {
        Files.Remove(filePath);
        Files.Insert(0, filePath);
        while (Files.Count > MaxCount)
            Files.RemoveAt(Files.Count - 1);
        Save();
    }

    /// <summary>Drop <paramref name="filePath"/>, for example a file that was deleted (#25), and save.</summary>
    public void Remove(string filePath)
    {
        if (!Files.Remove(filePath))
            return;
        _logger.LogInformation("Removed from recent files: {FilePath}", filePath);
        Save();
    }

    private void Load()
    {
        try
        {
            foreach (var path in _store.Load().Take(MaxCount).Where(SingleView.OpenedCopies.CanReopen))
                Files.Add(path);
            _logger.LogInformation("Loaded {Count} recent files", Files.Count);
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Error loading recent files");
        }
    }

    private void Save()
    {
        try
        {
            _store.Save(Files);
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Error saving recent files");
        }
    }
}
