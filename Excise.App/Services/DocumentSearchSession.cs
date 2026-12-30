using Excise.App.Models;
using Excise.Authoring.Editing;
using Excise.Content.Text;
using Excise.Core.Document;

namespace Excise.App.Services;

/// <summary>
/// Owns the lifetime and source selection for the current window's document
/// search. A replacement request cancels and invalidates the previous request,
/// so stale worker progress and results cannot be published by the UI adapter.
/// </summary>
internal sealed class DocumentSearchSession : IDisposable
{
    private readonly PdfSearchService _searchService;
    private readonly object _gate = new();
    private CancellationTokenSource? _activeCancellation;
    private long _generation;
    private bool _disposed;

    public DocumentSearchSession(PdfSearchService searchService)
    {
        _searchService = searchService ?? throw new ArgumentNullException(nameof(searchService));
    }

    /// <param name="typedText">
    /// The boxes of text typed onto the pages and not saved: they are not in the document yet, so it is searched
    /// without them, and they beside it.
    /// </param>
    public DocumentSearchRequest Begin(
        DocumentSearchQuery query, IReadOnlyList<PdfTypewriterTextOperation>? typedText = null)
    {
        CancellationTokenSource? previousCancellation;
        CancellationTokenSource nextCancellation;
        long generation;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            previousCancellation = _activeCancellation;
            nextCancellation = new CancellationTokenSource();
            _activeCancellation = nextCancellation;
            generation = ++_generation;
        }

        CancelAndDispose(previousCancellation);
        return new DocumentSearchRequest(generation, query, nextCancellation.Token) { TypedText = typedText ?? [] };
    }

    public bool IsCurrent(DocumentSearchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_gate)
        {
            return !_disposed &&
                   _activeCancellation is { IsCancellationRequested: false } &&
                   _generation == request.Generation;
        }
    }

    public DocumentSearchResult Execute(
        DocumentSearchRequest request,
        DocumentTextIndex? textIndex,
        PdfDocument? document,
        string? filePath,
        IProgress<PdfSearchService.SearchProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ThrowIfStale(request);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        List<SearchMatch> matches;
        var coverage = new SearchCoverage();
        try
        {
            if (textIndex is not null)
            {
                matches = _searchService.Search(
                    textIndex,
                    request.Query.Text,
                    request.Query.Rules,
                    request.Query.UseRegex,
                    request.CancellationToken,
                    progress,
                    coverage);
            }
            else if (document is not null)
            {
                matches = _searchService.Search(
                    document,
                    request.Query.Text,
                    request.Query.Rules,
                    request.Query.UseRegex,
                    request.CancellationToken,
                    progress,
                    coverage);
            }
            else if (!string.IsNullOrEmpty(filePath))
            {
                matches = _searchService.Search(
                    filePath,
                    request.Query.Text,
                    request.Query.Rules,
                    request.Query.UseRegex,
                    progress);
            }
            else
            {
                return DocumentSearchResult.NoSource;
            }
            _searchService.AddTypedText(matches, request.TypedText, request.Query);
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            ThrowIfStale(request);
            return new DocumentSearchResult(true, [], stopwatch.ElapsedMilliseconds) { PatternTimedOut = true };
        }

        stopwatch.Stop();
        ThrowIfStale(request);
        return new DocumentSearchResult(true, matches, stopwatch.ElapsedMilliseconds, coverage);
    }

    public void Cancel() => Stop(markDisposed: false);

    public void Dispose() => Stop(markDisposed: true);

    private void ThrowIfStale(DocumentSearchRequest request)
    {
        request.CancellationToken.ThrowIfCancellationRequested();
        if (!IsCurrent(request))
            throw new OperationCanceledException(request.CancellationToken);
    }

    private void Stop(bool markDisposed)
    {
        CancellationTokenSource? cancellation;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = markDisposed;
            cancellation = _activeCancellation;
            _activeCancellation = null;
            _generation++;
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

/// <param name="Rules">The rules the text is matched by. A regular expression takes only the case rule.</param>
internal readonly record struct DocumentSearchQuery(
    string Text,
    bool UseRegex,
    MatchRules Rules);

internal sealed record DocumentSearchRequest(
    long Generation,
    DocumentSearchQuery Query,
    CancellationToken CancellationToken)
{
    /// <summary>Text typed onto the pages and not saved, as it was when the search was asked for.</summary>
    public IReadOnlyList<PdfTypewriterTextOperation> TypedText { get; init; } = [];
}

internal sealed record DocumentSearchResult(
    bool HasSource,
    IReadOnlyList<SearchMatch> Matches,
    long WorkerElapsedMilliseconds,
    SearchCoverage? Coverage = null)
{
    /// <summary>What the search could not look at.</summary>
    public SearchCoverage Coverage { get; } = Coverage ?? new SearchCoverage();

    /// <summary>The regular expression ran past its time limit, so the search stopped unfinished.</summary>
    public bool PatternTimedOut { get; init; }

    public static DocumentSearchResult NoSource { get; } = new(
        false,
        Array.Empty<SearchMatch>(),
        0);
}
