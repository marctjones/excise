using Excise.Core.Primitives;
using Microsoft.Extensions.Logging;
using Excise.App.Services.Host;
using Excise.App.Models;
using Excise.Core.Document;
using Excise.App.Services;
using ReactiveUI;
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Reactive;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// Document search: the query, its options, the debounce, the results and their per-page
/// index, and next/previous navigation. Split out of <c>MainWindowViewModel</c> (#2150); the
/// main view-model keeps forwarding members with the same names, so bindings are unchanged.
/// Everything the search needs from the open document comes through <see cref="IDocumentSearchHost"/>.
/// </summary>
internal sealed class DocumentSearchViewModel : ViewModelBase
{
    private readonly DocumentSearchSession _searchSession;
    private readonly ILogger _logger;
    private readonly IUiThread _uiThread;
    private readonly IDocumentSearchHost _host;

    public DocumentSearchViewModel(
        DocumentSearchSession searchSession,
        ILogger logger,
        IDocumentSearchHost host,
        IUiThread? uiThread = null)
    {
        _uiThread = uiThread ?? AvaloniaUiThread.Instance;
        _searchSession = searchSession;
        _logger = logger;
        _host = host;
        InitializeSearchCommands();
    }

    /// <summary>Cancels any pending or in-flight search without touching the results.</summary>
    internal void Cancel() => _searchSession.Cancel();

    private string _searchText = string.Empty;
    private bool _searchCaseSensitive;
    private bool _searchWholeWords;
    private bool _searchUseRegex;
    // A hyphen and a space in the term match each other: the same default as
    // term redaction (RedactionOptions.MatchHyphenAsSpace), so search shows what
    // redaction removes. Not persisted, like the other search toggles.
    private bool _searchHyphenAsSpace = true;
    private bool _searchMatchClosedCompounds;
    // Accents ignored: the same default as term redaction
    // (RedactionOptions.IgnoreAccents). Not persisted, like the other toggles.
    private bool _searchIgnoreAccents = true;
    // #2067: English word forms (geese for goose). Off by default, as term redaction's.
    private bool _searchMatchWordForms;
    private int _currentSearchMatchIndex = -1;
    private ObservableCollection<SearchMatch> _searchMatches = new();
    private bool _isSearchVisible;

    // Debounce incremental ("search-as-you-type") queries. Pre-fix every
    // keystroke kicked off a fresh search that
    // re-opened and re-parsed the PDF; on a 455-page book each one took
    // ~30 s, so by the time the user finished typing they had a queue of
    // overlapping searches and the foreground felt unresponsive.
    // Pause-after-typing window before kicking a search. 300 ms felt
    // sluggish; 150 ms is short enough to feel "live" but still cancels
    // intermediate keystrokes when typing a multi-letter word at speed.
    private const int SearchDebounceMs = 150;
    private bool _isSearching;
    // The matches are for the text and options as they are now: false from any change until
    // the search it starts has published.
    private bool _matchesAreCurrent;
    private bool _patternTimedOut;
    private string _searchProgressText = string.Empty;

    internal long LastSearchWorkerElapsedMs { get; private set; }
    internal long LastSearchUiQueueElapsedMs { get; private set; }
    internal long LastSearchUiPublishElapsedMs { get; private set; }
    internal long LastSearchTotalElapsedMs { get; private set; }

    /// <summary>True while a search is in flight. Drives the inline spinner.</summary>
    public bool IsSearching
    {
        get => _isSearching;
        private set => this.RaiseAndSetIfChanged(ref _isSearching, value);
    }

    /// <summary>
    /// "Searching page 47 of 455 — 12 matches so far" while a search is
    /// running, empty otherwise. Drives the inline progress text in the
    /// search bar.
    /// </summary>
    public string SearchProgressText
    {
        get => _searchProgressText;
        private set => this.RaiseAndSetIfChanged(ref _searchProgressText, value);
    }

