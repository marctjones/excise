using Avalonia.Threading;
using Excise.Core.Document;
using Microsoft.Extensions.Logging;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Excise.App.Services.Recovery;

/// <summary>The open document, for <see cref="DocumentRecovery"/> to keep a copy of its unsaved work.</summary>
internal interface IRecoverySource
{
    /// <summary>Whether there is anything a crash would lose, text still being typed included.</summary>
    bool HasUnsavedWork { get; }

    /// <summary>What a crash would lose now, or null while the document must not be read. Runs on the UI thread.</summary>
    RecoverySnapshot? TakeSnapshot();
}

/// <param name="WholeDocument">The document, when the file on disk does not hold what the changes were made to.</param>
/// <param name="Key">For a document with a password.</param>
internal sealed record RecoverySnapshot(
    RecoveryHeader Header, RecoveryState State, DocumentChanges Changes, PdfDocument? WholeDocument, RecoveryKey? Key);

/// <summary>
/// Keeps one open document's unsaved work on disk against a crash (#2664): written a few seconds after
/// the last edit, and gone as soon as nothing is unsaved.
/// </summary>
internal sealed class DocumentRecovery(RecoveryStore store, IRecoverySource source, ILogger logger) : IDisposable
{
    /// <summary>How long after the last edit the copy is written.</summary>
    internal static readonly TimeSpan Pause = TimeSpan.FromSeconds(3);

    /// <summary>How long edits that keep coming can go without a copy.</summary>
    internal static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(30);

    private readonly object _file = new();
    private DispatcherTimer? _timer;
    private string? _copyPath;

    /// <summary>This document's copy, or null when none was needed.</summary>
    internal string? CopyPath => _copyPath;

    private DateTime? _firstEdit;
    private DateTime _lastEdit;
    private CancellationTokenSource _stop = new();
    private bool _isEnabled = true;

    /// <summary>The time, for tests to move on.</summary>
    internal Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;

    /// <summary>The copy being written, or the last one.</summary>
    internal Task Writing { get; private set; } = Task.CompletedTask;

    /// <summary>The switch in Preferences. Off deletes this document's copy; the store deletes the rest.</summary>
    internal bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value)
                return;
            _isEnabled = value;
            if (value)
                Changed();
            else
                Discard();
        }
    }

    /// <summary>The document's unsaved changes are other ones now.</summary>
    internal void Changed()
    {
        if (!source.HasUnsavedWork)
            Discard();
        else
            NoteEdit();
    }

    /// <summary>Something was typed. Runs on every key press, so it only notes the time.</summary>
    internal void NoteEdit()
    {
        if (!_isEnabled)
            return;
        _lastEdit = Now();
        _firstEdit ??= _lastEdit;
        _timer ??= CreateTimer();
        if (!_timer.IsEnabled)
            _timer.Start();
    }

    private DispatcherTimer CreateTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Tick();
        return timer;
    }

    /// <summary>Write the last edits now: the app leaves the screen, and the system may end it.</summary>
    internal void KeepNow()
    {
        if (_firstEdit == null)
            return;
        _firstEdit = DateTime.MinValue;
        Tick(); // while an earlier copy is being written, the timer does it
    }

    internal void Tick()
    {
        if (_firstEdit is not { } first)
        {
            _timer?.Stop();
            return;
        }
        var now = Now();
        if ((now - _lastEdit < Pause && now - first < LongestWait) || !Writing.IsCompleted)
            return;
        if (!source.HasUnsavedWork)
        {
            Discard();
            return;
        }

        try
        {
            if (source.TakeSnapshot() is not { } snapshot)
                return;
            _firstEdit = null;
            var path = _copyPath ??= store.NewCopyPath();
            var stop = _stop.Token;
            Writing = Task.Run(() => Write(path, snapshot, stop), CancellationToken.None);
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            // Keeping a copy must never get in the way of the work itself. The next edit tries again.
            _firstEdit = null;
            logger.LogWarning(ex, "Could not read the unsaved work for a recovery copy");
        }
    }

    private void Write(string path, RecoverySnapshot snapshot, CancellationToken stop)
    {
        try
        {
            _ = snapshot.Key?.Value; // slow the first time, so before the lock
            lock (_file)
            {
                if (stop.IsCancellationRequested)
                    return;
                store.Write(path, stream => RecoveryFile.Write(
                    stream, snapshot.Header, snapshot.State, snapshot.Changes, snapshot.WholeDocument, snapshot.Key, stop));
            }
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            if (!stop.IsCancellationRequested)
                logger.LogWarning(ex, "Could not write a recovery copy");
        }
    }

    /// <summary>Nothing is unsaved any more: saved, undone, or given up.</summary>
    internal void Discard()
    {
        _firstEdit = null;
        _timer?.Stop();
        if (_copyPath is not { } path)
            return;
        _copyPath = null;
        _stop.Cancel();
        _stop.Dispose();
        _stop = new CancellationTokenSource();
        // A copy still being written stops at its next chunk; without the wait it could appear afterwards.
        lock (_file)
            store.Delete(path);
    }

    /// <summary>
    /// The document now holds the work in <paramref name="copyPath"/>, which becomes its own copy. Call it
    /// when all of the work is back: until then the counts can say that nothing is unsaved.
    /// </summary>
    internal void Adopt(string copyPath)
    {
        Discard();
        _copyPath = copyPath;
        Changed();
    }

    /// <summary>The window is gone, and its document with it.</summary>
    public void Dispose()
    {
        _isEnabled = false;
        Discard();
        _stop.Dispose();
    }
}
