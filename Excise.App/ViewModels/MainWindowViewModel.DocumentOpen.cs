using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.Services.Recovery;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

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

internal partial class MainWindowViewModel
{
    private sealed class DocumentOpenStageTimings
    {
        public long DocumentInstancesLoadedElapsedMs { get; set; }
        public long FirstPageVisibleElapsedMs { get; set; }
        public long ThumbnailPlaceholdersReadyElapsedMs { get; set; }
        public long OutlineReadyElapsedMs { get; set; }
        public long SearchIndexStartedElapsedMs { get; set; }
    }

    private async Task OpenFileAsync()
    {
        _logger.LogInformation("Open file command triggered");

        // #1463: in a multi-document workspace the file may open in another
        // window or tab, and then nothing here is discarded.
        var host = SessionHost;
        var opensElsewhere = host?.OpensDocumentsElsewhere == true;

        // #1233: replacing the open document discards its unsaved edits just
        // as surely as closing the window does. Ask BEFORE the picker, so a
        // user who decides to keep the current document isn't made to choose a
        // file first and then be told it was pointless.
        // #2551: Don't Save leaves the document marked unsaved until the new file replaces it,
        // because the picker can still be cancelled. Loading a file resets the count.
        if (!opensElsewhere &&
            await AskAboutUnsavedChangesAsync("open a different document") == UnsavedChangesDecision.Cancel)
            return;

        var files = await PickPdfFilesAsync(allowMultiple: opensElsewhere);

        if (files.Count == 0)
        {
            _logger.LogInformation("Open dialog cancelled");
            return;
        }

        if (host != null)
        {
            await host.OpenDocumentsAsync(files, replaceConfirmed: !opensElsewhere);
            return;
        }

        var filePath = files[0];

        await LoadDocumentAsync(filePath);
    }

    /// <summary>
    /// The Open picker, shared by File &gt; Open and by the tab strip's "+"
    /// button (#1628) so both offer the same filters and the same title.
    /// </summary>
    internal Task<IReadOnlyList<string>> PickPdfFilesAsync(bool allowMultiple) =>
        _filePicker.OpenFilesAsync(new OpenFilesRequest
        {
            Title = "Open",
            AllowMultiple = allowMultiple,
            Filters = [FilePickerFilters.PdfsAndImages],
        });

    public Task LoadDocumentAsync(string filePath) => LoadDocumentAsync(filePath, recovered: null);

    /// <param name="recovered">The unsaved work a crash left behind, to put back over the file (#2664).</param>
    private async Task LoadDocumentAsync(string filePath, RecoveredWork? recovered)
    {
        DocumentAcquirer.ValidatePath(filePath);

        _logger.LogInformation(">>> STEP 1: LoadDocumentAsync START for: {FilePath}", filePath);
        var stopwatch = Stopwatch.StartNew();
        var timings = new DocumentOpenStageTimings();
        var previousImage = _openedImage;
        _openedImage = null;

        try
        {
            PrepareDocumentOpen(filePath);
            var pdfPath = await ResolveWorkingPdfAsync(filePath);
            _logger.LogInformation(">>> STEP 5: Loading Excise.Core document");
            PdfCoreDocument = recovered == null
                ? await _documentAcquirer.AcquireAsync(pdfPath, status => OperationStatus = status)
                : await _documentAcquirer.AcquireRecoveredAsync(recovered);
            timings.DocumentInstancesLoadedElapsedMs = stopwatch.ElapsedMilliseconds;

            await ActivateDocumentAsync(pdfPath, stopwatch, timings);
            await CompleteDocumentOpenAsync(filePath, stopwatch, timings);
            if (recovered != null)
                await RestoreUnsavedWorkAsync(recovered);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            await HandleDocumentOpenFailureAsync(filePath, ex);
        }
#pragma warning restore CA1031
        finally
        {
            ReleaseOpenedImage(previousImage);
        }
    }

    private void PrepareDocumentOpen(string filePath)
    {
        _logger.LogInformation(">>> STEP 2: Clearing previous document state");
        LastDocumentOpenTiming = null;
        _textIndexSession.Cancel();
        CurrentRedactionArea = default;
        ClearCurrentTextSelection();
        // Each feature clears what it keeps about the previous document: pending redaction
        // marks, undo history, typewriter boxes, attachments, the XFA notice (#2381).
        Lifecycle.RaiseClosing();

        ResetThumbnailSession();
        OutlineNodes.Clear();
        this.RaisePropertyChanged(nameof(HasOutline));
        ClearRepairNotice(); // #2276
        ClearFormScriptsNotice(); // #2369

        PdfCoreDocument = null;

        ViewRotation = 0; // #2324
        IsRedactionMode = false;
        IsTypewriterMode = false;
        _hasWarnedAboutSignedDocumentThisSession = false;

        _logger.LogInformation(">>> STEP 3: Setting current file and document state");
        _currentFilePath = filePath;
        FileState.SetDocument(filePath);
        FileState.IsTemporaryCopy = PrivateTempFile.Owns(filePath) || Copies?.IsReadOnly(filePath) == true;
        FileState.IsNotWrittenBack = SingleView.OpenedCopies.IsUnfinished(filePath);
        ResetEditingStateForNewDocument(); // #1989
        this.RaisePropertyChanged(nameof(DocumentName));
        this.RaisePropertyChanged(nameof(StatusBarText));
        OperationStatus = "Opening PDF…";
    }

