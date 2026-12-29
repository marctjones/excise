using Excise.Core.Primitives;
using Microsoft.Extensions.Logging;
using Excise.Core.Document;
using Excise.App.Services;
using ReactiveUI;
using System;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

internal partial class MainWindowViewModel
{
    private void ToggleRedactionMode()
    {
        IsRedactionMode = !IsRedactionMode;
    }

    /// <summary>
    /// The viewer finished drawing a redaction area: it becomes the current area, and one larger
    /// than 5 by 5 is marked at once, as if Enter had been pressed.
    /// </summary>
    internal void OnRedactionAreaDrawn(PdfPageRect pageArea)
    {
        // The PdfViewerControl provides a page-scoped, tagged rectangle.
        // The view model backfills legacy Rect/DPI properties from this value.
        CurrentRedactionPageArea = pageArea;

        // Automatically apply the redaction when selection is completed
        if (pageArea.Width > 5 && pageArea.Height > 5)
        {
            ApplyRedactionCommand.Execute().Subscribe();
        }
    }

    /// <summary>
    /// Mark a redaction area (mark-then-apply workflow) - adds to pending list
    /// </summary>
    private void MarkRedactionArea()
    {
        _logger.LogInformation(">>> MarkRedactionArea START. Area=({X:F2},{Y:F2},{W:F2}x{H:F2})",
            CurrentRedactionArea.X, CurrentRedactionArea.Y, CurrentRedactionArea.Width, CurrentRedactionArea.Height);

        if (!IsRedactionMode || !TryGetCurrentRedactionPageArea(out var pageArea))
        {
            _logger.LogWarning("MarkRedactionArea returning early: IsRedactionMode={Mode}, Width={W}, Height={H}",
                IsRedactionMode, CurrentRedactionArea.Width, CurrentRedactionArea.Height);
            return;
        }

        MarkRedactionPageArea(pageArea);
        CurrentRedactionPageArea = null;
    }

    /// <summary>
    /// The mark itself, shared by the drawn rectangle (which needs redaction mode) and
    /// the right-click Redact on a text selection (#1659, which does not, and whose mark
    /// <paramref name="fromTextSelection"/> says is a run of words, #1905).
    /// </summary>
    private void MarkRedactionPageArea(PdfPageRect pageArea, bool fromTextSelection = false)
    {
        // A mark added while Apply is working on its snapshot would be moved to "applied" without ever having
        // been applied (#2074): refuse it and say why.
        if (RejectEditWhileApplyingRedactions()) return;
        var mark = _redactionWorkflowService.CaptureMark(
            new RedactionMarkRequest(_documentService.GetCurrentDocument(), pageArea));
        // #1205: extracted page text echoed into a log line.
        _logger.LogInformation("Preview text extracted: '{Text}'",
            Excise.Core.Primitives.UnicodeTextSafety.EscapeForDisplay(mark.PreviewText));

        RedactionWorkflow.MarkArea(mark.PageArea, mark.PreviewText, fromTextSelection);
        FileState.PendingRedactionsCount = RedactionWorkflow.PendingCount;
        this.RaisePropertyChanged(nameof(SaveButtonText));
        this.RaisePropertyChanged(nameof(StatusBarText));

        _logger.LogInformation("Redaction marked. Total pending: {Count}", RedactionWorkflow.PendingCount);
        _logger.LogInformation("DEBUG: RedactionWorkflow.PendingRedactions.Count = {Count}", RedactionWorkflow.PendingRedactions.Count);
    }

    /// <summary>
    /// Remove a pending redaction by ID
    /// </summary>
    private void RemovePendingRedaction(Guid id)
    {
        _logger.LogInformation("Removing pending redaction: {Id}", id);

        if (RedactionWorkflow.RemovePending(id))
        {
            FileState.PendingRedactionsCount = RedactionWorkflow.PendingCount;
            this.RaisePropertyChanged(nameof(SaveButtonText));
            _logger.LogInformation("Pending redaction removed. Remaining: {Count}", RedactionWorkflow.PendingCount);
        }
        else
        {
            _logger.LogWarning("Could not find pending redaction with ID: {Id}", id);
        }
    }

