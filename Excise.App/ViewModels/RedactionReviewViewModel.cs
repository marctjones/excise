using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reactive;
using System.Threading;
using System.Threading.Tasks;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Core.Document;
using Excise.Redaction.Carriers;
using Excise.Redaction.CopyCheck;
using Excise.Redaction.Matching;
using Excise.Redaction;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Review of a searched term before it is redacted (#2568): the engine's own list of matches, all ticked, in
/// place of the search results. Marking adds the ticked ones to the pending redactions as one group. Nothing
/// is removed until they are applied.
/// </summary>
internal sealed class RedactionReviewViewModel : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly DocumentSearchViewModel _search;
    private readonly RedactionWorkflowManager _marks;
    private readonly ToastService _toasts;
    private readonly IRedactionReviewHost _host;
    private readonly IUiThread _uiThread;

    private CancellationTokenSource? _finding;
    private SearchTerm? _term;
    private bool _isOpen;
    private bool _isFinding;
    private string _progressText = string.Empty;
    private IReadOnlyList<ReviewedMatch> _matches = [];
    private IReadOnlyList<ReviewNote> _notes = [];
    private ReviewedMatch? _selected;
    private string _mentionsText = string.Empty;
    private Dictionary<int, PdfPageRect[]> _areasByPage = [];

    public RedactionReviewViewModel(
        ILogger logger, DocumentSearchViewModel search, RedactionWorkflowManager marks, ToastService toasts,
        IRedactionReviewHost host, DocumentLifecycle lifecycle, IUiThread? uiThread = null)
    {
        _logger = logger;
        _search = search;
        _marks = marks;
        _toasts = toasts;
        _host = host;
        _uiThread = uiThread ?? AvaloniaUiThread.Instance;
        lifecycle.Closing += (_, _) => Close();
        _search.PropertyChanged += OnSearchChanged;

        StartCommand = ReactiveCommand.CreateFromTask(StartAsync);
        MarkOneCommand = ReactiveCommand.CreateFromTask<SearchMatch>(MarkOneAsync);
        MarkCommand = ReactiveCommand.Create(MarkTicked);
        CloseCommand = ReactiveCommand.Create(Close);
        ShowNoteCommand = ReactiveCommand.Create<ReviewNote>(ShowNote);
        TickAllCommand = ReactiveCommand.Create(TickAll);
        ToggleSelectedCommand = ReactiveCommand.Create(ToggleSelected);
    }

    /// <summary>Mark All for Redaction: open the review of the searched text.</summary>
    public ReactiveCommand<Unit, Unit> StartCommand { get; }

    /// <summary>Mark for Redaction on one search result.</summary>
    public ReactiveCommand<SearchMatch, Unit> MarkOneCommand { get; }

    /// <summary>Mark the ticked matches.</summary>
    public ReactiveCommand<Unit, Unit> MarkCommand { get; }

    /// <summary>Back to the search results; stops a search under way.</summary>
    public ReactiveCommand<Unit, Unit> CloseCommand { get; }

    public ReactiveCommand<ReviewNote, Unit> ShowNoteCommand { get; }

    /// <summary>Tick every match, or none when all are ticked.</summary>
    public ReactiveCommand<Unit, Unit> TickAllCommand { get; }

    /// <summary>Space in the list: tick or untick the chosen match.</summary>
    public ReactiveCommand<Unit, Unit> ToggleSelectedCommand { get; }

    /// <summary>The list or the chosen match changed: the viewer redraws its highlights.</summary>
    public event EventHandler? HighlightsChanged;

    /// <summary>A match or a note was chosen: the viewer scrolls it into view.</summary>
    public event EventHandler<PdfPageRect>? RevealRequested;

    /// <summary>The list is ready: the view puts the keyboard in it.</summary>
    public event EventHandler? ListReady;

    /// <summary>Whether the review is in place of the search results.</summary>
    public bool IsOpen
    {
        get => _isOpen;
        private set => this.RaiseAndSetIfChanged(ref _isOpen, value);
    }

    public bool IsFinding
    {
        get => _isFinding;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isFinding, value);
            this.RaisePropertyChanged(nameof(HasNoMatches));
            this.RaisePropertyChanged(nameof(IsListed));
        }
    }

    /// <summary>The matches are found and shown.</summary>
    public bool IsListed => IsOpen && !IsFinding;

    public string ProgressText
    {
        get => _progressText;
        private set => this.RaiseAndSetIfChanged(ref _progressText, value);
    }

    public IReadOnlyList<ReviewedMatch> Matches
    {
        get => _matches;
        private set
        {
            foreach (var match in _matches) match.PropertyChanged -= OnMatchChanged;
            foreach (var match in value) match.PropertyChanged += OnMatchChanged;
            this.RaiseAndSetIfChanged(ref _matches, value);
            this.RaisePropertyChanged(nameof(HasNoMatches));
            RaiseTicked();
        }
    }

    public bool HasNoMatches => IsListed && Matches.Count == 0;

    /// <summary>The chosen match. The page follows it.</summary>
    public ReviewedMatch? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(value, _selected)) return;
            this.RaiseAndSetIfChanged(ref _selected, value);
            HighlightsChanged?.Invoke(this, EventArgs.Empty);
            RevealSelected();
        }
    }

    /// <summary>What the list does not hold and a person should look at.</summary>
    public IReadOnlyList<ReviewNote> Notes
    {
        get => _notes;
        private set
        {
            this.RaiseAndSetIfChanged(ref _notes, value);
            this.RaisePropertyChanged(nameof(HasNotes));
        }
    }

    public bool HasNotes => Notes.Count > 0;

    /// <summary>"Also in 2 bookmarks and 1 comment. These are cut when you apply."</summary>
    public string MentionsText
    {
        get => _mentionsText;
        private set
        {
            this.RaiseAndSetIfChanged(ref _mentionsText, value);
            this.RaisePropertyChanged(nameof(HasMentions));
        }
    }

    public bool HasMentions => MentionsText.Length > 0;

    /// <summary>What was looked for, so nobody takes it for every spelling of a name.</summary>
    public string SearchedText => _term is { } term
        ? term.RulesText.Length > 0 ? UiText.Format(Strings.OnlyWasSearched, term.Text, term.RulesText) : UiText.Format(Strings.OnlyWasSearched2, term.Text)
        : string.Empty;

    public int TickedCount => Matches.Count(m => m.IsTicked);

    public string CountText => IsFinding ? string.Empty : UiText.Format(Strings.Of3, TickedCount, Matches.Count);

    public bool CanMark => IsListed && TickedCount > 0;

    public string MarkText => CanMark ? UiText.Format(Strings.Mark, TickedCount) : Strings.Mark2;

    /// <summary>What a screen reader says for the button.</summary>
    public string MarkName => CanMark ? UiText.Format(Strings.MarkForRedaction2, TickedCount) : Strings.MarkForRedaction3;

    public string TickAllText => TickedCount == Matches.Count ? Strings.UntickAll : Strings.TickAll;

    /// <summary>The searched text can be reviewed.</summary>
    public bool CanStart => _host.ReviewedDocument != null && Term() != null;

    /// <summary>Why it cannot; null when it can.</summary>
    public string? StartDisabledReason => CanStart ? null
        : _search.SearchUseRegex
            ? Strings.ARegularExpressionCannotBeRedacted
            : Strings.SearchForTheTextFirst;

    /// <summary>The panel button's tooltip: the command's name, and why it cannot run.</summary>
    public string StartToolTip => StartDisabledReason is { } why
        ? UiText.Format(Strings.MarkAllForRedaction2, why)
        : Strings.MarkAllForRedaction3;

    /// <summary>The document was opened or closed.</summary>
    internal void RaiseCanStart()
    {
        this.RaisePropertyChanged(nameof(CanStart));
        this.RaisePropertyChanged(nameof(StartDisabledReason));
        this.RaisePropertyChanged(nameof(StartToolTip));
    }

    /// <summary>The areas of one page's matches (1-based), for the viewer to highlight.</summary>
    internal IReadOnlyList<PdfPageRect> AreasOn(int pageNumber) =>
        _areasByPage.TryGetValue(pageNumber, out var areas) ? areas : [];

    internal PdfPageRect? SelectedArea => Selected is { Areas.Count: > 0 } selected ? selected.Areas[0] : null;

    private SearchTerm? Term() => SearchTerm.From(_search.CurrentQuery);

    private void OnSearchChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DocumentSearchViewModel.SearchText):
            case nameof(DocumentSearchViewModel.SearchOptionsText):
                RaiseCanStart();
                Close(); // the list is for another search now
                break;
            case nameof(DocumentSearchViewModel.IsSearchVisible) when !_search.IsSearchVisible:
                Close();
                break;
        }
    }

    internal async Task StartAsync()
    {
        if (Term() is not { } term || _host.RejectEditWhileApplyingRedactions()) return;
        await _host.FinishTypingOnPage();
        if (_host.ReviewedDocument is not { } document) return;

        Close();
        _search.IsSearchVisible = true;
        _term = term;
        this.RaisePropertyChanged(nameof(SearchedText));
        ProgressText = Strings.FindingMatches2;
        IsOpen = true;
        IsFinding = true;
        RaiseTicked();

        var finding = new CancellationTokenSource();
        _finding = finding;
        try
        {
            await _host.WaitForAllPagesAsync();
            if (!ReferenceEquals(_finding, finding)) return;
            // The snapshot is taken here, on the UI thread, so it is consistent.
            var bytes = document.SaveToBytes();
            var profile = _host.RedactionOptions;
            var typed = _host.TypewriterTextOperations.Where(t => t.IsPending && t.HasText).ToArray();
            var token = finding.Token;
            var review = await Task.Run(
                () => RedactionReviewFinder.Find(bytes, term, profile, typed, (done, total) => ShowProgress(finding, done, total), token),
                token);
            if (!ReferenceEquals(_finding, finding)) return;

            IsFinding = false;
            Show(review, term);
        }
        catch (OperationCanceledException)
        {
            // Closed, or replaced by another review.
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Finding matches to redact failed");
            if (!ReferenceEquals(_finding, finding)) return;
            Close();
            _toasts.ShowError(Strings.CouldNotListTheMatches, ex.Message);
        }
#pragma warning restore CA1031
        finally
        {
            if (ReferenceEquals(_finding, finding)) _finding = null;
            finding.Dispose();
        }
    }

    private void ShowProgress(CancellationTokenSource finding, int done, int total) =>
        _uiThread.PostBackground(() =>
        {
            if (ReferenceEquals(_finding, finding))
                ProgressText = UiText.Format(Strings.FindingMatchesPageOf, Math.Min(done + 1, total), total);
        });

    private void Show(RedactionReview review, SearchTerm term)
    {
        Notes = review.Notes;
        MentionsText = Mentions(review.Mentions, term, _host.RedactionOptions, review.Matches.Count > 0);
        Matches = review.Matches.Select(m => new ReviewedMatch(m)).ToArray();
        _areasByPage = Matches.SelectMany(m => m.Areas).GroupBy(a => a.PageNumber).ToDictionary(g => g.Key, g => g.ToArray());
        // Start where the reader is.
        var here = _host.CurrentPageIndex + 1;
        Selected = Matches.FirstOrDefault(m => m.Match.PageNumber >= here) ?? (Matches.Count > 0 ? Matches[0] : null);
        HighlightsChanged?.Invoke(this, EventArgs.Empty);
        ListReady?.Invoke(this, EventArgs.Empty);
        _logger.LogInformation("Review lists {Count} match(es) and {Notes} note(s)", Matches.Count, Notes.Count);
    }

    internal static string Mentions(
        CarrierMentions mentions, SearchTerm term, RedactionOptions options, bool canMark)
    {
        var places = new List<string>();
        if (mentions.Bookmarks > 0)
            places.Add(UiText.Plural(nameof(Strings.Bookmarks2_Other), mentions.Bookmarks));
        if (mentions.Comments > 0)
            places.Add(UiText.Plural(nameof(Strings.Comments4_Other), mentions.Comments));
        if (mentions.Properties > 0)
            places.Add(UiText.Plural(nameof(Strings.DocumentProperties3_Other), mentions.Properties));
        if (places.Count == 0) return string.Empty;

        var list = UiText.List(places);
        if (!canMark) return UiText.Format(Strings.FoundOnlyInWhichCannotBe, list);
        var mode = options.CarrierPolicy.ModeFor(RedactionCarriers.Outlines);
        if (mode == CarrierScrubMode.ReportOnly) return UiText.Format(Strings.AlsoInTheseMayStayIn, list);
        // The scrub leaves a term this short alone unless the profile drops whole values.
        var isCut = mode == CarrierScrubMode.RemoveWhole || term.Text.Length >= RedactionCarrierAudit.ScrubFloor;
        return isCut
            ? UiText.Format(Strings.AlsoInTheseAreCutWhen, list)
            : UiText.Format(Strings.AlsoInTheTextIsToo, list);
    }

    /// <summary>Stop finding, drop the list and show the search results again.</summary>
    internal void Close()
    {
        var finding = _finding;
        _finding = null;
        finding?.Cancel();
        if (!IsOpen) return;

        IsOpen = false;
        IsFinding = false;
        Matches = [];
        Notes = [];
        MentionsText = string.Empty;
        _areasByPage = [];
        _selected = null;
        this.RaisePropertyChanged(nameof(Selected));
        HighlightsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void MarkTicked()
    {
        if (!CanMark || _term is not { } term || _host.RejectEditWhileApplyingRedactions()) return;
        var ticked = Matches.Where(m => m.IsTicked).Select(m => m.Match).ToList();
        // Closing the find bar puts the Pending Redactions panel, with Apply, where this list was.
        _search.CloseSearchCommand?.Execute().Subscribe();
        Mark(term, ticked);
    }

    /// <summary>Mark one search result without a list: find the page's matches and take the one under it.</summary>
    private async Task MarkOneAsync(SearchMatch result)
    {
        if (result == null || Term() is not { } term || _host.RejectEditWhileApplyingRedactions()) return;
        await _host.FinishTypingOnPage();
        if (_host.ReviewedDocument is not { } document) return;

        // Results share a box when one word holds the text twice.
        var twin = _search.SearchMatches.Where(m => SameBox(m, result)).TakeWhile(m => !ReferenceEquals(m, result)).Count();
        IReadOnlyList<FoundTextMatch> found;
        try
        {
            await _host.WaitForAllPagesAsync();
            var bytes = document.SaveToBytes();
            var profile = _host.RedactionOptions;
            found = await Task.Run(() => RedactionReviewFinder.FindOnPage(bytes, term, profile, result.PageNumber));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Marking a search result failed");
            _toasts.ShowError(Strings.CouldNotMarkThisResult, ex.Message);
            return;
        }
#pragma warning restore CA1031
        if (!ReferenceEquals(document, _host.ReviewedDocument) || _host.RejectEditWhileApplyingRedactions()) return;

        var under = found.Where(m => IsUnder(result, m)).ToList();
        if (under.Count == 0)
        {
            _host.OperationStatus = Strings.ThisResultCannotBeMarkedBy;
            return;
        }
        Mark(term, [under[Math.Min(twin, under.Count - 1)]]);
    }

    private static bool SameBox(SearchMatch a, SearchMatch b) =>
        a.PageIndex == b.PageIndex && a.X.Equals(b.X) && a.Y.Equals(b.Y) && a.Width.Equals(b.Width);

    // A search result's box covers whole words, so it holds the match's own.
    private static bool IsUnder(SearchMatch result, FoundTextMatch match) => match.Boxes.Any(box =>
    {
        var (x, y) = ((box.Left + box.Right) / 2, (box.Bottom + box.Top) / 2);
        return x >= result.X && x <= result.X + result.Width && y >= result.Y && y <= result.Y + result.Height;
    });

    private void Mark(SearchTerm term, IReadOnlyList<FoundTextMatch> matches)
    {
        var added = _marks.MarkMatches(term, matches);
        _host.OperationStatus = added switch
        {
            0 => Strings.AlreadyMarkedNothingIsRemovedUntil,
            1 => Strings.N1AreaMarkedNothingIsRemoved,
            _ => UiText.Format(Strings.AreasMarkedNothingIsRemovedUntil, added),
        };
    }

    private void TickAll()
    {
        var tick = TickedCount < Matches.Count;
        foreach (var match in Matches) match.PropertyChanged -= OnMatchChanged;
        foreach (var match in Matches) match.IsTicked = tick;
        foreach (var match in Matches) match.PropertyChanged += OnMatchChanged;
        RaiseTicked();
    }

    private void ToggleSelected()
    {
        if (Selected is { } selected) selected.IsTicked = !selected.IsTicked;
    }

    internal void RevealSelected()
    {
        if (SelectedArea is { } area) Reveal(area);
    }

    private void ShowNote(ReviewNote note)
    {
        if (note.Area is { } area) Reveal(area);
        else _host.CurrentPageIndex = note.NextPage(_host.CurrentPageIndex + 1) - 1;
    }

    private void Reveal(PdfPageRect area)
    {
        _host.CurrentPageIndex = area.PageNumber - 1;
        RevealRequested?.Invoke(this, area);
    }

    private void OnMatchChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReviewedMatch.IsTicked)) RaiseTicked();
    }

    private void RaiseTicked()
    {
        this.RaisePropertyChanged(nameof(TickedCount));
        this.RaisePropertyChanged(nameof(CountText));
        this.RaisePropertyChanged(nameof(CanMark));
        this.RaisePropertyChanged(nameof(MarkText));
        this.RaisePropertyChanged(nameof(MarkName));
        this.RaisePropertyChanged(nameof(TickAllText));
    }
}
