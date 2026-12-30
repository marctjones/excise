using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Threading;
using System.Threading.Tasks;
using Excise.App.Localization;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Unredact;
using Excise.Rendering.Verification;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The sidebar's Redactions pane (#2962): every black box and redaction mark in page order, with what can still be
/// read under it, then what was found under none. It is the check of <c>excise unredact</c>, run in the background
/// when the user asks. It gives no overall verdict: too many documents without a leak have findings (#1669).
/// The text it finds is the secret itself, so it is shown here and written nowhere, also not to the log.
/// </summary>
internal sealed class RedactionAuditPaneViewModel : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly OutgoingCopyActions _outgoing;
    private readonly ToastService _toastService;
    private readonly IRedactionAuditHost _host;

    private IReadOnlyList<RedactionAuditRow> _all = [];
    private (int, int) _checkedRevision;

    public RedactionAuditPaneViewModel(
        ILogger logger,
        PdfDocumentService documentService,
        OutgoingCopyActions outgoing,
        ToastService toastService,
        IRedactionAuditHost host,
        DocumentLifecycle lifecycle,
        IUiThread uiThread)
    {
        _logger = logger;
        _documentService = documentService;
        _outgoing = outgoing;
        _toastService = toastService;
        _host = host;
        Work = new PaneWork(uiThread);
        Work.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PaneWork.IsBusy))
                this.RaisePropertyChanged(nameof(WasStopped));
        };
        lifecycle.Closing += (_, _) =>
        {
            Work.Abandon();
            Show(null);
            OnlyWithFindings = false;
            ShowsReadText = false;
            MarksGuesses = false;
        };

        // Not awaited by the command: it would be disabled until the check ends.
        CheckCommand = ReactiveCommand.Create(() => { _ = CheckAsync(); });
        StopCommand = ReactiveCommand.Create(Work.Stop);
        PreviousCommand = ReactiveCommand.Create(() => Step(-1));
        NextCommand = ReactiveCommand.Create(() => Step(1));
    }

    /// <summary>Check the document again.</summary>
    public ReactiveCommand<Unit, Unit> CheckCommand { get; }

    public ReactiveCommand<Unit, Unit> StopCommand { get; }

    /// <summary>Go to the one above that has a place.</summary>
    public ReactiveCommand<Unit, Unit> PreviousCommand { get; }

    /// <summary>Go to the one below that has a place.</summary>
    public ReactiveCommand<Unit, Unit> NextCommand { get; }

    /// <summary>The check that is running.</summary>
    public PaneWork Work { get; }

    // ── What the pane shows ───────────────────────────────────────────

    private IReadOnlyList<RedactionAuditRow> _rows = [];

    public IReadOnlyList<RedactionAuditRow> Rows
    {
        get => _rows;
        private set
        {
            this.RaiseAndSetIfChanged(ref _rows, value);
            this.RaisePropertyChanged(nameof(HasRows));
            this.RaisePropertyChanged(nameof(CanStep));
        }
    }

    public bool HasRows => Rows.Count > 0;

    private bool _hasResult;

    /// <summary>The document has been checked.</summary>
    public bool HasResult
    {
        get => _hasResult;
        private set => this.RaiseAndSetIfChanged(ref _hasResult, value);
    }

    /// <summary>There is no list, because the check was stopped or failed.</summary>
    public bool WasStopped => !HasResult && !Work.IsBusy;

    private int BoxCount => _all.Count(r => r.HasResult);

    public bool HasNoBoxes => HasResult && BoxCount == 0;

    /// <summary>How many boxes and marks the document has, hidden ones included.</summary>
    public string CountText => BoxCount == 0 ? string.Empty : BoxCount.ToString(CultureInfo.CurrentCulture);

    private string? _notes;

    /// <summary>What could not be read in full; null when everything was.</summary>
    public string? Notes
    {
        get => _notes;
        private set => this.RaiseAndSetIfChanged(ref _notes, value);
    }

    private bool _isOutOfDate;

    /// <summary>The document was changed or saved after it was checked, so boxes may have moved or gone.</summary>
    public bool IsOutOfDate
    {
        get => _isOutOfDate;
        private set => this.RaiseAndSetIfChanged(ref _isOutOfDate, value);
    }

    private bool _onlyWithFindings;

    /// <summary>Leave out the boxes under which nothing was recovered. Some files draw thousands of dark shapes.</summary>
    public bool OnlyWithFindings
    {
        get => _onlyWithFindings;
        set
        {
            if (value == _onlyWithFindings)
                return;
            this.RaiseAndSetIfChanged(ref _onlyWithFindings, value);
            ShowRows();
        }
    }

    /// <summary>There are boxes to leave out.</summary>
    public bool CanFilter => _all.Any(r => r.IsNothing);

    // ── The check ─────────────────────────────────────────────────────

    /// <summary>Check the document as it is now, unsaved changes and typed text included.</summary>
    internal async Task CheckAsync()
    {
        if (Work.IsBusy || _documentService.GetCurrentDocument() == null)
            return;

        var work = Work.Begin();
        Show(null);
        try
        {
            await _outgoing.FinishTyping();
            var revision = _host.ContentRevision;
            using var copy = await _outgoing.PrepareAsync(MarkedAreasDecision.Keep);
            if (!Work.IsCurrent(work))
                return;
            var read = ReaderOf(copy!);
            var path = _documentService.CurrentFilePath;
            var progress = Work.ProgressOf(work);
            var (rows, notes) = await Task.Run(() => Check(read, path, progress, work.Token), work.Token);
            if (!Work.IsCurrent(work))
                return;
            _checkedRevision = revision;
            Show(rows, notes);
            _logger.LogInformation("Redactions reviewed: {Boxes} box(es) or mark(s), {Rows} row(s)", BoxCount, rows.Count);
        }
        catch (OperationCanceledException)
        {
            // The user stopped it, or closed the document.
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            // Not the message: it can quote the document, and what a redaction hides must not reach the log.
            _logger.LogError("The check of the redactions failed: {Kind}\n{Where}", ex.GetType().Name, ex.StackTrace);
            if (Work.IsCurrent(work))
                _toastService.ShowError(Strings.RedactionAudit_CheckFailed, ex.Message);
        }
#pragma warning restore CA1031
        finally
        {
            Work.End(work);
        }
    }

    /// <summary>
    /// The PDF to check: the file itself where the document has no unsaved edits, because writing the document out
    /// would leave behind the leftovers in the file that the check looks for.
    /// </summary>
    private Func<PdfDocument> ReaderOf(OutgoingCopy copy)
    {
        if (_documentService.CurrentFilePath is { } path && File.Exists(path)
            && ReferenceEquals(copy.Document, copy.Original)
            && _documentService is { ReadsCurrentFile: true, XfaLayout: null } && !_host.HasUnsavedEdits)
        {
            var password = _documentService.CurrentUserPassword;
            return () => PdfDocumentService.OpenCurrent(path, password);
        }
        var bytes = copy.Bytes();
        return () => PdfDocument.Open(bytes());
    }

    private static (IReadOnlyList<RedactionAuditRow> Rows, string? Notes) Check(
        Func<PdfDocument> read, string? path, IProgress<int> progress, CancellationToken cancellationToken)
    {
        using var document = read();
        // Earlier versions are only in the file, never in a document written out again.
        byte[]? file = null;
        try { file = path == null ? null : File.ReadAllBytes(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the scanner reports them as not checked */ }
        var report = RecoveryScanner.ScanInto(
            document, new RecoveryReportBuilder(), cancellationToken, dictionary: null, file,
            new RecoveryScanOptions { Progress = progress, UseOwnWords = true, DrawPage = ScanPictures.Draw }).Build();
        return (RedactionAuditRow.From(report), RedactionAuditWords.Incomplete(report.ChannelsSkipped.Keys));
    }

    private void Show(IReadOnlyList<RedactionAuditRow>? rows, string? notes = null)
    {
        foreach (var row in _all)
            if (row.Guesses is { } old) old.Updated -= OnGuessesChanged;
        _all = rows ?? [];
        foreach (var row in _all)
            if (row.Guesses is { } guesses) guesses.Updated += OnGuessesChanged;
        Notes = notes;
        HasResult = rows != null;
        ShowRows();
        this.RaisePropertyChanged(nameof(HasNoBoxes));
        this.RaisePropertyChanged(nameof(CountText));
        this.RaisePropertyChanged(nameof(CanFilter));
        this.RaisePropertyChanged(nameof(HasReadText));
        this.RaisePropertyChanged(nameof(HasGuesses));
        this.RaisePropertyChanged(nameof(WasStopped));
        IsOutOfDate = false;
        // An edit while the check was running is not in the list.
        DocumentMayHaveChanged();
    }

    private void ShowRows()
    {
        SetSelected(null);
        if (!OnlyWithFindings)
        {
            Rows = _all;
            ShowNotes();
            return;
        }
        var boxes = _all.Where(r => r is { HasResult: true, IsNothing: false }).Select(r => r.Under(null));
        Rows = [.. RedactionAuditRow.Group(Strings.RedactionAudit_BoxesTitle, boxes), .. _all.Where(r => !r.HasResult)];
        ShowNotes();
    }

    /// <summary>The document or its undo steps changed.</summary>
    internal void DocumentMayHaveChanged()
    {
        if (HasResult && !IsOutOfDate && _host.ContentRevision != _checkedRevision)
            IsOutOfDate = true;
    }

    // ── Going from one to the next ────────────────────────────────────

    private RedactionAuditRow? _selected;

    /// <summary>The chosen row. Choosing one goes to its page and brings its place into view.</summary>
    public RedactionAuditRow? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(value, _selected))
                return;
            SetSelected(value);
            RevealSelected();
        }
    }

    /// <summary>The place that the viewer marks; null when there is nothing to outline.</summary>
    public PdfPageRect? SelectedArea => _selected?.Area;

    /// <summary>There is a row with a place to go to.</summary>
    public bool CanStep => Rows.Any(r => r.PageNumber != null);

    /// <summary>"3 of 12": which of the rows with a place is chosen.</summary>
    public string PositionText
    {
        get
        {
            if (_selected?.PageNumber == null)
                return string.Empty;
            var places = Places();
            return RedactionAuditWords.Position(places.IndexOf(_selected) + 1, places.Count);
        }
    }

    /// <summary>The viewer should scroll this place into view.</summary>
    public event EventHandler<PdfPageRect>? RevealRequested;

    /// <summary>Go to the chosen one, also when it is chosen already and the reader has scrolled away.</summary>
    public void RevealSelected()
    {
        if (_selected is not { PageNumber: { } page } || page > _documentService.PageCount)
            return;
        _host.JumpToPage(page - 1);
        if (SelectedArea is { } area)
            RevealRequested?.Invoke(this, area);
    }

    private List<RedactionAuditRow> Places() => Rows.Where(r => r.PageNumber != null).ToList();

    /// <summary>From a row without a place, on to the nearest one in that direction. After the last comes the first.</summary>
    private void Step(int direction)
    {
        var rows = Rows;
        if (!CanStep)
            return;
        var at = _selected == null ? direction > 0 ? -1 : rows.Count : rows.ToList().IndexOf(_selected);
        do
            at = (at + direction + rows.Count) % rows.Count;
        while (rows[at].PageNumber == null);
        if (ReferenceEquals(rows[at], _selected))
            RevealSelected();
        else
            Selected = rows[at];
    }

    private void SetSelected(RedactionAuditRow? row)
    {
        _selected = row;
        this.RaisePropertyChanged(nameof(Selected));
        this.RaisePropertyChanged(nameof(SelectedArea));
        this.RaisePropertyChanged(nameof(PositionText));
        this.RaisePropertyChanged(nameof(SelectedGuesses));
        ShowNotes();
    }

    // ── On the page ──────────────────────────────────────────────────

    private bool _showsReadText;
    private bool _marksGuesses;
    private ILookup<int, PageMarkNote> _notesOnPages = Enumerable.Empty<PageMarkNote>().ToLookup(n => n.Area.PageNumber);

    /// <summary>Some text was read, so there is something to show in the boxes.</summary>
    public bool HasReadText => _all.Any(r => r.ReadText != null);

    /// <summary>Some boxes have words that fit.</summary>
    public bool HasGuesses => _all.Any(r => r.Guesses != null);

    /// <summary>Show the text that was read in its boxes on the page. The document stays as it is.</summary>
    public bool ShowsReadText
    {
        get => _showsReadText;
        set
        {
            if (value == _showsReadText)
                return;
            this.RaiseAndSetIfChanged(ref _showsReadText, value);
            ShowNotes();
        }
    }

    /// <summary>Show at every box how many words fit. The chosen box always says so.</summary>
    public bool MarksGuesses
    {
        get => _marksGuesses;
        set
        {
            if (value == _marksGuesses)
                return;
            this.RaiseAndSetIfChanged(ref _marksGuesses, value);
            ShowNotes();
        }
    }

    /// <summary>The guesses for the chosen box; null when it has none.</summary>
    public RedactionGuessList? SelectedGuesses => _selected?.Guesses;

    /// <summary>What <see cref="NotesOn"/> gives is another.</summary>
    public event EventHandler? NotesChanged;

    /// <summary>What to show at the boxes of a page, 1-based.</summary>
    public IReadOnlyList<PageMarkNote> NotesOn(int pageNumber) => [.. _notesOnPages[pageNumber]];

    /// <summary>The tag of a box was pressed: choose the box, which opens its guesses.</summary>
    public void OpenNote(PageMarkNote note)
    {
        if (note.Key is RedactionAuditRow row && Rows.Contains(row))
            SetSelected(row);
    }

    private void OnGuessesChanged(object? sender, EventArgs e) => ShowNotes();

    private void ShowNotes()
    {
        _notesOnPages = Rows.Select(NoteFor).OfType<PageMarkNote>().ToLookup(n => n.Area.PageNumber);
        NotesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Read text goes into the box. A guess doesn't, unless the reader tries one out there.</summary>
    private PageMarkNote? NoteFor(RedactionAuditRow row)
    {
        if (row is not { HasResult: true, Area: { } area })
            return null;
        if (row.ReadText is { } text && ShowsReadText)
            return new PageMarkNote(area, PageMarkNoteKind.Read, text, row.Text, row);
        // Nobody sees a white box on the page, so its edges show while the pane is open.
        if (row.IsWhiteBox)
            return new PageMarkNote(area, PageMarkNoteKind.Outline, string.Empty, row.Title, row);
        if (row.ReadText != null)
            return null;
        if (row.Guesses is not { } guesses)
            return null;
        var isSelected = ReferenceEquals(row, _selected);
        if (isSelected && guesses.Chosen is { } tried)
            return new PageMarkNote(area, PageMarkNoteKind.Trial, tried.WordText, Strings.RedactionAudit_GuessToolTip, row);
        return MarksGuesses || isSelected || guesses.Pick != null
            ? new PageMarkNote(area, PageMarkNoteKind.Tag, guesses.Pick?.WordText ?? guesses.TagText, Strings.RedactionAudit_GuessToolTip, row)
            : null;
    }
}
