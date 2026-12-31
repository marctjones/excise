using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.Services.Recovery;
using Excise.App.SingleView;
using Excise.Signatures;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

internal sealed record DocumentOpenTiming(
    string FilePath,
    int PageCount,
    long DocumentInstancesLoadedElapsedMs,
    long FirstPageVisibleElapsedMs,
    long ThumbnailPlaceholdersReadyElapsedMs,
    long OutlineReadyElapsedMs,
    long SearchIndexStartedElapsedMs,
    long TotalLoadElapsedMs);

/// <summary>
/// Loading a file into this window (#2814): replace the open document, restore the reader's place, and
/// report a failed open. The features that show something of the document follow
/// <see cref="DocumentLifecycle"/>, so this does not know them.
/// </summary>
internal sealed class DocumentLoadActions : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly OpenDocument _document;
    private readonly PdfDocumentService _documentService;
    private readonly DocumentAcquirer _acquirer;
    private readonly PageTool _tool;
    private readonly DocumentOutline _outline;
    private readonly DocumentThumbnails _thumbnails;
    private readonly DocumentTextIndexSession _textIndex;
    private readonly AnnotationInventory _annotations;
    private readonly DocumentAttachmentsViewModel _attachments;
    private readonly PageNavigationViewModel _navigation;
    private readonly ViewRotationActions _viewTurn;
    private readonly ReadingPlaceActions _readingPlace;
    private readonly EditingStateIndicators _editingState;
    private readonly WriteBackActions _writeBack;
    private readonly RecentFilesList _recentFiles;
    private readonly DocumentLifecycle _lifecycle;
    private readonly IDocumentLoadHost _host;
    private DocumentOpenTiming? _lastTiming;

    internal DocumentLoadActions(
        ILogger logger,
        OpenDocument document,
        PdfDocumentService documentService,
        DocumentAcquirer acquirer,
        PageTool tool,
        DocumentOutline outline,
        DocumentThumbnails thumbnails,
        DocumentTextIndexSession textIndex,
        AnnotationInventory annotations,
        DocumentAttachmentsViewModel attachments,
        PageNavigationViewModel navigation,
        ViewRotationActions viewTurn,
        ReadingPlaceActions readingPlace,
        EditingStateIndicators editingState,
        WriteBackActions writeBack,
        RecentFilesList recentFiles,
        DocumentLifecycle lifecycle,
        IDocumentLoadHost host)
    {
        _logger = logger;
        _document = document;
        _documentService = documentService;
        _acquirer = acquirer;
        _tool = tool;
        _outline = outline;
        _thumbnails = thumbnails;
        _textIndex = textIndex;
        _annotations = annotations;
        _attachments = attachments;
        _navigation = navigation;
        _viewTurn = viewTurn;
        _readingPlace = readingPlace;
        _editingState = editingState;
        _writeBack = writeBack;
        _recentFiles = recentFiles;
        _lifecycle = lifecycle;
        _host = host;
    }

    /// <summary>How long the last open took, stage by stage; null while one is under way.</summary>
    public DocumentOpenTiming? LastTiming
    {
        get => _lastTiming;
        private set => this.RaiseAndSetIfChanged(ref _lastTiming, value);
    }

    private sealed class DocumentOpenStageTimings
    {
        public long DocumentInstancesLoadedElapsedMs { get; set; }
        public long FirstPageVisibleElapsedMs { get; set; }
        public long ThumbnailPlaceholdersReadyElapsedMs { get; set; }
        public long OutlineReadyElapsedMs { get; set; }
        public long SearchIndexStartedElapsedMs { get; set; }
    }

    /// <param name="recovered">The unsaved work a crash left behind, to put back over the file (#2664).</param>
    internal async Task LoadDocumentAsync(string filePath, RecoveredWork? recovered = null)
    {
        DocumentAcquirer.ValidatePath(filePath);

        _logger.LogInformation(">>> STEP 1: LoadDocumentAsync START for: {FilePath}", filePath);
        var stopwatch = Stopwatch.StartNew();
        var timings = new DocumentOpenStageTimings();
        var previousImage = _document.Image;
        _document.Image = null;

        try
        {
            PrepareDocumentOpen(filePath);
            var pdfPath = await _document.ResolveWorkingPdfAsync(filePath);
            _logger.LogInformation(">>> STEP 5: Loading Excise.Core document");
            _document.Pdf = recovered == null
                ? await _acquirer.AcquireAsync(pdfPath, status => _host.OperationStatus = status, _document.Image?.TakeDocument())
                : await _acquirer.AcquireRecoveredAsync(recovered);
            timings.DocumentInstancesLoadedElapsedMs = stopwatch.ElapsedMilliseconds;

            await ActivateDocumentAsync(pdfPath, stopwatch, timings);
            await CompleteDocumentOpenAsync(filePath, stopwatch, timings);
            if (recovered != null)
                await _host.RestoreUnsavedWorkAsync(recovered);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            await HandleDocumentOpenFailureAsync(filePath, ex);
        }
#pragma warning restore CA1031
        finally
        {
            _document.ReleaseImage(previousImage);
        }
    }

    private void PrepareDocumentOpen(string filePath)
    {
        _logger.LogInformation(">>> STEP 2: Clearing previous document state");
        LastTiming = null;
        _textIndex.Cancel();
        _host.ClearAreaAndTextSelection();
        // Each feature clears what it keeps about the previous document: pending redaction
        // marks, undo history, typewriter boxes, attachments, the XFA notice (#2381).
        _lifecycle.RaiseClosing();

        _thumbnails.Reset();
        _outline.Clear();

        _document.Pdf = null;

        _viewTurn.ViewRotation = 0; // #2324
        _tool.Set(ActiveTool.Redaction, on: false);
        _tool.Set(ActiveTool.Typewriter, on: false);

        _logger.LogInformation(">>> STEP 3: Setting current file and document state");
        _document.WorkingPath = filePath;
        _document.FileState.SetDocument(filePath);
        _document.FileState.IsTemporaryCopy = PrivateTempFile.Owns(filePath) || _writeBack.Copies?.IsReadOnly(filePath) == true;
        _document.FileState.IsNotWrittenBack = OpenedCopies.IsUnfinished(filePath);
        _editingState.Reset(); // #1989
        _document.RaisePropertyChanged(nameof(OpenDocument.Name));
        _host.RaiseStatusBarText();
        _host.OperationStatus = Strings.OpeningPDF;
    }

    private async Task ActivateDocumentAsync(
        string filePath,
        Stopwatch stopwatch,
        DocumentOpenStageTimings timings)
    {
        _logger.LogInformation(">>> STEP 5: Document instance loaded");
        _navigation.CurrentPageIndex = 0;
        timings.FirstPageVisibleElapsedMs = stopwatch.ElapsedMilliseconds;
        _navigation.ReapplyFitModeIfNeeded();

        await StartThumbnailSessionAsync(filePath);
        timings.ThumbnailPlaceholdersReadyElapsedMs = stopwatch.ElapsedMilliseconds;
        _host.RefreshCurrentPageBindings();

        _outline.Load(_document.Pdf!);
        timings.OutlineReadyElapsedMs = stopwatch.ElapsedMilliseconds;

        StartDocumentTextIndex();
        timings.SearchIndexStartedElapsedMs = stopwatch.ElapsedMilliseconds;
    }

    private Task StartThumbnailSessionAsync(string filePath)
    {
        _logger.LogInformation(">>> STEP 8: Creating thumbnail placeholders (lazy load)");
        // #1547: a laid-out XFA form's pages are not the pages in the file, so
        // they must not share (or reuse) the file's cached thumbnails.
        _thumbnails.Start(
            filePath,
            _document.Pdf!,
            cacheSalt: XfaThumbnailCacheSalt.For(_document.Pdf!, _documentService.XfaLayout));
        return Task.CompletedTask;
    }

    /// <summary>
    /// Minimum gap between two "Indexing for search…" status updates (#1565).
    /// </summary>
    /// <remarks>
    /// The build reports once per page, so a 126-page document redrew the
    /// status bar 126 times over ~2 s — every one of them a frame the launch
    /// measurement counts as the window still changing. The final report
    /// (which clears the text) is never throttled.
    /// </remarks>
    private static readonly TimeSpan TextIndexProgressInterval = TimeSpan.FromMilliseconds(250);

    private void StartDocumentTextIndex()
    {
        DocumentTextIndex? indexGeneration = null;
        var lastReport = System.Diagnostics.Stopwatch.StartNew();
        var firstReport = true;
        var indexProgress = new Progress<(int Done, int Total)>(progress =>
        {
            if (!ReferenceEquals(_textIndex.Current, indexGeneration))
                return;

            // #1565: indexing is work on this document, so the thumbnail
            // pre-warm's quiet period starts again and the two never overlap.
            _thumbnails.NotifyActivity();

            var isFinal = progress.Done >= progress.Total;
            if (!isFinal && !firstReport && lastReport.Elapsed < TextIndexProgressInterval)
                return;
            firstReport = false;
            lastReport.Restart();

            if (string.IsNullOrEmpty(_host.OperationStatus) || UiText.IsLike(_host.OperationStatus, Strings.IndexingForSearch))
            {
                _host.OperationStatus = isFinal
                    ? string.Empty
                    : UiText.Format(Strings.IndexingForSearch, progress.Done, progress.Total);
            }
        });
        indexGeneration = _textIndex.Start(_document.Pdf!, indexProgress);
        // #2311: the index builds when the search bar opens. A bar left open
        // from the previous document counts as opening it now.
        if (_host.IsSearchVisible)
            _textIndex.RequestBuild();
    }

    private async Task CompleteDocumentOpenAsync(
        string filePath,
        Stopwatch stopwatch,
        DocumentOpenStageTimings timings)
    {
        _document.RaisePropertyChanged(nameof(OpenDocument.PageCount));
        // Started now, awaited before the open reports complete: off the UI thread (#2077).
        var redactCountTask = _annotations.RefreshAsync();
        _document.RaisePropertyChanged(nameof(OpenDocument.IsLoaded));

        if (OpenedCopies.Owns(filePath)
                ? OpenedCopies.IsKept(filePath)
                : !_document.FileState.IsTemporaryCopy || _document.Image != null)
            _recentFiles.Add(filePath);

        _lifecycle.RaiseOpened();
        var attachmentsTask = _attachments.ListOnOpenAsync();

        _readingPlace.Restore(filePath);
        await redactCountTask;
        await attachmentsTask;

        if (_host.OperationStatus == Strings.OpeningPDF)
            _host.OperationStatus = string.Empty;

        stopwatch.Stop();
        LastTiming = new DocumentOpenTiming(
            filePath,
            _document.PageCount,
            timings.DocumentInstancesLoadedElapsedMs,
            timings.FirstPageVisibleElapsedMs,
            timings.ThumbnailPlaceholdersReadyElapsedMs,
            timings.OutlineReadyElapsedMs,
            timings.SearchIndexStartedElapsedMs,
            stopwatch.ElapsedMilliseconds);
        AppMetrics.RecordDocumentOpen(LastTiming);

        _logger.LogInformation(
            ">>> STEP 13: LoadDocumentAsync COMPLETE. Total pages: {PageCount}. Timings: docLoad={DocLoadMs}ms firstPage={FirstPageMs}ms thumbnails={ThumbnailsMs}ms outline={OutlineMs}ms indexStart={IndexStartMs}ms total={TotalMs}ms",
            _document.PageCount,
            LastTiming.DocumentInstancesLoadedElapsedMs,
            LastTiming.FirstPageVisibleElapsedMs,
            LastTiming.ThumbnailPlaceholdersReadyElapsedMs,
            LastTiming.OutlineReadyElapsedMs,
            LastTiming.SearchIndexStartedElapsedMs,
            LastTiming.TotalLoadElapsedMs);
        ResponsivenessReportWriter.TryWriteDocumentOpenReportFromEnvironment(
            LastTiming,
            _logger);
    }

    private async Task HandleDocumentOpenFailureAsync(string filePath, Exception exception)
    {
        if (exception is DocumentOpenCancelledException)
        {
            _logger.LogInformation("Open of {FilePath} cancelled at the password prompt", filePath);
        }
        else if (exception is NotAPdfInsideException)
        {
            _logger.LogInformation("{FilePath} is a signed file without a PDF in it", filePath);
        }
        else
        {
            _logger.LogError(exception, "!!! ERROR in LoadDocumentAsync: {FilePath}", filePath);
            _logger.LogError("!!! Exception Type: {ExceptionType}", exception.GetType().Name);
            _logger.LogError("!!! Exception Message: {Message}", exception.Message);
        }

        _document.ReleaseImage(_document.Image);
        _document.WorkingPath = string.Empty;
        _document.FileState.Reset();
        _textIndex.Cancel();
        _documentService.CloseDocument();
        _document.Pdf = null;
        _thumbnails.Reset();
        _outline.Nodes.Clear();
        _lifecycle.RaiseOpenFailed();
        _host.OperationStatus = string.Empty;

        _document.RaisePropertyChanged(nameof(OpenDocument.Name));
        _host.RaiseStatusBarText();
        _document.RaisePropertyChanged(nameof(OpenDocument.PageCount));
        _document.RaisePropertyChanged(nameof(OpenDocument.IsLoaded));
        _outline.RaiseHasNodes();

        // #2479: Cancel at the password prompt is the user's choice, not an error.
        if (exception is DocumentOpenCancelledException)
            return;

        if (exception is NotAPdfInsideException { Content: var content })
        {
            await _host.OfferToSaveSignedContentAsync(filePath, content);
            return;
        }

        // #2480: one report, the alert, as a native reader gives; not an alert
        // and a banner saying the same thing.
        var kind = PageFiles.KindOf(filePath);
        await _host.ShowErrorDialogAsync(
            exception is SignedEnvelopeException ? Strings.CannotOpenSignedFile : kind?.CannotOpen ?? Strings.CannotOpenPDF,
            UiText.Format(Strings.CouldntBeOpened, Path.GetFileName(filePath), DocumentAcquirer.DescribeFailure(exception, kind)));
    }
}
