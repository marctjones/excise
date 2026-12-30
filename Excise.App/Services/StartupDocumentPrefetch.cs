using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Excise.Core.Document;

namespace Excise.App.Services;

/// <summary>
/// #2520: opens the first PDF named on the command line on a pool thread from
/// <c>Main</c>, while Avalonia sets up the platform and builds the window (~190 ms
/// on a Mac), so the document is parsed when the window first lays out instead of
/// after it. <see cref="PdfDocumentService.LoadDocument"/> takes the result for the
/// same path and no password; any failure here (a password, a damaged file) is
/// dropped and that open runs as it always has, so the user sees the same outcome.
/// One document, taken once; an untaken one is disposed after a minute.
/// </summary>
internal static class StartupDocumentPrefetch
{
    private static readonly TimeSpan Unclaimed = TimeSpan.FromMinutes(1);
    private static Pending? _pending;

    private sealed record Pending(string FullPath, Task<PdfDocument> Open);

    internal static void Start(string path)
    {
        if (OpenedImage.IsNeededFor(path) || Excise.Interchange.FormsDataFile.IsDataFileName(path))
            return; // #2380: converted first; and a data file is not a PDF
        var fullPath = Path.GetFullPath(path);
        var open = Task.Run(() =>
        {
            var document = PdfDocumentService.OpenCurrent(fullPath, userPassword: null);
            try
            {
                // The page tree too: the open reads the page count next (#2521).
                _ = document.PageCount;
            }
            catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
            {
                // The open reads it again and reports what it finds.
            }

            return document;
        });
        if (Interlocked.CompareExchange(ref _pending, new Pending(fullPath, open), null) != null)
        {
            _ = open.ContinueWith(DisposeResult, TaskScheduler.Default);
            return;
        }

        _ = Task.Delay(Unclaimed).ContinueWith(_ => Discard(), TaskScheduler.Default);
    }

    /// <summary>
    /// The prefetched document for <paramref name="path"/>, waiting for its open
    /// to finish; null when none was started for that path or the open failed.
    /// </summary>
    internal static PdfDocument? TryTake(string path)
    {
        var pending = Volatile.Read(ref _pending);
        if (pending == null || !string.Equals(pending.FullPath, Path.GetFullPath(path), StringComparison.Ordinal)
            || Interlocked.CompareExchange(ref _pending, null, pending) != pending)
            return null;

        try
        {
            return pending.Open.GetAwaiter().GetResult();
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }

    /// <summary>Drop an untaken prefetch and close its file.</summary>
    internal static void Discard()
    {
        if (Interlocked.Exchange(ref _pending, null) is { } pending)
            _ = pending.Open.ContinueWith(DisposeResult, TaskScheduler.Default);
    }

    private static void DisposeResult(Task<PdfDocument> open)
    {
        if (open.IsCompletedSuccessfully)
            open.Result.Dispose();
    }
}
