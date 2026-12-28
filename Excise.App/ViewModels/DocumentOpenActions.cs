using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.Services.Recovery;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.ViewModels;

/// <summary>
/// Opening a document (#2814): pick a file, load it, restore the reader's place,
/// and report a failed open. The view-model keeps the public names and forwards.
/// </summary>
internal sealed class DocumentOpenActions
{
    private readonly MainWindowViewModel _vm;
    private readonly OpenDocument _document;
    private readonly PageTool _tool;

    internal DocumentOpenActions(MainWindowViewModel vm, OpenDocument document, PageTool tool)
    {
        _vm = vm;
        _document = document;
        _tool = tool;
    }

    private sealed class DocumentOpenStageTimings
    {
        public long DocumentInstancesLoadedElapsedMs { get; set; }
        public long FirstPageVisibleElapsedMs { get; set; }
        public long ThumbnailPlaceholdersReadyElapsedMs { get; set; }
        public long OutlineReadyElapsedMs { get; set; }
        public long SearchIndexStartedElapsedMs { get; set; }
    }

    internal async Task OpenFileAsync()
    {
        _vm._logger.LogInformation("Open file command triggered");

        // #1463: in a multi-document workspace the file may open in another
        // window or tab, and then nothing here is discarded.
        var host = _vm.SessionHost;
        var opensElsewhere = host?.OpensDocumentsElsewhere == true;

        // #1233: replacing the open document discards its unsaved edits just
        // as surely as closing the window does. Ask BEFORE the picker, so a
        // user who decides to keep the current document isn't made to choose a
        // file first and then be told it was pointless.
        // #2551: Don't Save leaves the document marked unsaved until the new file replaces it,
        // because the picker can still be cancelled. Loading a file resets the count.
        if (!opensElsewhere &&
            await _vm.AskAboutUnsavedChangesAsync("open a different document") == UnsavedChangesDecision.Cancel)
            return;

        var files = await PickPdfFilesAsync(allowMultiple: opensElsewhere);

        if (files.Count == 0)
        {
            _vm._logger.LogInformation("Open dialog cancelled");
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
        _vm._filePicker.OpenFilesAsync(new OpenFilesRequest
        {
            Title = "Open",
            AllowMultiple = allowMultiple,
            Filters = [FilePickerFilters.PdfsAndImages],
        });

    public Task LoadDocumentAsync(string filePath) => LoadDocumentAsync(filePath, recovered: null);

    /// <param name="recovered">The unsaved work a crash left behind, to put back over the file (#2664).</param>
    internal async Task LoadDocumentAsync(string filePath, RecoveredWork? recovered)
    {
        DocumentAcquirer.ValidatePath(filePath);

        _vm._logger.LogInformation(">>> STEP 1: LoadDocumentAsync START for: {FilePath}", filePath);
        var stopwatch = Stopwatch.StartNew();
        var timings = new DocumentOpenStageTimings();
        var previousImage = _document.Image;
        _document.Image = null;

        try
        {
            PrepareDocumentOpen(filePath);
            var pdfPath = await _document.ResolveWorkingPdfAsync(filePath);
            _vm._logger.LogInformation(">>> STEP 5: Loading Excise.Core document");
            _document.Pdf = recovered == null
                ? await _vm._documentAcquirer.AcquireAsync(pdfPath, status => _vm.OperationStatus = status)
                : await _vm._documentAcquirer.AcquireRecoveredAsync(recovered);
            timings.DocumentInstancesLoadedElapsedMs = stopwatch.ElapsedMilliseconds;

            await ActivateDocumentAsync(pdfPath, stopwatch, timings);
            await CompleteDocumentOpenAsync(filePath, stopwatch, timings);
            if (recovered != null)
                await _vm.RestoreUnsavedWorkAsync(recovered);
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
        _vm._logger.LogInformation(">>> STEP 2: Clearing previous document state");
        _vm.LastDocumentOpenTiming = null;
        _vm._textIndexSession.Cancel();
        _vm.CurrentRedactionArea = default;
        _vm.ClearCurrentTextSelection();
        // Each feature clears what it keeps about the previous document: pending redaction
        // marks, undo history, typewriter boxes, attachments, the XFA notice (#2381).
        _vm.Lifecycle.RaiseClosing();

        _vm.ResetThumbnailSession();
        _vm.OutlineNodes.Clear();
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.HasOutline));
        _vm.ClearRepairNotice(); // #2276
        _vm.ClearFormScriptsNotice(); // #2369

        _document.Pdf = null;

        _vm.ViewRotation = 0; // #2324
        _tool.Set(ActiveTool.Redaction, on: false);
        _tool.Set(ActiveTool.Typewriter, on: false);
        _vm.CertificateSigning.ResetSignedDocumentWarning();

        _vm._logger.LogInformation(">>> STEP 3: Setting current file and document state");
        _document.WorkingPath = filePath;
        _document.FileState.SetDocument(filePath);
        _document.FileState.IsTemporaryCopy = PrivateTempFile.Owns(filePath) || _vm.Copies?.IsReadOnly(filePath) == true;
        _document.FileState.IsNotWrittenBack = SingleView.OpenedCopies.IsUnfinished(filePath);
        _vm.ResetEditingStateForNewDocument(); // #1989
        _document.RaisePropertyChanged(nameof(OpenDocument.Name));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.StatusBarText));
        _vm.OperationStatus = "Opening PDF…";
    }

    private async Task ActivateDocumentAsync(
        string filePath,
        Stopwatch stopwatch,
        DocumentOpenStageTimings timings)
    {
        _vm._logger.LogInformation(">>> STEP 5: Document instance loaded");
        _vm.CurrentPageIndex = 0;
        timings.FirstPageVisibleElapsedMs = stopwatch.ElapsedMilliseconds;
        _vm.Navigation.ReapplyFitModeIfNeeded();

        await StartThumbnailSessionAsync(filePath);
        timings.ThumbnailPlaceholdersReadyElapsedMs = stopwatch.ElapsedMilliseconds;
        _vm.RefreshCurrentPageBindings();

        LoadDocumentOutline();
        timings.OutlineReadyElapsedMs = stopwatch.ElapsedMilliseconds;

        StartDocumentTextIndex();
        timings.SearchIndexStartedElapsedMs = stopwatch.ElapsedMilliseconds;
    }

    private Task StartThumbnailSessionAsync(string filePath)
    {
        _vm._logger.LogInformation(">>> STEP 8: Creating thumbnail placeholders (lazy load)");
        // #1547: a laid-out XFA form's pages are not the pages in the file, so
        // they must not share (or reuse) the file's cached thumbnails.
        _vm.StartThumbnailSession(
            filePath,
            _document.Pdf!,
            cacheSalt: Services.XfaThumbnailCacheSalt.For(_document.Pdf!, _vm._documentService.XfaLayout));
        return Task.CompletedTask;
    }

    private void LoadDocumentOutline()
    {
        try
        {
            var outline = Excise.Core.Document.PdfOutlineParser.Parse(_document.Pdf!);
            _vm.OutlineNodes.Clear();
            foreach (var item in outline)
                _vm.OutlineNodes.Add(Models.OutlineNode.From(item));
            _vm.RaisePropertyChanged(nameof(MainWindowViewModel.HasOutline));
            _vm._logger.LogInformation(">>> STEP 8b: Outline parsed — {Count} top-level entries", outline.Count);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _vm._logger.LogWarning(ex, "Failed to parse document outline");
            _vm.OutlineNodes.Clear();
            _vm.RaisePropertyChanged(nameof(MainWindowViewModel.HasOutline));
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
            if (!ReferenceEquals(_vm.TextIndex, indexGeneration))
                return;

            // #1565: indexing is work on this document, so the thumbnail
            // pre-warm's quiet period starts again and the two never overlap.
            _vm._thumbnailSession.NotifyActivity();

            var isFinal = progress.Done >= progress.Total;
            if (!isFinal && !firstReport && lastReport.Elapsed < TextIndexProgressInterval)
                return;
            firstReport = false;
            lastReport.Restart();

            if (string.IsNullOrEmpty(_vm.OperationStatus) || _vm.OperationStatus.StartsWith("Indexing", StringComparison.Ordinal))
            {
                _vm.OperationStatus = isFinal
                    ? string.Empty
                    : $"Indexing for search… {progress.Done}/{progress.Total}";
            }
        });
        indexGeneration = _vm._textIndexSession.Start(_document.Pdf!, indexProgress);
        // #2311: the index builds when the search bar opens. A bar left open
        // from the previous document counts as opening it now.
        if (_vm.IsSearchVisible)
            _vm._textIndexSession.RequestBuild();
    }

    private async Task CompleteDocumentOpenAsync(
        string filePath,
        Stopwatch stopwatch,
        DocumentOpenStageTimings timings)
    {
        _document.RaisePropertyChanged(nameof(OpenDocument.PageCount));
        // Started now, awaited before the open reports complete: off the UI thread (#2077).
        var redactCountTask = _vm.AnnotationInventory.RefreshAsync();
        _document.RaisePropertyChanged(nameof(OpenDocument.IsLoaded));

        if (SingleView.OpenedCopies.Owns(filePath)
                ? SingleView.OpenedCopies.IsKept(filePath)
                : !_document.FileState.IsTemporaryCopy || _document.Image != null)
            _vm.AddToRecentFiles(filePath);

        // #1414: attachments are invisible in the page view, so a document can
        // carry a full XML copy of itself (ZUGFeRD/Factur-X) with nothing on
        // screen to say so. List them on open and WARN, per the capability's
        // "warn when their presence is not otherwise obvious".
        _vm.RefreshAttachments();
        _ = _vm.AttachedInvoice.SearchAsync(); // not awaited: the menu item turns on when it is found
        _vm.BookmarksPane.LoadForOpenDocument(); // #2379
        // #2452: the document's /PageMode can ask for its outline or attachments.
        _vm.ApplyDocumentPageMode();
        _vm.ShowAttachmentsNoticeOnOpen();

        // #1547: a dynamic XFA form shows only a placeholder page here; say why.
        _vm.RefreshXfaNotice();

        // #2276: the parser repaired a damaged file; what is on screen is its reconstruction.
        _vm.ShowRepairNoticeOnOpen();

        // #2369: totals and formats only a script would work out.
        _vm.ShowFormScriptsNoticeOnOpen();

        // #2558: what the certificate signatures in the file come to, once the page is on screen.
        _vm.SignatureNotice.StartCheck();

        await _vm.RestoreDocumentStateAsync(filePath);
        await redactCountTask;

        if (_vm.OperationStatus == "Opening PDF…")
            _vm.OperationStatus = string.Empty;

        stopwatch.Stop();
        _vm.LastDocumentOpenTiming = new DocumentOpenTiming(
            filePath,
            _document.PageCount,
            timings.DocumentInstancesLoadedElapsedMs,
            timings.FirstPageVisibleElapsedMs,
            timings.ThumbnailPlaceholdersReadyElapsedMs,
            timings.OutlineReadyElapsedMs,
            timings.SearchIndexStartedElapsedMs,
            stopwatch.ElapsedMilliseconds);
        AppMetrics.RecordDocumentOpen(_vm.LastDocumentOpenTiming);

        _vm._logger.LogInformation(
            ">>> STEP 13: LoadDocumentAsync COMPLETE. Total pages: {PageCount}. Timings: docLoad={DocLoadMs}ms firstPage={FirstPageMs}ms thumbnails={ThumbnailsMs}ms outline={OutlineMs}ms indexStart={IndexStartMs}ms total={TotalMs}ms",
            _document.PageCount,
            _vm.LastDocumentOpenTiming.DocumentInstancesLoadedElapsedMs,
            _vm.LastDocumentOpenTiming.FirstPageVisibleElapsedMs,
            _vm.LastDocumentOpenTiming.ThumbnailPlaceholdersReadyElapsedMs,
            _vm.LastDocumentOpenTiming.OutlineReadyElapsedMs,
            _vm.LastDocumentOpenTiming.SearchIndexStartedElapsedMs,
            _vm.LastDocumentOpenTiming.TotalLoadElapsedMs);
        ResponsivenessReportWriter.TryWriteDocumentOpenReportFromEnvironment(
            _vm.LastDocumentOpenTiming,
            _vm._logger);
    }

    private async Task HandleDocumentOpenFailureAsync(string filePath, Exception exception)
    {
        if (exception is DocumentOpenCancelledException)
        {
            _vm._logger.LogInformation("Open of {FilePath} cancelled at the password prompt", filePath);
        }
        else
        {
            _vm._logger.LogError(exception, "!!! ERROR in LoadDocumentAsync: {FilePath}", filePath);
            _vm._logger.LogError("!!! Exception Type: {ExceptionType}", exception.GetType().Name);
            _vm._logger.LogError("!!! Exception Message: {Message}", exception.Message);
        }

        _document.ReleaseImage(_document.Image);
        _document.WorkingPath = string.Empty;
        _document.FileState.Reset();
        _vm._textIndexSession.Cancel();
        _vm._documentService.CloseDocument();
        _document.Pdf = null;
        _vm.ResetThumbnailSession();
        _vm.OutlineNodes.Clear();
        // #1563: a failed open used to leave the previous list on screen. The
        // document service is closed above, so this empties it.
        _vm.RefreshAttachments();
        _vm.ClearAttachmentsNotice();
        _vm.ClearXfaNotice();
        _vm.ClearRepairNotice();
        _vm.ClearFormScriptsNotice();
        _vm.OperationStatus = string.Empty;

        _document.RaisePropertyChanged(nameof(OpenDocument.Name));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.StatusBarText));
        _document.RaisePropertyChanged(nameof(OpenDocument.PageCount));
        _document.RaisePropertyChanged(nameof(OpenDocument.IsLoaded));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.HasOutline));

        // #2479: Cancel at the password prompt is the user's choice, not an error.
        if (exception is DocumentOpenCancelledException)
            return;

        // #2480: one report, the alert, as a native reader gives; not an alert
        // and a banner saying the same thing.
        var isImage = ImagePages.IsImage(filePath);
        await _vm.ShowErrorDialogAsync(
            isImage ? "Cannot Open Image" : "Cannot Open PDF",
            $"\u201C{Path.GetFileName(filePath)}\u201D couldn't be opened. {DocumentAcquirer.DescribeFailure(exception, isImage)}");
    }
}
