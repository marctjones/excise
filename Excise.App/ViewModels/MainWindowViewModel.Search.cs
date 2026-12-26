using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reactive;
using Excise.App.Models;
using Excise.Core.Document;
using ReactiveUI;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.ViewModels;

/// <summary>
/// Search on the main view-model: the search itself lives in <see cref="DocumentSearchViewModel"/>
/// (#2150). These members forward to it under their original names so XAML bindings, the
/// code-behind and tests are unchanged, and the sidebar panel selectors, which also depend on
/// redaction mode, stay here.
/// </summary>
internal partial class MainWindowViewModel : IDocumentSearchHost
{
    /// <summary>The document search. Raises the same property names as the forwarding members below.</summary>
    internal DocumentSearchViewModel Search { get; private set; }

    public string SearchText
    {
        get => Search.SearchText;
        set => Search.SearchText = value;
    }

    public bool SearchCaseSensitive
    {
        get => Search.SearchCaseSensitive;
        set => Search.SearchCaseSensitive = value;
    }

    public bool SearchWholeWords
    {
        get => Search.SearchWholeWords;
        set => Search.SearchWholeWords = value;
    }

    public bool SearchUseRegex
    {
        get => Search.SearchUseRegex;
        set => Search.SearchUseRegex = value;
    }

    public bool SearchHyphenAsSpace
    {
        get => Search.SearchHyphenAsSpace;
        set => Search.SearchHyphenAsSpace = value;
    }

    public bool SearchMatchClosedCompounds
    {
        get => Search.SearchMatchClosedCompounds;
        set => Search.SearchMatchClosedCompounds = value;
    }

    public bool SearchIgnoreAccents
    {
        get => Search.SearchIgnoreAccents;
        set => Search.SearchIgnoreAccents = value;
    }

    public bool SearchMatchWordForms
    {
        get => Search.SearchMatchWordForms;
        set => Search.SearchMatchWordForms = value;
    }

    /// <inheritdoc cref="DocumentSearchViewModel.SearchOptionsText"/>
    public string SearchOptionsText => Search.SearchOptionsText;

    /// <summary>True while a search is in flight. Drives the inline spinner.</summary>
    public bool IsSearching => Search.IsSearching;

    /// <summary>"Searching page 47 of 455 — 12 matches so far" while a search runs, empty otherwise.</summary>
    public string SearchProgressText => Search.SearchProgressText;

    public ObservableCollection<SearchMatch> SearchMatches
    {
        get => Search.SearchMatches;
        set => Search.SearchMatches = value;
    }

    public int CurrentSearchMatchIndex
    {
        get => Search.CurrentSearchMatchIndex;
        set => Search.CurrentSearchMatchIndex = value;
    }

    public string SearchResultText => Search.SearchResultText;

    public bool IsSearchVisible
    {
        get => Search.IsSearchVisible;
        set => Search.IsSearchVisible = value;
    }

    /// <summary>
    /// Sidebar mode selectors. The right sidebar shows exactly one panel
    /// at a time; computing the booleans here keeps the XAML readable
    /// (no MultiBinding gymnastics) and keeps invariants in one place.
    /// </summary>
    public bool ShowSearchResultsPanel => IsSearchVisible;

    /// <summary>The search results, unless a review of them is open (#2568).</summary>
    public bool ShowSearchResultsList => IsSearchVisible && !RedactionReview.IsOpen;

    /// <summary>The matches to mark for redaction, in place of the search results (#2568).</summary>
    public bool ShowRedactionReview => IsSearchVisible && RedactionReview.IsOpen;

    /// <summary>In redaction mode, and outside it while marks made from a search wait.</summary>
    public bool ShowPendingRedactionsPanel => !IsSearchVisible && (IsRedactionMode || RedactionWorkflow.HasGroups);

    public ReactiveCommand<Unit, Unit>? ToggleSearchCommand => Search.ToggleSearchCommand;