    private async Task ActivateDocumentAsync(
        string filePath,
        Stopwatch stopwatch,
        DocumentOpenStageTimings timings)
    {
        _logger.LogInformation(">>> STEP 5: Document instance loaded");
        CurrentPageIndex = 0;
        timings.FirstPageVisibleElapsedMs = stopwatch.ElapsedMilliseconds;
        Navigation.ReapplyFitModeIfNeeded();

        await StartThumbnailSessionAsync(filePath);
        timings.ThumbnailPlaceholdersReadyElapsedMs = stopwatch.ElapsedMilliseconds;
        RefreshCurrentPageBindings();

        LoadDocumentOutline();
        timings.OutlineReadyElapsedMs = stopwatch.ElapsedMilliseconds;

        StartDocumentTextIndex();
        timings.SearchIndexStartedElapsedMs = stopwatch.ElapsedMilliseconds;
    }

    private Task StartThumbnailSessionAsync(string filePath)
    {
        _logger.LogInformation(">>> STEP 8: Creating thumbnail placeholders (lazy load)");
        // #1547: a laid-out XFA form's pages are not the pages in the file, so
        // they must not share (or reuse) the file's cached thumbnails.
        StartThumbnailSession(
            filePath,
            PdfCoreDocument!,
            cacheSalt: Services.XfaThumbnailCacheSalt.For(PdfCoreDocument!, _documentService.XfaLayout));
        return Task.CompletedTask;
    }

    private void LoadDocumentOutline()
    {
        try
        {
            var outline = Excise.Core.Document.PdfOutlineParser.Parse(PdfCoreDocument!);
            OutlineNodes.Clear();
            foreach (var item in outline)
                OutlineNodes.Add(Models.OutlineNode.From(item));
            this.RaisePropertyChanged(nameof(HasOutline));
            _logger.LogInformation(">>> STEP 8b: Outline parsed — {Count} top-level entries", outline.Count);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Failed to parse document outline");
            OutlineNodes.Clear();
            this.RaisePropertyChanged(nameof(HasOutline));
        }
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
        Services.DocumentTextIndex? indexGeneration = null;
        var lastReport = System.Diagnostics.Stopwatch.StartNew();
        var firstReport = true;
        var indexProgress = new Progress<(int Done, int Total)>(progress =>
        {
            if (!ReferenceEquals(TextIndex, indexGeneration))
                return;

            // #1565: indexing is work on this document, so the thumbnail
            // pre-warm's quiet period starts again and the two never overlap.
            _thumbnailSession.NotifyActivity();

            var isFinal = progress.Done >= progress.Total;
            if (!isFinal && !firstReport && lastReport.Elapsed < TextIndexProgressInterval)
                return;
            firstReport = false;
            lastReport.Restart();

            if (string.IsNullOrEmpty(OperationStatus) || OperationStatus.StartsWith("Indexing", StringComparison.Ordinal))
            {
                OperationStatus = isFinal
                    ? string.Empty
                    : $"Indexing for search… {progress.Done}/{progress.Total}";
            }
        });
        indexGeneration = _textIndexSession.Start(PdfCoreDocument!, indexProgress);
        // #2311: the index builds when the search bar opens. A bar left open
        // from the previous document counts as opening it now.
        if (IsSearchVisible)
            _textIndexSession.RequestBuild();
    }

