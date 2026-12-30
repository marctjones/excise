using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Core.Document;
using Excise.Core.Document.Signing;
using Excise.HiddenContent;
using Excise.Objects.Encryption;
using Excise.Objects.IO;
using Excise.Redaction.HiddenContent;
using Excise.Rendering.Verification;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The sidebar's Hidden Content pane (#2687): what the whole document holds and does not show. Choosing a finding
/// goes to it, hidden text can be marked for redaction, and Save Cleaned Copy writes a new file without the ticked
/// kinds (#2688). Both the check and the cleaning run in the background on a copy, and can be stopped.
/// </summary>
internal sealed class HiddenContentPaneViewModel : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly OutgoingCopyActions _outgoing;
    private readonly IFilePicker _filePicker;
    private readonly IUserDialogService _dialogService;
    private readonly ToastService _toastService;
    private readonly IHiddenContentHost _host;
    private readonly IUiThread _uiThread;

    /// <summary>What the user ticked or unticked, kept when the document is checked again.</summary>
    private readonly Dictionary<HiddenContentChoice, bool> _ticks = [];

    private CancellationTokenSource? _work;
    private (int, int) _checkedRevision;

    public HiddenContentPaneViewModel(
        ILogger logger,
        PdfDocumentService documentService,
        OutgoingCopyActions outgoing,
        IFilePicker filePicker,
        IUserDialogService dialogService,
        ToastService toastService,
        IHiddenContentHost host,
        DocumentLifecycle lifecycle,
        IUiThread uiThread)
    {
        _logger = logger;
        _documentService = documentService;
        _outgoing = outgoing;
        _filePicker = filePicker;
        _dialogService = dialogService;
        _toastService = toastService;
        _host = host;
        _uiThread = uiThread;
        lifecycle.Closing += (_, _) => Clear();

        // Not awaited by the commands: they would be disabled until the work ends.
        CheckCommand = ReactiveCommand.Create(() => { _ = CheckAsync(); });
        SaveCleanedCopyCommand = ReactiveCommand.Create(() => { _ = SaveCleanedCopyAsync(); });
        StopCommand = ReactiveCommand.Create(() => _work?.Cancel());
        NextPlaceCommand = ReactiveCommand.Create(NextPlace);
        MarkCommand = ReactiveCommand.Create(MarkSelected);
        MarkAllCoveredCommand = ReactiveCommand.Create(MarkAllCovered);
        ToggleSelectedCommand = ReactiveCommand.Create(ToggleSelected);
    }

    /// <summary>Check the document again.</summary>
    public ReactiveCommand<Unit, Unit> CheckCommand { get; }

    /// <summary>Stop the check, or the cleaning, that is running.</summary>
    public ReactiveCommand<Unit, Unit> StopCommand { get; }

    /// <summary>Go to the next place of a finding that has several.</summary>
    public ReactiveCommand<Unit, Unit> NextPlaceCommand { get; }

    /// <summary>Mark the chosen text for redaction, everywhere it was found.</summary>
    public ReactiveCommand<Unit, Unit> MarkCommand { get; }

    /// <summary>Mark all covered text for redaction.</summary>
    public ReactiveCommand<Unit, Unit> MarkAllCoveredCommand { get; }

    /// <summary>Tick or untick the chosen kind.</summary>
    public ReactiveCommand<Unit, Unit> ToggleSelectedCommand { get; }

    public ReactiveCommand<Unit, Unit> SaveCleanedCopyCommand { get; }

    // ── What the pane shows ───────────────────────────────────────────

    private IReadOnlyList<HiddenContentRow> _rows = [];

    /// <summary>The findings by kind, each kind's row above its findings.</summary>
    public IReadOnlyList<HiddenContentRow> Rows
    {
        get => _rows;
        private set => this.RaiseAndSetIfChanged(ref _rows, value);
    }

    private bool _hasResult;

    /// <summary>The document has been checked.</summary>
    public bool HasResult
    {
        get => _hasResult;
        private set
        {
            this.RaiseAndSetIfChanged(ref _hasResult, value);
            this.RaisePropertyChanged(nameof(FoundNothing));
            this.RaisePropertyChanged(nameof(WasStopped));
        }
    }

    public bool HasFindings => Rows.Count > 0;

    public bool FoundNothing => HasResult && !HasFindings;

    /// <summary>There is no list, because the check was stopped or failed.</summary>
    public bool WasStopped => !HasResult && !IsBusy;

    /// <summary>How many findings there are.</summary>
    public string CountText =>
        HasFindings ? Rows.Count(r => r is HiddenContentFindingRow).ToString(CultureInfo.CurrentCulture) : string.Empty;

    private string? _notes;

    /// <summary>What could not be checked; null when everything was.</summary>
    public string? Notes
    {
        get => _notes;
        private set => this.RaiseAndSetIfChanged(ref _notes, value);
    }

    private bool _isOutOfDate;

    /// <summary>The document was changed or saved after it was checked, so findings may have moved or gone.</summary>
    public bool IsOutOfDate
    {
        get => _isOutOfDate;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isOutOfDate, value);
            this.RaisePropertyChanged(nameof(CanMark));
            this.RaisePropertyChanged(nameof(CanMarkAll));
        }
    }

    // ── Work in the background ────────────────────────────────────────

    /// <summary>A check or a cleaning is running.</summary>
    public bool IsBusy => _work != null;

    private string _progressText = string.Empty;

    public string ProgressText
    {
        get => _progressText;
        private set => this.RaiseAndSetIfChanged(ref _progressText, value);
    }

    private int _progressPercent;

    public int ProgressPercent
    {
        get => _progressPercent;
        private set => this.RaiseAndSetIfChanged(ref _progressPercent, value);
    }

    private CancellationTokenSource Begin(string text)
    {
        var work = new CancellationTokenSource();
        ProgressText = text;
        ProgressPercent = 0;
        SetWork(work);
        return work;
    }

    /// <summary>The document it worked on may have been closed meanwhile, and then the pane is no longer its own.</summary>
    private void End(CancellationTokenSource work)
    {
        if (IsCurrent(work))
            SetWork(null);
        work.Dispose();
    }

    private bool IsCurrent(CancellationTokenSource work) => ReferenceEquals(work, _work);

    private void SetWork(CancellationTokenSource? work)
    {
        _work = work;
        this.RaisePropertyChanged(nameof(IsBusy));
        this.RaisePropertyChanged(nameof(WasStopped));
        this.RaisePropertyChanged(nameof(CanSave));
    }

    private Progress ProgressOf(CancellationTokenSource work) => new(percent => _uiThread.Post(() =>
    {
        if (IsCurrent(work))
            ProgressPercent = percent;
    }));

    /// <summary>Tells the window when the percentage changes, not at every page of a long document.</summary>
    private sealed class Progress(Action<int> report) : IProgress<HiddenContentProgress>
    {
        private int _last;

        public void Report(HiddenContentProgress value)
        {
            var percent = value.PageCount == 0 ? 100 : (int)(100L * value.PagesDone / value.PageCount);
            if (percent == _last)
                return;
            _last = percent;
            report(percent);
        }
    }

    // ── The check ─────────────────────────────────────────────────────

    /// <summary>Check the document as it is now, unsaved changes and typed text included.</summary>
    internal async Task CheckAsync()
    {
        if (IsBusy || _documentService.GetCurrentDocument() == null)
            return;

        await _outgoing.FinishTyping();
        var revision = _host.ContentRevision;
        ShowReport(null);
        var work = Begin(Strings.CheckingTheDocument);
        try
        {
            using var copy = await _outgoing.PrepareAsync(MarkedAreasDecision.Keep);
            var read = copy!.Bytes();
            var progress = ProgressOf(work);
            var report = await Task.Run(() => HiddenContentCleaner.Check(read(), progress, work.Token, ScanPictures.Draw), work.Token);
            if (!IsCurrent(work))
                return;
            _checkedRevision = revision;
            ShowReport(report);
            _logger.LogInformation("Hidden content: {Count} finding(s)", report.Findings.Count);
        }
        catch (OperationCanceledException)
        {
            // The user stopped it, or closed the document.
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "The check for hidden content failed");
            if (IsCurrent(work))
                _toastService.ShowError(Strings.CouldNotCheckForHiddenContent, ex.Message);
        }
