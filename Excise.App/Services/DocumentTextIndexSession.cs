using Excise.Core.Document;
using Microsoft.Extensions.Logging;

namespace Excise.App.Services;

/// <summary>
/// Owns the derived text index and background-build lifetime for the current
/// document. Replacing or closing a document cancels the previous build before
/// its document can be released.
/// </summary>
/// <remarks>
/// #2311: <see cref="Start"/> builds nothing. Most opens never search, and
/// indexing every page at open cost seconds of CPU and tens of megabytes on a
/// long document. The build starts when <see cref="RequestBuild"/> is called,
/// which the search bar does when it opens, so the index fills while the user
/// types; a search that runs first indexes the pages it reads. Once requested,
/// the request holds for that document: an edit or save that replaces the
/// index (<see cref="Start"/> again) builds the replacement at once.
/// <see cref="Cancel"/>, which runs before every open and close, clears it.
/// </remarks>
internal sealed class DocumentTextIndexSession : IDisposable
{
    private readonly ILogger<DocumentTextIndexSession> _logger;
    private readonly object _gate = new();
    private CancellationTokenSource? _buildCancellation;
    private DocumentTextIndex? _current;
    private IProgress<(int Done, int Total)>? _progress;
    private bool _buildRequested;
    private Task _buildCompletion = Task.CompletedTask;
    private bool _disposed;

    public DocumentTextIndexSession(ILogger<DocumentTextIndexSession> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Told about the build while it runs (#2384), so a replaced document's memory is
    /// reclaimed once its index build has let go of it. Optional.
    /// </summary>
    internal Excise.Avalonia.Controls.IDocumentWorkTracker? WorkTracker { get; set; }

    private PdfDocument? _currentDocument;

    public DocumentTextIndex? Current
    {
        get
        {
            lock (_gate) return _current;
        }
    }

    /// <summary>True once a build was requested for the current document.</summary>
    public bool BuildRequested
    {
        get
        {
            lock (_gate) return _buildRequested;
        }
    }

    internal Task BuildCompletion
    {
        get
        {
            lock (_gate) return _buildCompletion;
        }
    }

    public DocumentTextIndex Start(
        PdfDocument document,
        IProgress<(int Done, int Total)>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Replace(document, _ => new DocumentTextIndex(document, _logger), progress);
    }

    /// <summary>
    /// An edit changed <paramref name="document"/>, or replaced it: from now on there is a new index, and a build that was
    /// running starts again with it. The pages the edit left alone are not read again.
    /// </summary>
    public void Follow(PdfDocument document, ViewModels.DocumentChange change)
    {
        ArgumentNullException.ThrowIfNull(document);
        Replace(document, before => change is { KeepsOtherPages: true, Pages: { } pages } && before?.IsOf(document) == true
            ? new DocumentTextIndex(before, pages, _logger)
            : new DocumentTextIndex(document, _logger), progress: null, QuietTime);
    }

    /// <summary>
    /// How long after an edit its pages are read again, so that reading does not slow the page turn or the next edit
    /// that comes right after. A search reads what it needs sooner.
    /// </summary>
    private static readonly TimeSpan QuietTime = TimeSpan.FromMilliseconds(500);

    private DocumentTextIndex Replace(
        PdfDocument document, Func<DocumentTextIndex?, DocumentTextIndex> make,
        IProgress<(int Done, int Total)>? progress, TimeSpan delay = default)
    {
        DocumentTextIndex nextIndex;
        CancellationTokenSource? previousCancellation;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            nextIndex = make(_current);
            previousCancellation = _buildCancellation;
            _buildCancellation = null;
            _buildCompletion = Task.CompletedTask;
            _current = nextIndex;
            _currentDocument = document;
            _progress = progress;
            if (_buildRequested && !nextIndex.IsReady)
                StartBuildLocked(delay);
        }

        CancelAndDispose(previousCancellation);
        AppMetrics.TrackTextIndex(nextIndex);
        return nextIndex;
    }

    /// <summary>
    /// Builds the current document's index in the background, if it is not
    /// built or building already. Idempotent.
    /// </summary>
    public void RequestBuild()
    {
        lock (_gate)
        {
            if (_disposed || _current is null) return;
            _buildRequested = true;
            if (_buildCancellation is null && !_current.IsReady)
                StartBuildLocked();
        }
    }

    public void Cancel() => Stop(markDisposed: false);

    public void Dispose() => Stop(markDisposed: true);

    private void StartBuildLocked(TimeSpan delay = default)
    {
#pragma warning disable CA2000 // #2363: owned by _buildCancellation from here; the next Start or Stop disposes it
        var cancellation = new CancellationTokenSource();
#pragma warning restore CA2000
        _buildCancellation = cancellation;
        // #2384: the build keeps the document reachable until it ends.
        var work = _currentDocument is { } document ? WorkTracker?.BeginWork(document) : null;
        _buildCompletion = BuildInBackgroundAsync(_current!, _progress, work, delay, cancellation.Token);
    }

    private static async Task BuildInBackgroundAsync(
        DocumentTextIndex index,
        IProgress<(int Done, int Total)>? progress,
        IDisposable? work,
        TimeSpan delay,
        CancellationToken cancellationToken)
    {
        using var _ = work;
        try
        {
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            await index.BuildAsync(progress, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected whenever another document replaces the current one.
        }
    }

    private void Stop(bool markDisposed)
    {
        CancellationTokenSource? cancellation;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = markDisposed;
            cancellation = _buildCancellation;
            _buildCancellation = null;
            _current = null;
            _currentDocument = null;
            _progress = null;
            _buildRequested = false;
        }
        CancelAndDispose(cancellation);
    }

    private static void CancelAndDispose(CancellationTokenSource? cancellation)
    {
        if (cancellation is null) return;
        cancellation.Cancel();
        cancellation.Dispose();
    }
}