    private async Task CompleteDocumentOpenAsync(
        string filePath,
        Stopwatch stopwatch,
        DocumentOpenStageTimings timings)
    {
        this.RaisePropertyChanged(nameof(TotalPages));
        // Started now, awaited before the open reports complete: off the UI thread (#2077).
        var redactCountTask = AnnotationInventory.RefreshAsync();
        this.RaisePropertyChanged(nameof(IsDocumentLoaded));
        this.RaisePropertyChanged(nameof(CanShowInvoiceData));

        if (SingleView.OpenedCopies.Owns(filePath)
                ? SingleView.OpenedCopies.IsKept(filePath)
                : !FileState.IsTemporaryCopy || _openedImage != null)
            AddToRecentFiles(filePath);

        // #1414: attachments are invisible in the page view, so a document can
        // carry a full XML copy of itself (ZUGFeRD/Factur-X) with nothing on
        // screen to say so. List them on open and WARN, per the capability's
        // "warn when their presence is not otherwise obvious".
        RefreshAttachments();
        BookmarksPane.LoadForOpenDocument(); // #2379
        // #2452: the document's /PageMode can ask for its outline or attachments.
        ApplyDocumentPageMode();
        ShowAttachmentsNoticeOnOpen();

        // #1547: a dynamic XFA form shows only a placeholder page here; say why.
        RefreshXfaNotice();

        // #2276: the parser repaired a damaged file; what is on screen is its reconstruction.
        ShowRepairNoticeOnOpen();

        // #2369: totals and formats only a script would work out.
        ShowFormScriptsNoticeOnOpen();

        // #2558: what the certificate signatures in the file come to, once the page is on screen.
        SignatureNotice.StartCheck();

        await RestoreDocumentStateAsync(filePath);
        await redactCountTask;

        if (OperationStatus == "Opening PDF…")
            OperationStatus = string.Empty;

        stopwatch.Stop();
        LastDocumentOpenTiming = new DocumentOpenTiming(
            filePath,
            TotalPages,
            timings.DocumentInstancesLoadedElapsedMs,
            timings.FirstPageVisibleElapsedMs,
            timings.ThumbnailPlaceholdersReadyElapsedMs,
            timings.OutlineReadyElapsedMs,
            timings.SearchIndexStartedElapsedMs,
            stopwatch.ElapsedMilliseconds);
        AppMetrics.RecordDocumentOpen(LastDocumentOpenTiming);

        _logger.LogInformation(
            ">>> STEP 13: LoadDocumentAsync COMPLETE. Total pages: {PageCount}. Timings: docLoad={DocLoadMs}ms firstPage={FirstPageMs}ms thumbnails={ThumbnailsMs}ms outline={OutlineMs}ms indexStart={IndexStartMs}ms total={TotalMs}ms",
            TotalPages,
            LastDocumentOpenTiming.DocumentInstancesLoadedElapsedMs,
            LastDocumentOpenTiming.FirstPageVisibleElapsedMs,
            LastDocumentOpenTiming.ThumbnailPlaceholdersReadyElapsedMs,
            LastDocumentOpenTiming.OutlineReadyElapsedMs,
            LastDocumentOpenTiming.SearchIndexStartedElapsedMs,
            LastDocumentOpenTiming.TotalLoadElapsedMs);
        ResponsivenessReportWriter.TryWriteDocumentOpenReportFromEnvironment(
            LastDocumentOpenTiming,
            _logger);
    }

    private async Task HandleDocumentOpenFailureAsync(string filePath, Exception exception)
    {
        if (exception is DocumentOpenCancelledException)
        {
            _logger.LogInformation("Open of {FilePath} cancelled at the password prompt", filePath);
        }
        else
        {
            _logger.LogError(exception, "!!! ERROR in LoadDocumentAsync: {FilePath}", filePath);
            _logger.LogError("!!! Exception Type: {ExceptionType}", exception.GetType().Name);
            _logger.LogError("!!! Exception Message: {Message}", exception.Message);
        }

        ReleaseOpenedImage(_openedImage);
        _currentFilePath = string.Empty;
        FileState.Reset();
        _textIndexSession.Cancel();
        _documentService.CloseDocument();
        PdfCoreDocument = null;
        ResetThumbnailSession();
        OutlineNodes.Clear();
        // #1563: a failed open used to leave the previous list on screen. The
        // document service is closed above, so this empties it.
        RefreshAttachments();
        ClearAttachmentsNotice();
        ClearXfaNotice();
        ClearRepairNotice();
        ClearFormScriptsNotice();
        OperationStatus = string.Empty;

        this.RaisePropertyChanged(nameof(DocumentName));
        this.RaisePropertyChanged(nameof(StatusBarText));
        this.RaisePropertyChanged(nameof(TotalPages));
        this.RaisePropertyChanged(nameof(IsDocumentLoaded));
        this.RaisePropertyChanged(nameof(CanShowInvoiceData));
        this.RaisePropertyChanged(nameof(HasOutline));

        // #2479: Cancel at the password prompt is the user's choice, not an error.
        if (exception is DocumentOpenCancelledException)
            return;

        // #2480: one report, the alert, as a native reader gives; not an alert
        // and a banner saying the same thing.
        var isImage = ImagePages.IsImage(filePath);
        await ShowErrorDialogAsync(
            isImage ? "Cannot Open Image" : "Cannot Open PDF",
            $"\u201C{Path.GetFileName(filePath)}\u201D couldn't be opened. {DocumentAcquirer.DescribeFailure(exception, isImage)}");
    }
}