#pragma warning restore CA1031
        finally
        {
            End(work);
        }
    }

    private void ShowReport(HiddenContentReport? report)
    {
        SetSelected(null);
        Rows = report == null ? [] : RowsOf(report);
        Notes = report == null ? null : NotesOf(report);
        this.RaisePropertyChanged(nameof(HasFindings));
        this.RaisePropertyChanged(nameof(CountText));
        HasResult = report != null;
        IsOutOfDate = false;
        this.RaisePropertyChanged(nameof(CanSave));
        // An edit while the check was running is not in the list.
        DocumentMayHaveChanged();
    }

    private List<HiddenContentRow> RowsOf(HiddenContentReport report)
    {
        var rows = new List<HiddenContentRow>();
        HiddenContentGroup? group = null;
        // Covered text (no choice) comes first in its group; the scan orders the rest by group and page.
        foreach (var kind in report.Findings
            .GroupBy(f => (f.Group, Choice: HiddenContentChoices.For(f)))
            .OrderBy(k => k.Key.Group).ThenBy(k => k.Key.Choice is { } choice ? (int)choice : -1))
        {
            var choice = kind.Key.Choice;
            rows.Add(new HiddenContentKindRow(
                choice, kind.Key.Group == group ? null : HiddenContentWords.Title(kind.Key.Group), kind.Count(),
                choice is { } c && _ticks.GetValueOrDefault(c, HiddenContentChoices.IsTickedAtFirst(c)), OnTickChanged));
            rows.AddRange(kind.Select(f => new HiddenContentFindingRow(f)));
            group = kind.Key.Group;
        }
        return rows;
    }

    private static string? NotesOf(HiddenContentReport report)
    {
        var notes = new List<string>();
        if (report.PagesNotFullyChecked is { Count: > 0 } pages)
        {
            const int most = 10;
            var list = FirstPages(pages, most);
            notes.Add(UiText.Plural(nameof(Strings.ThesePagesCouldNotBeRead_Other), pages.Count, list));
        }
        if (!report.IsFileFullyChecked)
            notes.Add(Strings.TheFileIsDamagedItsAttachments);
        if (report.UncheckedDrawing is { Count: > 0 } skipped)
        {
            const int most = 10;
            var list = FirstPages(skipped, most);
            notes.Add(UiText.Plural(nameof(Strings.ThesePagesDrawTextInA_Other), skipped.Count, list));
        }
        return notes.Count == 0 ? null : string.Join(Environment.NewLine, notes);
    }

    private static string FirstPages(IReadOnlyList<int> pages, int most)
    {
        var list = string.Join(", ", pages.Take(most));
        return pages.Count > most ? UiText.Format(Strings.AndMore, list, pages.Count - most) : list;
    }

    /// <summary>The document or its undo steps changed.</summary>
    internal void DocumentMayHaveChanged()
    {
        if (HasResult && !IsOutOfDate && _host.ContentRevision != _checkedRevision)
            IsOutOfDate = true;
    }

    private void Clear()
    {
        _work?.Cancel();
        SetWork(null);
        _ticks.Clear();
        ShowReport(null);
    }

    // ── Going to a finding ────────────────────────────────────────────

    private HiddenContentRow? _selected;
    private int _placeIndex;

    /// <summary>The chosen row. Choosing a finding goes to its page and brings its place into view.</summary>
    public HiddenContentRow? Selected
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

    private HiddenContentFindingRow? Finding => _selected as HiddenContentFindingRow;

    /// <summary>The place of the chosen finding that the viewer marks; null when there is nothing to outline.</summary>
    public PdfPageRect? SelectedArea => Finding is { Places.Count: > 0 } finding ? finding.Places[_placeIndex].Area : null;

    /// <summary>The chosen finding is in several places.</summary>
    public bool HasSeveralPlaces => Finding is { Places.Count: > 1 };

    public string PlaceText => Finding is { } finding && HasSeveralPlaces
        ? UiText.Format(Strings.PagePlaceOf, finding.Places[_placeIndex].PageNumber, _placeIndex + 1, finding.Places.Count)
        : string.Empty;

    /// <summary>All the words of the scanned page the viewer is taken to; null when the finding has none of its own there.</summary>
    public string? PlaceWords => Finding is { Places.Count: > 0 } finding ? finding.Places[_placeIndex].Text : null;

    public string PlaceWordsTitle => PlaceWords == null
        ? string.Empty : UiText.Format(Strings.HiddenWordsOfPage, Finding!.Places[_placeIndex].PageNumber);

    /// <summary>The viewer should scroll this place into view.</summary>
    public event EventHandler<PdfPageRect>? RevealRequested;

    /// <summary>Go to the chosen finding, also when it is chosen already and the reader has scrolled away.</summary>
    public void RevealSelected()
    {
        if (Finding is not { Places.Count: > 0 } finding)
            return;
        var place = finding.Places[_placeIndex];
        if (place.PageNumber > _documentService.PageCount)
            return;
        _host.JumpToPage(place.PageNumber - 1);
        if (place.Area is { } area)
            RevealRequested?.Invoke(this, area);
    }

    private void NextPlace()
    {
        if (Finding is not { } finding || !HasSeveralPlaces)
            return;
        _placeIndex = (_placeIndex + 1) % finding.Places.Count;
        RaisePlace();
        RevealSelected();
    }

    private void SetSelected(HiddenContentRow? row)
    {
        _selected = row;
        _placeIndex = 0;
        this.RaisePropertyChanged(nameof(Selected));
        this.RaisePropertyChanged(nameof(HasSeveralPlaces));
        this.RaisePropertyChanged(nameof(CanMark));
        this.RaisePropertyChanged(nameof(HasActions));
        RaisePlace();
    }

    private void RaisePlace()
    {
        this.RaisePropertyChanged(nameof(PlaceText));
        this.RaisePropertyChanged(nameof(PlaceWords));
        this.RaisePropertyChanged(nameof(PlaceWordsTitle));
        this.RaisePropertyChanged(nameof(SelectedArea));
    }

    // ── Marking for redaction ─────────────────────────────────────────

    /// <summary>The chosen finding is text that can be marked. Not from an old list: its places may have moved.</summary>
    public bool CanMark => !IsOutOfDate && Finding is { CanMark: true };

    public bool CanMarkAll => !IsOutOfDate;

    /// <summary>There is something to do with the chosen finding.</summary>
    public bool HasActions => HasSeveralPlaces || PlaceWords != null || Finding is { CanMark: true };

    private void MarkSelected()
    {
        if (CanMark && Finding is { } finding)
            Mark([finding]);
    }

    private void MarkAllCovered()
    {
        if (CanMarkAll)
            Mark(Rows.OfType<HiddenContentFindingRow>().Where(r => r.Kind == HiddenContentKind.CoveredText));
    }

    private void Mark(IEnumerable<HiddenContentFindingRow> findings)
    {
        var places = findings.Where(f => f.CanMark)
            .SelectMany(f => f.Places.Where(p => p.Area != null).Select(p => (p.Area!.Value, f.Text ?? string.Empty)))
            .ToList();
        if (_host.MarkForRedaction(places) is not { } added)
            return;
        if (added == 0)
            _toastService.ShowInfo(Strings.AlreadyMarkedForRedaction);
        else
            _toastService.ShowSuccess(
                UiText.Plural(nameof(Strings.AreasMarkedForRedaction_Other), added),
                Strings.NothingIsRemovedUntilYouChoose);
    }

    // ── Saving a cleaned copy (#2688) ─────────────────────────────────

    /// <summary>Something is ticked, and nothing is running.</summary>
    public bool CanSave => !IsBusy && Ticked().Any();

    private IEnumerable<HiddenContentChoice> Ticked() =>
        Rows.OfType<HiddenContentKindRow>().Where(r => r.IsTicked).Select(r => r.Choice!.Value);

    private void OnTickChanged(HiddenContentKindRow row)
    {
        _ticks[row.Choice!.Value] = row.IsTicked;
        this.RaisePropertyChanged(nameof(CanSave));
    }

    private void ToggleSelected()
    {
        if (_selected is HiddenContentKindRow kind)
            kind.IsTicked = !kind.IsTicked;
    }

    /// <summary>Ask where, then write a copy without the ticked kinds. The open document and its file stay as they are.</summary>
    internal async Task SaveCleanedCopyAsync()
    {
        if (!CanSave || !_host.EnsureDocumentPermission(DocumentAction.ModifyContents, Strings.RemovingHiddenContent))
            return;

        var choices = Ticked().ToHashSet();
        CancellationTokenSource? work = null;
        try
        {
            var decision = await _outgoing.AskAsync();
            if (decision == MarkedAreasDecision.Cancel)
                return;
            var source = _documentService.CurrentFilePath;
            var path = await _outgoing.PickNewFileAsync(() => _filePicker.SaveFileAsync(new SaveFileRequest
            {
                Title = Strings.SaveCleanedCopy2,
                DefaultExtension = "pdf",
                SuggestedFileName = SuggestedName(source),
                SuggestedStartDirectory = FormFieldActions.SuggestedStartDirectoryOf(source ?? string.Empty),
                Filters = [FilePickerFilters.Pdf],
            }));
            if (path == null || IsBusy)
                return;

            work = Begin(Strings.MakingTheCleanedCopy);
            using var copy = await _outgoing.PrepareAsync(decision);
            if (copy == null)
                return;
            var read = copy.Bytes();
            var encryption = copy.Encryption;
            var progress = ProgressOf(work);
            var cleaned = await Task.Run(() =>
            {
                var result = HiddenContentCleaner.Clean(read(), choices, encryption, progress, work.Token, ScanPictures.Draw);
                work.Token.ThrowIfCancellationRequested();
                AtomicFileReplace.Write(path, stream => stream.Write(result.Bytes));
                return result;
            }, work.Token);
            _logger.LogInformation("Saved a cleaned copy to {Path}", path);
            var certification = CertificationStripper.Describe(copy.Original.CertificationRemovals).ToList();
            End(work);
            work = null;

            await _outgoing.ReportAsync(copy, path);
            await _dialogService.ShowMessageAsync(Strings.CleanedCopySaved, ResultMessage(path, cleaned, certification));
            _toastService.ShowSuccess(Strings.CleanedCopySaved2, Path.GetFileName(path),
                ToastService.ToastAction.Open(path, _host.OpenSavedFileAsync));
        }
        catch (OperationCanceledException)
        {
            _toastService.ShowInfo(Strings.StoppedNoCopyWasSaved);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save a cleaned copy");
            _toastService.ShowError(Strings.TheCleanedCopyWasNotSaved, ex.Message);
        }
#pragma warning restore CA1031
        finally
        {
            if (work != null)
                End(work);
        }
    }

    internal static string SuggestedName(string? path) =>
        (string.IsNullOrWhiteSpace(path) ? "document" : Path.GetFileNameWithoutExtension(path)) + "_cleaned.pdf";

    /// <summary>What was removed and what is still there. It never says that the file is clean: not everything can be checked.</summary>
    internal static string ResultMessage(string path, CleanedCopy cleaned, IReadOnlyList<string> certification)
    {
        var text = new StringBuilder();
        text.AppendLine(UiText.Format(Strings.SavedTo, path));

        Section(Strings.Removed3, cleaned.Removals.Where(r => r.Found > r.Left)
            .Select(r => $"{HiddenContentWords.FullTitle(r.Choice)}: {r.Found - r.Left}"));

        var still = cleaned.StillThere.Findings.Select(HiddenContentChoices.For)
            .GroupBy(c => c).OrderBy(g => g.Key is { } choice ? (int)choice : -1);
        Section(Strings.StillInTheCopy, still.Select(g => $"{HiddenContentWords.FullTitle(g.Key)}: {g.Count()}"
            + (g.Key == null ? (" " + Strings.MarkItForRedactionToRemove)
                : cleaned.Removals.Any(r => r.Choice == g.Key) ? (" " + Strings.CouldNotBeRemoved) : "")));

        const int most = 8;
        Section(Strings.CouldNotBeRemoved2, cleaned.NotRemoved.Take(most).Select(r => $"{Capital(r.Carrier)}: {r.RefusedReason}")
            .Concat(cleaned.NotRemoved.Count > most ? [UiText.Format(Strings.AndMore2, cleaned.NotRemoved.Count - most)] : []));

        if (cleaned.SignaturesRemoved > 0)
            Paragraph(SignatureText.RemovedFromCopy(cleaned.SignaturesRemoved));
        foreach (var line in certification)
            Paragraph(line);
        if (NotesOf(cleaned.StillThere) is { } notes)
            Paragraph(notes);
        Paragraph(Strings.TextInsidePicturesWasNotChecked);
        return text.ToString().TrimEnd();

        void Section(string title, IEnumerable<string> lines)
        {
            var list = lines.ToList();
            if (list.Count == 0)
                return;
            Paragraph(title + ":");
            foreach (var line in list)
                text.AppendLine(CultureInfo.CurrentCulture, $"• {line}");
        }

        void Paragraph(string line) => text.AppendLine().AppendLine(line);
    }

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];
}