    /// <inheritdoc cref="DocumentSearchViewModel.ShowSearchCommand"/>
    public ReactiveCommand<Unit, Unit>? ShowSearchCommand => Search.ShowSearchCommand;
    public ReactiveCommand<Unit, Unit>? FindNextCommand => Search.FindNextCommand;
    public ReactiveCommand<Unit, Unit>? FindPreviousCommand => Search.FindPreviousCommand;
    public ReactiveCommand<Unit, Unit>? CloseSearchCommand => Search.CloseSearchCommand;
    public ReactiveCommand<Unit, Unit>? FindCommand => Search.FindCommand;
    public ReactiveCommand<SearchMatch, Unit>? JumpToSearchMatchCommand => Search.JumpToSearchMatchCommand;

    /// <inheritdoc cref="DocumentSearchViewModel.SelectedSearchMatch"/>
    public SearchMatch? SelectedSearchMatch
    {
        get => Search.SelectedSearchMatch;
        set => Search.SelectedSearchMatch = value;
    }

    public void FindNow() => Search.FindNow();

    /// <summary>
    /// #2456: opens the find bar on the selected text and searches for it. With nothing
    /// selected it does nothing; the menu item is disabled then.
    /// </summary>
    private void UseSelectionForFind()
    {
        if (!HasTextSelection)
            return;
        Search.SearchText = SelectedText.Trim();
        IsSearchVisible = true;
        Search.FindNow();
    }
    public void JumpToSearchMatch(SearchMatch match) => Search.JumpToSearchMatch(match);
    public void UpdateSearchHighlights() => Search.UpdateSearchHighlights();

    internal long LastSearchWorkerElapsedMs => Search.LastSearchWorkerElapsedMs;
    internal long LastSearchUiQueueElapsedMs => Search.LastSearchUiQueueElapsedMs;
    internal long LastSearchUiPublishElapsedMs => Search.LastSearchUiPublishElapsedMs;
    internal long LastSearchTotalElapsedMs => Search.LastSearchTotalElapsedMs;

    /// <summary>Test hook (#601 benchmark): the per-page match index.</summary>
    internal System.Collections.Generic.IReadOnlyDictionary<int, System.Collections.Generic.List<SearchMatch>> MatchesByPageIndexForBenchmark
        => Search.MatchesByPageIndexForBenchmark;

    /// <summary>
    /// Re-raises the search's property changes under the same names, and, when the bar opens or
    /// closes, the right-sidebar selectors that depend on it.
    /// </summary>
    private void OnSearchPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        this.RaisePropertyChanged(e.PropertyName);
        if (e.PropertyName == nameof(IsSearchVisible))
            RaiseTaskPanel();
    }

    private void RaiseTaskPanel()
    {
        this.RaisePropertyChanged(nameof(ShowSearchResultsPanel));
        this.RaisePropertyChanged(nameof(ShowSearchResultsList));
        this.RaisePropertyChanged(nameof(ShowRedactionReview));
        this.RaisePropertyChanged(nameof(ShowPendingRedactionsPanel));
        // ...and the pane and host, which show when they have a job.
        this.RaisePropertyChanged(nameof(ShowRightModePanel));
        this.RaisePropertyChanged(nameof(IsRightSidebarVisible));
    }

    string IDocumentSearchHost.OperationStatus
    {
        get => OperationStatus;
        set => OperationStatus = value;
    }

    int IDocumentSearchHost.CurrentPageIndex
    {
        get => CurrentPageIndex;
        set => CurrentPageIndex = value;
    }

    Services.DocumentTextIndex? IDocumentSearchHost.TextIndex => TextIndex;
    void IDocumentSearchHost.RequestTextIndexBuild() => _textIndexSession.RequestBuild();
    PdfCoreDocument? IDocumentSearchHost.PdfCoreDocument => PdfCoreDocument;
    string IDocumentSearchHost.CurrentFilePath => _currentFilePath;
    bool IDocumentSearchHost.HasDocumentService => _documentService != null;
    ObservableCollection<PdfPageRect> IDocumentSearchHost.CurrentPageSearchHighlights => CurrentPageSearchHighlights;
}