    /// <summary>
    /// Clear all pending redactions
    /// </summary>
    private void ClearAllRedactions()
    {
        _logger.LogInformation("Clearing all pending redactions. Count: {Count}", RedactionWorkflow.PendingCount);

        RedactionWorkflow.ClearPending();
        FileState.PendingRedactionsCount = 0;
        this.RaisePropertyChanged(nameof(SaveButtonText));
        this.RaisePropertyChanged(nameof(StatusBarText));

        _logger.LogInformation("All pending redactions cleared");
    }

    /// <summary>
    /// Apply all pending redactions to create a redacted version of the PDF
    /// </summary>
    private bool _isApplyingRedactions;

    /// <summary>True (after telling the user) while Apply All is running on its private copy.</summary>
    private bool RejectEditWhileApplyingRedactions()
    {
        if (!_isApplyingRedactions) return false;
        OperationStatus = "Redactions are being applied; wait for them to finish before marking more.";
        return true;
    }

    private async Task ApplyAllRedactionsAsync()
    {
        if (_isApplyingRedactions)
        {
            _logger.LogWarning("ApplyAllRedactionsAsync ignored: one is already running");
            return;
        }

        _logger.LogInformation("ApplyAllRedactionsAsync START. Pending count: {Count}", RedactionWorkflow.PendingCount);

        if (RedactionWorkflow.PendingCount == 0)
        {
            _logger.LogWarning("No pending redactions to apply");
            return;
        }

        if (string.IsNullOrEmpty(Document.WorkingPath))
        {
            _logger.LogWarning("No document loaded");
            return;
        }

        if (!await ConfirmRedactionMatchingAsync())
        {
            _logger.LogInformation("Apply Redactions cancelled in the matching dialog");
            return;
        }

        try
        {
            var suggestedPath = _filenameSuggestionService.SuggestRedactedFilename(SuggestionPath);

            var saveFilePath = await OutgoingCopies.PickNewFileAsync(() => ResolveRedactedSavePathAsync(suggestedPath));
            if (saveFilePath == null)
            {
                _logger.LogInformation("User cancelled save file picker (or no destination available)");
                return;
            }

            _logger.LogInformation("Applying {Count} redactions to create: {Path}", RedactionWorkflow.PendingCount, saveFilePath);

            await _documentService.WaitForAllPagesAsync();
            var document = _documentService.GetCurrentDocument();
            if (document == null)
            {
                _logger.LogError("Document is null");
                return;
            }

            SyncPendingRedactionPages();
            // #2074: the engine rewrites the document it is given, and the viewer, thumbnails, text index and
            // renderers are reading the live one, so it works on a PRIVATE copy of the current state (a snapshot
            // taken here, on the UI thread, so it is consistent) on a worker. The UI stays responsive, the live
            // document is never half-redacted, and a failure leaves it untouched. The copy is reloaded from the
            // saved output afterwards exactly as before.
            var snapshot = document.SaveToBytes();
            // #2363 (CA2000): the private copy is released once the copy is written and reloaded.
            using var snapshotDocument = Excise.Core.Document.PdfDocument.Open(snapshot);
            var request = RedactedCopyRequest.Capture(
                snapshotDocument,
                RedactionWorkflow.PendingRedactions,
                TypewriterTextOperations,
                saveFilePath,
                _documentService.GetReEncryptionOptions(),
                RedactionPreferences.ToOptions(),
                // #2276: the snapshot re-reads as an undamaged file; the report must still say the source was repaired.
                document.LoadWarnings);
            OperationStatus = "Applying redactions…";
            RedactedCopyResult result;
            var sourcePath = DocumentPath;
            var edits = EditRevision;
            _isApplyingRedactions = true;
            try
            {
                var runner = _redactedCopyRunnerForTests ?? _redactionWorkflowService.CreateRedactedCopy;
                result = await Task.Run(() => runner(request));
                // #2709: the copy may have replaced a file whose page pictures are still kept.
                Services.ThumbnailCacheService.Forget(saveFilePath, _logger);
            }
            finally
            {
                _isApplyingRedactions = false;
                if (OperationStatus == "Applying redactions…")
                    OperationStatus = string.Empty;
            }
            // Opening the copy would drop what was changed since, or replace another file opened since.
            if (EditRevision == edits && ReferenceEquals(document, _documentService.GetCurrentDocument()))
                await PublishRedactedCopySuccessAsync(result);
            else
                await ReportRedactedCopyWithoutLaterEditsAsync(result, sourcePath);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error applying all redactions");
            // #1989: the marks are still pending (MoveToApplied runs only on success), and the
            // engine worked on a private copy, so nothing was removed and nothing was written.
            var count = RedactionWorkflow.PendingCount;
            await _dialogService.ShowMessageAsync(
                RedactionsNotApplied.Title, RedactionsNotApplied.Message(ex, count));
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// #2464: the matching and attachment choices are made here, where the redaction is applied, rather
    /// than in Settings. The dialog starts from the saved preferences, and what the user confirms is saved
    /// at once and given to every other open document, so the next apply starts from it. With no window to
    /// own a dialog (headless, scripted) the saved preferences apply unchanged. False: the user cancelled.
    /// </summary>
    private async Task<bool> ConfirmRedactionMatchingAsync()
    {
        if (!_dialogs.HasOwner)
            return true;

        var dialog = new ApplyRedactionsDialogViewModel(
            RedactionPreferences, RedactionWorkflow.PendingCount,
            RedactionWorkflow.PendingRedactions.Count(mark => mark.Match != null));
        await _dialogs.ShowDialogAsync(dialog);
        if (!dialog.Confirmed)
            return false;

        var chosen = dialog.ApplyTo(RedactionPreferences);
        if (chosen != RedactionPreferences)
        {
            RedactionPreferences = chosen;
            SessionHost?.ApplyRedactionPreferencesToOtherSessions(chosen);
            _settingsStore.Update(settings => settings.Redaction = chosen with { });
        }
        return true;
    }

    /// <summary>The redacted copy is written, but the open document has moved on: it, its marks and its edits stay as they are.</summary>
    private async Task ReportRedactedCopyWithoutLaterEditsAsync(RedactedCopyResult result, string sourcePath)
    {
        _logger.LogInformation("The document changed while redactions were applied; {Path} is not opened", result.OutputPath);
        await _dialogService.ShowMessageAsync(
            RedactedCopyDialogFormatter.Title(result.Application.SafetyReport),
            (DocumentPath == sourcePath ? RedactedCopyWithoutLaterEdits + "\n\n" : string.Empty)
            + _redactedCopyDialogFormatter.Format(result.OutputPath, result.Application.SafetyReport, sourcePath));
    }

    internal const string RedactedCopyWithoutLaterEdits =
        "You changed the document while the redacted copy was being made. The copy doesn't have those changes. "
        + "They are still in the open document, with your marks: choose Apply Redactions again to include them.";

    private async Task PublishRedactedCopySuccessAsync(RedactedCopyResult result)
    {
        var sourcePath = DocumentPath;
        RedactionWorkflow.MoveToApplied();
        FileState.PendingRedactionsCount = 0;
        ClearPendingTypewriterText();
        ClearEditHistory();
        this.RaisePropertyChanged(nameof(SaveButtonText));
        this.RaisePropertyChanged(nameof(StatusBarText));

        _logger.LogInformation("Redacted PDF saved successfully");
        if (IsRedactionMode)
            ToggleRedactionMode();

        _logger.LogInformation("Reloading saved document: {Path}", result.OutputPath);
        await LoadDocumentAsync(result.OutputPath);
        // #1989: the reload reset the file state to the output; record what was written
        // and from what, so the status bar can say the original was left alone.
        EditingState.RecordSavedOutput(result.OutputPath, sourcePath, isRedactedCopy: true);
        await _dialogService.ShowMessageAsync(
            RedactedCopyDialogFormatter.Title(result.Application.SafetyReport),
            _redactedCopyDialogFormatter.Format(
                result.OutputPath,
                result.Application.SafetyReport,
                sourcePath));
    }

    /// <summary>
    /// Capture the current selection as a pending redaction. Glyph removal is
    /// intentionally deferred to Apply All so there is one canonical engine
    /// transaction and one redacted-copy safety boundary.
    /// </summary>
    private Task MarkCurrentRedactionAsync()
    {
        _logger.LogInformation(">>> MarkCurrentRedactionAsync START. IsRedactionMode={Mode}, Area=({X:F2},{Y:F2},{W:F2}x{H:F2})",
            IsRedactionMode, CurrentRedactionArea.X, CurrentRedactionArea.Y, CurrentRedactionArea.Width, CurrentRedactionArea.Height);
        MarkRedactionArea();
        return Task.CompletedTask;
    }

    // Test seam mirroring AppPaths.OverrideForTests: headless UI tests have no
    // desktop-lifetime MainWindow and no interactive save picker, so the real
    // ApplyAllRedactionsCommand cannot resolve a destination and would bail
    // before the redaction pipeline runs. When set, this supplies the save
    // destination directly (return null to model a cancelled picker). Every
    // step after path resolution — shared safety evaluation, document.Save,
    // MoveToApplied, reload — runs unchanged. Unset in production, so behaviour
    // is identical to the real save dialog. See RedactionAndSearchCommandTests.
    private Func<string, Task<string?>>? _redactedSavePathProviderForTests;

    // Test seam in the same spirit: replaces the engine call that Apply All runs on its worker, so a test can hold
    // the worker (and release it) and watch what the UI thread does meanwhile, without a long redaction to time.
    // Unset in production.
    private Func<RedactedCopyRequest, RedactedCopyResult>? _redactedCopyRunnerForTests;

    internal void SetRedactedCopyRunnerForTests(Func<RedactedCopyRequest, RedactedCopyResult>? runner)
        => _redactedCopyRunnerForTests = runner;

    internal void SetRedactedSavePathProviderForTests(Func<string, Task<string?>>? provider)
        => _redactedSavePathProviderForTests = provider;

    private async Task<string?> ResolveRedactedSavePathAsync(string suggestedPath)
    {
        if (_redactedSavePathProviderForTests != null)
            return await _redactedSavePathProviderForTests(suggestedPath);

        // #1500 step 1: the destination comes from IFilePicker, which resolves
        // the storage provider through IWindowHost. The pre-step code demanded a
        // MainWindow and bailed without one; now a StorageProviderOverride is
        // enough, which is what makes the real ApplyAllRedactionsCommand
        // reachable in a headless test without the _redactedSavePathProviderForTests
        // seam. With neither a window nor an override it still returns null.
        return await _filePicker.SaveFileAsync(BuildRedactedSaveRequest(suggestedPath));
    }

    private bool TryGetCurrentRedactionPageArea(out PdfPageRect pageArea)
    {
        if (CurrentRedactionPageArea is { Width: > 0, Height: > 0 } current)
        {
            pageArea = current;
            return true;
        }

        if (CurrentRedactionArea.Width <= 0 || CurrentRedactionArea.Height <= 0)
        {
            pageArea = default;
            return false;
        }

        pageArea = PdfPageRect.ViewerDips(
            CurrentPageIndex + 1,
            CurrentRedactionArea.X,
            CurrentRedactionArea.Y,
            CurrentRedactionArea.Width,
            CurrentRedactionArea.Height,
            CurrentRedactionRenderDpi);
        return true;
    }

    /// <summary>
    /// Right-click ▸ Redact on a text selection (#1659): the selection's page area becomes
    /// a pending redaction through the same path a drawn rectangle takes, so the engine, the
    /// pending list and the apply-all step are shared, not forked. The mark remembers it is a
    /// selection, so Apply also removes the decorations sized to the selected run (#1905).
    /// </summary>
    private Task RedactSelectionAsync()
    {
        if (HasTextSelection && CurrentTextSelectionPageArea is { } area)
            MarkRedactionPageArea(area, fromTextSelection: true);
        return Task.CompletedTask;
    }
}