    // Search Properties
    public string SearchText
    {
        get => _searchText;
        set
        {
            this.RaiseAndSetIfChanged(ref _searchText, value);
            ScheduleSearchDebounced();
        }
    }

    public bool SearchCaseSensitive
    {
        get => _searchCaseSensitive;
        set
        {
            this.RaiseAndSetIfChanged(ref _searchCaseSensitive, value);
            OnSearchOptionChanged();
        }
    }

    public bool SearchWholeWords
    {
        get => _searchWholeWords;
        set
        {
            this.RaiseAndSetIfChanged(ref _searchWholeWords, value);
            OnSearchOptionChanged();
        }
    }

    public bool SearchUseRegex
    {
        get => _searchUseRegex;
        set
        {
            this.RaiseAndSetIfChanged(ref _searchUseRegex, value);
            OnSearchOptionChanged();
        }
    }

    /// <summary>
    /// "open source" also finds open-source, open–source, open—source and a
    /// hyphenated line wrap, and the reverse. Default on. Not applied to a regex.
    /// </summary>
    public bool SearchHyphenAsSpace
    {
        get => _searchHyphenAsSpace;
        set
        {
            this.RaiseAndSetIfChanged(ref _searchHyphenAsSpace, value);
            OnSearchOptionChanged();
        }
    }

    /// <summary>
    /// "open source" also finds "opensource". Default off: it can match across a
    /// word boundary ("pen nest" in "pennest"). Not applied to a regex.
    /// </summary>
    public bool SearchMatchClosedCompounds
    {
        get => _searchMatchClosedCompounds;
        set
        {
            this.RaiseAndSetIfChanged(ref _searchMatchClosedCompounds, value);
            OnSearchOptionChanged();
        }
    }

    /// <summary>
    /// "cafe" also finds "café" and "café" finds "cafe": the accents of Latin,
    /// Greek and Cyrillic letters are ignored in the term and the text. Default
    /// on, as term redaction's. Not applied to a regex.
    /// </summary>
    public bool SearchIgnoreAccents
    {
        get => _searchIgnoreAccents;
        set
        {
            this.RaiseAndSetIfChanged(ref _searchIgnoreAccents, value);
            OnSearchOptionChanged();
        }
    }

    /// <summary>
    /// "goose" also finds "geese", "burn" finds "burnt" and "burning", "went" finds "go"
    /// (#2067). English only; a one-word term only. Default off, as term redaction's
    /// (<c>RedactionOptions.MatchWordForms</c>). Not applied to a regex.
    /// </summary>
    public bool SearchMatchWordForms
    {
        get => _searchMatchWordForms;
        set
        {
            this.RaiseAndSetIfChanged(ref _searchMatchWordForms, value);
            OnSearchOptionChanged();
        }
    }

    /// <summary>The options button's label (#2460): "Options", or how many differ from their defaults.</summary>
    public string SearchOptionsText
    {
        get
        {
            // Hyphens match spaces and Ignore accents are on by default; the rest are off.
            bool[] changed =
            [
                _searchCaseSensitive, _searchWholeWords, _searchUseRegex, !_searchHyphenAsSpace,
                _searchMatchClosedCompounds, !_searchIgnoreAccents, _searchMatchWordForms,
            ];
            var count = changed.Count(c => c);
            return count == 0 ? "Options" : $"Options ({count} changed)";
        }
    }

    private void OnSearchOptionChanged()
    {
        this.RaisePropertyChanged(nameof(SearchOptionsText));
        ScheduleSearchDebounced();
    }

    /// <summary>
    /// Cancel any pending/in-flight search, then schedule a new one
    /// after a short debounce delay. If the user keeps typing, the
    /// delay timer resets so we only actually run once they pause.
    /// </summary>
    private void ScheduleSearchDebounced()
    {
        StartSearch(TimeSpan.FromMilliseconds(SearchDebounceMs));
    }

