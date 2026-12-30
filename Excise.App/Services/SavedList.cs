using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Excise.Objects.IO;
using Microsoft.Extensions.Logging;

namespace Excise.App.Services;

/// <summary>A small file with text of our own, such as the settings or a list, read whole (#2913).</summary>
internal static class SavedFile
{
    /// <summary>
    /// What the file holds; null when there is none, or when it is damaged. A damaged one is set aside first,
    /// so that the next save does not write over it. Throws when the file is there but cannot be read or set
    /// aside: then nothing may be saved in its place.
    /// </summary>
    /// <param name="parse">Throws on damaged text. It must not touch any file.</param>
    /// <param name="whenDamaged">What to use instead of null after a damaged file was set aside.</param>
    internal static T? Read<T>(string path, Func<string, T> parse, string what, ILogger? logger, Func<T>? whenDamaged = null)
        where T : class
    {
        if (!File.Exists(path))
            return null;
        var text = File.ReadAllText(path);
        try
        {
            return parse(text);
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            logger?.LogWarning(ex, "The file with {What} is damaged; keeping it aside and starting a new one", what);
            File.Move(path, path + ".damaged", overwrite: true);
        }
        return whenDamaged?.Invoke();
    }
}

/// <summary>
/// A list the user made, in a JSON file of its own (#2913). Read when needed, never at launch, and changed
/// under a lock. Failures are logged and reported as false or an empty list.
/// </summary>
/// <param name="what">What the list holds, for the log: "the bookmarks".</param>
/// <param name="items">The list in the file.</param>
/// <param name="remake">The list to start with after a damaged file was set aside; null for an empty one.</param>
internal sealed class SavedList<TFile, TItem>(
    string what, Func<string> path, JsonTypeInfo<TFile> type, Func<TFile, List<TItem>?> items,
    ILogger logger, Func<List<TItem>>? remake = null)
    where TFile : class, new()
{
    // One for each kind of list, because every store of a kind writes the same file.
    private static readonly object Lock = new();

    internal IReadOnlyList<TItem> Read()
    {
        lock (Lock)
            return Try(() => items(ReadFile())!, "read") ?? [];
    }

    /// <summary>Change the list as it is on disk now, and save it. False when that failed; the file is then as it was.</summary>
    /// <param name="change">Returns false when there is nothing to save.</param>
    internal bool Change(Func<List<TItem>, bool> change)
    {
        lock (Lock)
        {
            return Try<object>(() =>
            {
                var file = ReadFile();
                if (change(items(file)!))
                    AtomicFileReplace.Write(path(), stream => JsonSerializer.Serialize(stream, file, type));
                return file;
            }, "save") != null;
        }
    }

    /// <inheritdoc cref="Change(Func{List{TItem}, bool})"/>
    internal bool Change(Action<List<TItem>> change) => Change(list =>
    {
        change(list);
        return true;
    });

    private TFile ReadFile() => SavedFile.Read(path(), Parse, what, logger, Remake) ?? new TFile();

    private TFile Parse(string text) =>
        JsonSerializer.Deserialize(text, type) is { } file && items(file) != null
            ? file
            : throw new JsonException("The file has no list.");

    private TFile Remake()
    {
        var file = new TFile();
        if (remake != null)
            items(file)!.AddRange(remake());
        return file;
    }

    private T? Try<T>(Func<T> action, string verb) where T : class
    {
        try
        {
            return action();
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            logger.LogWarning(ex, "Could not {Verb} {What}", verb, what);
            return null;
        }
    }
}
