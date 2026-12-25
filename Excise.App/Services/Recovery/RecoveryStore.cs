using Excise.Core.IO;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Excise.App.Services.Recovery;

/// <summary>Work a crash left behind, as the "Unsaved work" list offers it (#2664).</summary>
internal sealed record UnsavedWork(string CopyPath, RecoveryHeader Header)
{
    public string Name => Path.GetFileName(Header.Path);

    /// <summary>Why it cannot be put back, or null when it can.</summary>
    internal string? Problem()
    {
        if (Header.IsWholeDocument)
            return null;
        try
        {
            if (!File.Exists(Header.Path))
                return "The original file is gone or has moved.";
            var now = OnDiskFileState.Capture(Header.Path);
            // Copying or restoring a file can round its time by less than a millisecond.
            return now.Length == Header.Length
                && (now.LastWriteTimeUtc - Header.LastWriteTimeUtc).Duration() < TimeSpan.FromMilliseconds(1)
                ? null
                : "The original file has changed since.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "The original file can't be read.";
        }
    }
}

/// <summary>
/// The folder with the unsaved work of every open document (#2664): one file per document, which only this
/// account can open. A copy that is still there when the Excise that wrote it is not was left by a crash.
/// </summary>
/// <remarks>
/// Each running Excise holds a lock file open for as long as it runs, and its copies carry its name, so
/// another one neither offers nor deletes them. The system lets go of the lock however the process ends.
/// </remarks>
internal sealed class RecoveryStore(ILogger<RecoveryStore> logger) : IDisposable
{
    /// <summary>How long unanswered work is kept.</summary>
    internal static readonly TimeSpan KeptFor = TimeSpan.FromDays(14);

    private const string CopyExtension = ".recovery";
    private const string LockExtension = ".lock";
    private readonly object _gate = new();
    private readonly string _process = Guid.NewGuid().ToString("N");
    private FileStream? _lock;

    private static string Folder => AppPaths.RecoveryDir;

    /// <summary>The path for a copy of one document of this process. Nothing is created.</summary>
    internal string NewCopyPath() => CopyPathFor(Guid.NewGuid().ToString("N"));

    private string CopyPathFor(string document) => Path.Combine(Folder, $"{_process}-{document}{CopyExtension}");

    /// <summary>Write a whole new copy. The old one stays until the new one is complete.</summary>
    internal void Write(string copyPath, Action<Stream> write)
    {
        HoldLock();
        AtomicFileReplace.Write(copyPath, stream =>
        {
            if (!OperatingSystem.IsWindows() && stream is FileStream file)
                File.SetUnixFileMode(file.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            write(stream);
        });
    }

    /// <summary>Whether the copy is gone.</summary>
    internal bool Delete(string copyPath) => Try(() => File.Delete(copyPath), "delete a recovery copy");

    /// <summary>Delete every copy there is: the switch in Preferences was turned off.</summary>
    internal void DeleteAll()
    {
        foreach (var path in Files().Where(p => !p.EndsWith(LockExtension, StringComparison.Ordinal)))
            Delete(path);
    }

    /// <summary>
    /// What earlier runs left behind, the latest first. Also removes what is too old, and what a process
    /// that is gone did not finish writing.
    /// </summary>
    internal IReadOnlyList<UnsavedWork> FindLeftBehind(DateTime nowUtc)
    {
        var found = new List<UnsavedWork>();
        var running = new Dictionary<string, bool> { [_process] = true };
        foreach (var path in Files())
        {
            var process = Path.GetFileName(path).TrimStart('.').Split('-', '.')[0];
            if (!running.TryGetValue(process, out var isRunning))
                running[process] = isRunning = IsRunning(process);
            if (isRunning)
                continue;

            if (path.EndsWith(LockExtension, StringComparison.Ordinal))
            {
                // A new one may be about to be locked by the process that just made it.
                if (nowUtc - File.GetLastWriteTimeUtc(path) > TimeSpan.FromDays(1))
                    Delete(path);
                continue;
            }
            if (!path.EndsWith(CopyExtension, StringComparison.Ordinal))
            {
                Delete(path);
                continue;
            }

            var header = ReadHeader(path);
            if (nowUtc - (header?.KeptAtUtc ?? File.GetLastWriteTimeUtc(path)) > KeptFor)
                Delete(path);
            else if (header != null)
                found.Add(new UnsavedWork(path, header));
        }
        return found.OrderByDescending(w => w.Header.KeptAtUtc).ToList();
    }

    /// <summary>
    /// Make a copy left behind this process's own, so that no other Excise offers it. The recovered
    /// document goes on writing to it. Null when it is gone: something else took it.
    /// </summary>
    internal string? Claim(UnsavedWork work)
    {
        var mine = NewCopyPath();
        return Try(() =>
        {
            HoldLock();
            File.Move(work.CopyPath, mine);
        }, "take over a recovery copy") ? mine : null;
    }

    /// <summary>Undo <see cref="Claim"/>: the work was not put back, so it is offered again.</summary>
    internal void Release(string claimedPath, UnsavedWork work) =>
        Try(() => File.Move(claimedPath, work.CopyPath), "give back a recovery copy");

    private RecoveryHeader? ReadHeader(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return RecoveryFile.ReadHeader(stream);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            logger.LogWarning(ex, "A recovery copy cannot be read");
            return null;
        }
    }

    private void HoldLock()
    {
        lock (_gate)
        {
            CreateFolder();
            _lock ??= new FileStream(
                LockPath(_process), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
    }

    private static string LockPath(string process) => Path.Combine(Folder, process + LockExtension);

    private static bool IsRunning(string process)
    {
        try
        {
            using var taken = new FileStream(LockPath(process), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private List<string> Files() => Directory.Exists(Folder)
        ? Try(() => Directory.EnumerateFiles(Folder).ToList(), out var files, "read the recovery folder") ? files! : []
        : [];

    private static void CreateFolder()
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(Folder);
            return;
        }
        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Directory.CreateDirectory(Folder, ownerOnly);
        // Also when it was there already, or the process's umask changed the mode.
        File.SetUnixFileMode(Folder, ownerOnly);
    }

    private bool Try(Action action, string what) => Try(() => { action(); return true; }, out _, what);

    private bool Try<T>(Func<T> action, out T? result, string what)
    {
        try
        {
            result = action();
            return true;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            logger.LogWarning(ex, "Could not {What}", what);
            result = default;
            return false;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _lock?.Dispose();
            _lock = null;
        }
    }
}