    // Per-page index of the current SearchMatches, rebuilt whenever the
    // collection is reassigned. UpdateSearchHighlights runs on every page
    // navigation; a linear SearchMatches.Where(m => m.PageIndex == ...) scan
    // there is O(total matches) per page flip, which grows with document size
    // (a dense search on a large book — thousands of matches — turns each page
    // flip into a scan of all of them). The index makes the per-navigation
    // lookup O(matches on the target page). See #601.
    private readonly System.Collections.Generic.Dictionary<int, System.Collections.Generic.List<SearchMatch>> _matchesByPage = new();

    public ObservableCollection<SearchMatch> SearchMatches
    {
        get => _searchMatches;
        set
        {
            this.RaiseAndSetIfChanged(ref _searchMatches, value);
            RebuildMatchesByPageIndex();
            this.RaisePropertyChanged(nameof(SelectedSearchMatch));
            SearchHighlightsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// The matches or the current match changed (#2523): the viewer redraws its highlights from
    /// <see cref="GetPageSearchHighlights"/> and <see cref="CurrentSearchMatchArea"/>.
    /// </summary>
    public event EventHandler? SearchHighlightsChanged;

    /// <summary>
    /// Find Next, Find Previous or a chosen result went to a match (#2523): the viewer scrolls it
    /// into view. Going to its page is not enough: the match may be lower on the page, or on the
    /// page already shown.
    /// </summary>
    public event EventHandler<PdfPageRect>? SearchMatchRevealRequested;

    /// <summary>
    /// The highlight rectangles of one page's matches (1-based <paramref name="pageNumber"/>), for
    /// the viewer to draw on every page it shows (#2523), not only the current one.
    /// </summary>
    public System.Collections.Generic.IReadOnlyList<PdfPageRect> GetPageSearchHighlights(int pageNumber)
    {
        if (!_matchesByPage.TryGetValue(pageNumber - 1, out var pageMatches) || pageMatches.Count == 0)
            return Array.Empty<PdfPageRect>();
        var areas = new System.Collections.Generic.List<PdfPageRect>(pageMatches.Count);
        foreach (var match in pageMatches)
            AddMatchAreas(match, areas);
        return areas;
    }

    /// <summary>
    /// The current match's area, drawn stronger than the others (#2523): one rectangle for each
    /// line it runs over (#2612); empty when there is no current match.
    /// </summary>
    public System.Collections.Generic.IReadOnlyList<PdfPageRect> CurrentSearchMatchArea
    {
        get
        {
            if (SelectedSearchMatch is not { } match)
                return [];
            var areas = new System.Collections.Generic.List<PdfPageRect>(1);
            AddMatchAreas(match, areas);
            return areas;
        }
    }

    private static void AddMatchAreas(SearchMatch match, System.Collections.Generic.ICollection<PdfPageRect> areas)
    {
        areas.Add(FirstLineArea(match));
        foreach (var line in match.FurtherLines)
            areas.Add(PdfPageRect.FromContentPoints(match.PageIndex + 1, line));
    }

    private static PdfPageRect FirstLineArea(SearchMatch match) =>
        PdfPageRect.FromContentPoints(
            match.PageIndex + 1,
            new PdfRectangle(match.X, match.Y, match.X + match.Width, match.Y + match.Height));

    /// <summary>Test hook (#601 benchmark): the per-page match index.</summary>
    internal System.Collections.Generic.IReadOnlyDictionary<int, System.Collections.Generic.List<SearchMatch>> MatchesByPageIndexForBenchmark
        => _matchesByPage;

    private void RebuildMatchesByPageIndex()
    {
        _matchesByPage.Clear();
        foreach (var match in _searchMatches)
        {
            if (!_matchesByPage.TryGetValue(match.PageIndex, out var list))
            {
                list = new System.Collections.Generic.List<SearchMatch>();
                _matchesByPage[match.PageIndex] = list;
            }
            list.Add(match);
        }
    }

    public int CurrentSearchMatchIndex
    {
        get => _currentSearchMatchIndex;
        set
        {
            if (_currentSearchMatchIndex == value)
                return;
            this.RaiseAndSetIfChanged(ref _currentSearchMatchIndex, value);
            this.RaisePropertyChanged(nameof(SearchResultText));
            this.RaisePropertyChanged(nameof(SelectedSearchMatch));
            SearchHighlightsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// The results list's selection (#2472): the current match, and choosing another row (click
    /// or arrow keys) jumps to it. Find Next/Previous move it, so the list follows the viewer.
    /// </summary>
    public SearchMatch? SelectedSearchMatch
    {
        get => _currentSearchMatchIndex >= 0 && _currentSearchMatchIndex < _searchMatches.Count
            ? _searchMatches[_currentSearchMatchIndex]
            : null;
        set
        {
            if (value != null && !ReferenceEquals(value, SelectedSearchMatch))
                JumpToSearchMatch(value);
        }
    }

    public string SearchResultText
    {
        get
        {
            if (_patternTimedOut)
                return "The pattern took too long, so the search stopped";

            string counter;
            if (SearchMatches.Count == 0)
                counter = "No matches";
            else if (CurrentSearchMatchIndex >= 0 && CurrentSearchMatchIndex < SearchMatches.Count)
                counter = $"{CurrentSearchMatchIndex + 1} of {SearchMatches.Count}";
            else
                counter = $"{SearchMatches.Count} matches";

            // #2385: pages the search could not read are named, so "no matches" is not
            // taken to mean the text is not there.
            return UnsearchedPageCount switch
            {
                0 => counter,
                1 => $"{counter} (1 page could not be searched)",
                var n => $"{counter} ({n} pages could not be searched)",
            };
        }
    }

    /// <summary>Pages the last search could not read (#2385).</summary>
    public int UnsearchedPageCount
    {
        get => _unsearchedPageCount;
        private set => this.RaiseAndSetIfChanged(ref _unsearchedPageCount, value);
    }

    private int _unsearchedPageCount;

    public bool IsSearchVisible
    {
        get => _isSearchVisible;
        set
        {
            // The host relays this change and raises the right-sidebar panel selectors,
            // which depend on redaction mode as well.
            this.RaiseAndSetIfChanged(ref _isSearchVisible, value);
            // #2311: the index is built only for a document someone searches.
            // Opening the bar is the signal; the build runs while they type.
            if (value)
                _host.RequestTextIndexBuild();
        }
    }

    // Search Commands
    public ReactiveCommand<Unit, Unit>? ToggleSearchCommand { get; private set; }

    /// <summary>
    /// Find (Ctrl+F, Cmd+F, Edit &gt; Find): open the search bar, or leave it open, and put the caret
    /// in its field (#2447). The toolbar's search button toggles instead.
    /// </summary>
    public ReactiveCommand<Unit, Unit>? ShowSearchCommand { get; private set; }

    /// <summary>
    /// The search field should take focus with its text selected: the bar was just opened, or Find
    /// was asked for while it was open. The view does the focusing (#2447): on macOS the native
    /// menu runs Find before the window ever sees the key, so a key handler could not.
    /// </summary>
    public event EventHandler? SearchFocusRequested;

    public ReactiveCommand<Unit, Unit>? FindNextCommand { get; private set; }
    public ReactiveCommand<Unit, Unit>? FindPreviousCommand { get; private set; }
    public ReactiveCommand<Unit, Unit>? CloseSearchCommand { get; private set; }
    public ReactiveCommand<Unit, Unit>? FindCommand { get; private set; }
    public ReactiveCommand<SearchMatch, Unit>? JumpToSearchMatchCommand { get; private set; }

    private void InitializeSearchCommands()
    {
        ToggleSearchCommand = ReactiveCommand.Create(ToggleSearch);
        ShowSearchCommand = ReactiveCommand.Create(ShowSearch);
        FindNextCommand = ReactiveCommand.Create(FindNext);
        FindPreviousCommand = ReactiveCommand.Create(FindPrevious);
        CloseSearchCommand = ReactiveCommand.Create(CloseSearch);
        // Manual "Find" trigger — same code path as type-and-pause but
        // bypasses the debounce. Bound to the Find button; Enter in the
        // search box is FindFromSearchBox.
        FindCommand = ReactiveCommand.Create(FindNow);
        // Click on a row in the search-results sidebar.
        JumpToSearchMatchCommand =
            ReactiveCommand.Create<SearchMatch>(JumpToSearchMatch);
    }

    /// <summary>
    /// Run a search immediately (no debounce). Cancels any pending
    /// debounced search first so we don't double-search.
    /// </summary>
    public void FindNow()
    {
        StartSearch(TimeSpan.Zero);
    }

    /// <summary>
    /// Enter (Shift+Enter: <paramref name="backwards"/>) in the search box (#2600): on to the next or
    /// previous match when the matches for this text are already shown, else search now.
    /// </summary>
    public void FindFromSearchBox(bool backwards)
    {
        if (!_matchesAreCurrent || SearchMatches.Count == 0)
            FindNow();
        else if (backwards)
            FindPrevious();
        else
            FindNext();
    }

    /// <summary>
    /// Toggle search bar visibility
    /// </summary>
    private void ToggleSearch()
    {
        IsSearchVisible = !IsSearchVisible;

        if (IsSearchVisible)
        {
            _logger.LogInformation("Search activated");
            SearchFocusRequested?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            CloseSearch();
        }
    }

    private void ShowSearch()
    {
        IsSearchVisible = true;
        SearchFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Close search and clear results
    /// </summary>
    private void CloseSearch()
    {
        _searchSession.Cancel();
        IsSearchVisible = false;
        ClearSearch();
        _logger.LogInformation("Search closed");
    }

    /// <summary>
    /// Start one immutable search request. The session owns replacement,
    /// cancellation identity, and source precedence; this ViewModel remains
    /// the UI-thread publication adapter. See #1285.
    /// </summary>
    /// <summary>The search text and options as they stand.</summary>
    internal DocumentSearchQuery CurrentQuery => new(
        _searchText,
        _searchCaseSensitive,
        _searchWholeWords,
        _searchUseRegex,
        _searchHyphenAsSpace,
        _searchMatchClosedCompounds,
        _searchIgnoreAccents,
        _searchMatchWordForms);

    private void StartSearch(TimeSpan debounceDelay)
    {
        _matchesAreCurrent = false;
        _patternTimedOut = false;
        if (string.IsNullOrWhiteSpace(_searchText))
        {
            _searchSession.Cancel();
            ClearSearch();
            return;
        }

        var request = _searchSession.Begin(CurrentQuery);
        _host.OperationStatus = "Searching…";
        _ = Task.Run(() => ExecuteSearchAsync(request, debounceDelay));
    }

    private async Task ExecuteSearchAsync(
        DocumentSearchRequest request,
        TimeSpan debounceDelay)
    {
        try
        {
            if (debounceDelay > TimeSpan.Zero)
                await Task.Delay(debounceDelay, request.CancellationToken).ConfigureAwait(false);
            if (!_searchSession.IsCurrent(request)) return;

            var searchStartedTimestamp = Stopwatch.GetTimestamp();
            _logger.LogInformation(
                "Searching for '{Query}' (CaseSensitive={CaseSensitive}, WholeWords={WholeWords}, UseRegex={UseRegex})",
                request.Query.Text,
                request.Query.CaseSensitive,
                request.Query.WholeWords,
                request.Query.UseRegex);

            PostSearchStarted(request);
            var result = _searchSession.Execute(
                request,
                _host.TextIndex,
                _host.PdfCoreDocument,
                _host.CurrentFilePath,
                CreateSearchProgress(request));
            if (!result.HasSource)
            {
                PostClearSearchStatus(request);
                return;
            }

            QueueSearchResults(request, result, searchStartedTimestamp);
            _logger.LogInformation("Found {MatchCount} matches", result.Matches.Count);
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Search cancelled");
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error performing search: {Message}", ex.Message);
            _uiThread.Post(() =>
            {
                if (_searchSession.IsCurrent(request))
                    ClearSearchStatus();
            });
        }
#pragma warning restore CA1031
    }

    private void PostSearchStarted(DocumentSearchRequest request)
    {
        _uiThread.Post(() =>
        {
            if (!_searchSession.IsCurrent(request)) return;
            IsSearching = true;
            SearchProgressText = "Searching…";
        });
    }

    private IProgress<PdfSearchService.SearchProgress> CreateSearchProgress(
        DocumentSearchRequest request) =>
        new Progress<PdfSearchService.SearchProgress>(progress =>
        {
            if (!_searchSession.IsCurrent(request)) return;
            var progressText = FormatSearchProgress(progress);
            _uiThread.PostBackground(() =>
            {
                if (_searchSession.IsCurrent(request))
                    SearchProgressText = progressText;
            });
        });

    private static string FormatSearchProgress(PdfSearchService.SearchProgress progress) =>
        progress.PagesScanned == 0
            ? $"Searching… 0 of {progress.TotalPages} pages"
            : $"Searching… page {progress.PagesScanned} of {progress.TotalPages} — " +
              $"{progress.MatchesFound} match{(progress.MatchesFound == 1 ? "" : "es")} so far";

    private void QueueSearchResults(
        DocumentSearchRequest request,
        DocumentSearchResult result,
        long searchStartedTimestamp)
    {
        LastSearchWorkerElapsedMs = result.WorkerElapsedMilliseconds;
        var publishQueuedTimestamp = Stopwatch.GetTimestamp();
        _uiThread.Post(() => PublishSearchResults(
            request,
            result,
            searchStartedTimestamp,
            publishQueuedTimestamp));
    }

    private void PublishSearchResults(
        DocumentSearchRequest request,
        DocumentSearchResult result,
        long searchStartedTimestamp,
        long publishQueuedTimestamp)
    {
        if (!_searchSession.IsCurrent(request)) return;
        LastSearchUiQueueElapsedMs = ElapsedMillisecondsSince(publishQueuedTimestamp);
        var publishStartedTimestamp = Stopwatch.GetTimestamp();

        SearchMatches = new ObservableCollection<SearchMatch>(result.Matches);
        _matchesAreCurrent = true;
        _patternTimedOut = result.PatternTimedOut;
        UnsearchedPageCount = result.UnsearchedPages.Count;
        CurrentSearchMatchIndex = SearchMatches.Count > 0 ? 0 : -1;
        this.RaisePropertyChanged(nameof(SearchResultText));
        ClearSearchStatus();
        LastSearchUiPublishElapsedMs = ElapsedMillisecondsSince(publishStartedTimestamp);
        LastSearchTotalElapsedMs = ElapsedMillisecondsSince(searchStartedTimestamp);

        if (SearchMatches.Count > 0)
        {
            var firstMatch = SearchMatches[0];
            _uiThread.PostBackground(
                () =>
                {
                    // See #1970: newer search/user intent can precede this
                    // Background callback after the results are published.
                    if (_searchSession.IsCurrent(request)
                        && CurrentSearchMatchIndex == 0
                        && SearchMatches.Count > 0
                        && ReferenceEquals(SearchMatches[0], firstMatch))
                        NavigateToSearchMatch(firstMatch);
                });
        }
    }

    private static long ElapsedMillisecondsSince(long startTimestamp) =>
        (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;

    /// <summary>
    /// Navigate to next search match
    /// </summary>
    private void FindNext()
    {
        if (SearchMatches.Count == 0)
            return;

        CurrentSearchMatchIndex = (CurrentSearchMatchIndex + 1) % SearchMatches.Count;
        NavigateToSearchMatch(SearchMatches[CurrentSearchMatchIndex]);

        _logger.LogDebug("Navigated to next match: {Index} of {Total}",
            CurrentSearchMatchIndex + 1, SearchMatches.Count);
    }

    /// <summary>
    /// Navigate to previous search match
    /// </summary>
    private void FindPrevious()
    {
        if (SearchMatches.Count == 0)
            return;

        CurrentSearchMatchIndex = CurrentSearchMatchIndex <= 0
            ? SearchMatches.Count - 1
            : CurrentSearchMatchIndex - 1;

        NavigateToSearchMatch(SearchMatches[CurrentSearchMatchIndex]);

        _logger.LogDebug("Navigated to previous match: {Index} of {Total}",
            CurrentSearchMatchIndex + 1, SearchMatches.Count);
    }

    /// <summary>
    /// Public entry-point used by the search-results sidebar. Jumps the
    /// viewer to the page containing <paramref name="match"/> and selects
    /// it so the prev/next buttons resume from there.
    /// </summary>
    public void JumpToSearchMatch(SearchMatch match)
    {
        if (match == null) return;
        var index = SearchMatches.IndexOf(match);
        if (index < 0) return;
        CurrentSearchMatchIndex = index;
        NavigateToSearchMatch(match);
    }

    /// <summary>
    /// Navigate to a specific search match
    /// </summary>
    private void NavigateToSearchMatch(SearchMatch match)
    {
        // Navigate to the page containing the match
        if (match.PageIndex != _host.CurrentPageIndex)
        {
            _host.CurrentPageIndex = match.PageIndex;
        }

        // Update search highlights for the current page
        UpdateSearchHighlights();
        SearchMatchRevealRequested?.Invoke(this, FirstLineArea(match));

        _logger.LogInformation("Navigated to match on page {PageIndex}: '{Text}'",
            match.PageIndex + 1, match.MatchedText);
    }

    /// <summary>
    /// Update search highlight rectangles for the current page.
    /// Updates current-page search highlights in PDF content coordinates.
    /// </summary>
    public void UpdateSearchHighlights()
    {
        _uiThread.Post(() =>
        {
            _host.CurrentPageSearchHighlights.Clear();

            if (SearchMatches.Count == 0 || !_host.HasDocumentService)
                return;

            // Get matches for current page from the per-page index (#601):
            // O(matches on this page) rather than an O(total matches) scan on
            // every page navigation.
            if (!_matchesByPage.TryGetValue(_host.CurrentPageIndex, out var pageMatches) || pageMatches.Count == 0)
                return;

            foreach (var match in pageMatches)
                AddMatchAreas(match, _host.CurrentPageSearchHighlights);

            _logger.LogDebug("Updated {Count} search highlights for page {Page}",
                _host.CurrentPageSearchHighlights.Count, _host.CurrentPageIndex + 1);
        });
    }

    /// <summary>
    /// Clear search results
    /// </summary>
    internal void ClearSearch()
    {
        SearchMatches.Clear();
        _matchesByPage.Clear();
        CurrentSearchMatchIndex = -1;
        SearchHighlightsChanged?.Invoke(this, EventArgs.Empty);
        UnsearchedPageCount = 0;
        _patternTimedOut = false;
        ClearSearchStatus();
        this.RaisePropertyChanged(nameof(SearchResultText));
    }

    private void PostClearSearchStatus(DocumentSearchRequest request)
    {
        _uiThread.Post(() =>
        {
            if (_searchSession.IsCurrent(request))
                ClearSearchStatus();
        });
    }

    private void ClearSearchStatus()
    {
        IsSearching = false;
        SearchProgressText = string.Empty;
        if (IsSearchOperationStatus(_host.OperationStatus))
            _host.OperationStatus = string.Empty;
    }

    private static bool IsSearchOperationStatus(string status) =>
        status.StartsWith("Searching", StringComparison.Ordinal);
}
