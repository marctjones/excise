using Excise.Authoring.Editing;
using Excise.Avalonia.Controls;
using System.Reactive;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Core.Document;
using Excise.Redaction;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Redaction: marking areas by hand, by selection or from a search, and applying the marks to a copy. The
/// engine does the removing, through <see cref="RedactionWorkflowService"/>.
/// </summary>
internal sealed class RedactionFeature : IRedactionReviewHost
{
    private readonly FeatureContext _context;
    private readonly UnwrittenWork _unwritten;
    private readonly TypewriterActions _typewriter;
    private readonly PageNavigationViewModel _navigation;
    private readonly RedactionWorkflowService _redactionWorkflowService;
    private readonly RedactedCopyDialogFormatter _redactedCopyDialogFormatter;
    private readonly FilenameSuggestionService _filenameSuggestionService;

    internal RedactionFeature(
        FeatureContext context, PageViewFeature view, UnwrittenWork unwritten, TypewriterActions typewriter, TextFeature text,
        PagesFeature pages, RedactionWorkflowService workflow, RedactedCopyDialogFormatter reportFormatter,
        FilenameSuggestionService filenames)
    {
        _context = context;
        _unwritten = unwritten;
        _typewriter = typewriter;
        _navigation = view.Navigation;
        _redactionWorkflowService = workflow;
        _redactedCopyDialogFormatter = reportFormatter;
        _filenameSuggestionService = filenames;
        Area = new DrawnRedactionArea(context.Document, view.Navigation);
        Review = new RedactionReviewViewModel(
            context.Logger, text.Search, context.Marks, context.Toasts, this, context.Lifecycle, context.UiThread);
        pages.Reorganized += (_, _) => Review.Close(); // its matches have the old page numbers

        ToggleRedactionModeCommand = ReactiveCommand.Create(ToggleRedactionMode);
        ApplyRedactionCommand = ReactiveCommand.CreateFromTask(MarkCurrentRedactionAsync);
        ApplyRedactionCommand.ThrownExceptions.Subscribe(ex =>
            context.Logger.LogError(ex, "ApplyRedactionCommand threw exception"));
        RemovePendingRedactionCommand = ReactiveCommand.Create<Guid>(RemovePendingRedaction);
        RemovePendingRedactionGroupCommand = ReactiveCommand.Create<PendingRedactionGroup>(group => Marks.RemoveGroup(group));
        ClearAllRedactionsCommand = ReactiveCommand.Create(ClearAllRedactions);
        ApplyAllRedactionsCommand = ReactiveCommand.CreateFromTask(ApplyAllRedactionsAsync);
        RedactSelectionCommand = ReactiveCommand.CreateFromTask(RedactSelectionAsync);
        RedactionDrawnCommand = ViewerEventCommand.Create<RedactionDrawnEventArgs>(e => OnRedactionAreaDrawn(e.PageArea));
    }

    /// <summary>The areas marked for redaction.</summary>
    internal RedactionWorkflowManager Marks => _context.Marks;

    /// <summary>The area being drawn for redaction, until it is marked.</summary>
    internal DrawnRedactionArea Area { get; }

    /// <summary>Going through the matches of a search to mark them.</summary>
    internal RedactionReviewViewModel Review { get; }

    public ReactiveCommand<Unit, Unit> ToggleRedactionModeCommand { get; }

    public ReactiveCommand<Unit, Unit> ApplyRedactionCommand { get; }

    public ReactiveCommand<Guid, Unit> RemovePendingRedactionCommand { get; }

    /// <summary>Remove every mark made from one search (#2568).</summary>
    public ReactiveCommand<PendingRedactionGroup, Unit> RemovePendingRedactionGroupCommand { get; }

    public ReactiveCommand<Unit, Unit> ClearAllRedactionsCommand { get; }

    public ReactiveCommand<Unit, Unit> ApplyAllRedactionsCommand { get; }

    /// <summary>Mark the selected text as a pending redaction (the right-click menu's Redact, #1659).</summary>
    public ReactiveCommand<Unit, Unit> RedactSelectionCommand { get; }

    /// <summary>The viewer finished drawing an area (#2431).</summary>
    public ReactiveCommand<RedactionDrawnEventArgs, Unit> RedactionDrawnCommand { get; }

    private bool IsRedactionMode
    {
        get => _context.Tool.Is(ActiveTool.Redaction);
        set => _context.Tool.Set(ActiveTool.Redaction, value);
    }

    internal void ToggleRedactionMode()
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
        Area.PageArea = pageArea;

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
        _context.Logger.LogInformation(">>> MarkRedactionArea START. Area=({X:F2},{Y:F2},{W:F2}x{H:F2})",
            Area.Area.X, Area.Area.Y, Area.Area.Width, Area.Area.Height);

        if (!IsRedactionMode || !Area.TryGetPageArea(out var pageArea))
        {
            _context.Logger.LogWarning("MarkRedactionArea returning early: IsRedactionMode={Mode}, Width={W}, Height={H}",
                IsRedactionMode, Area.Area.Width, Area.Area.Height);
            return;
        }

        MarkRedactionPageArea(pageArea);
        Area.PageArea = null;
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
        if (_context.RejectEditWhileApplyingRedactions()) return;
        var mark = _redactionWorkflowService.CaptureMark(
            new RedactionMarkRequest(_context.DocumentService.GetCurrentDocument(), pageArea));
        // #1205: extracted page text echoed into a log line.
        _context.Logger.LogInformation("Preview text extracted: '{Text}'",
            Excise.Objects.Primitives.UnicodeTextSafety.EscapeForDisplay(mark.PreviewText));

        Marks.MarkArea(mark.PageArea, mark.PreviewText, fromTextSelection);
        _context.FileState.PendingRedactionsCount = Marks.PendingCount;
        _context.Document.RaiseEditsChanged();

        _context.Logger.LogInformation("Redaction marked. Total pending: {Count}", Marks.PendingCount);
        _context.Logger.LogInformation("DEBUG: Marks.PendingRedactions.Count = {Count}", Marks.PendingRedactions.Count);
    }

    /// <summary>
    /// Remove a pending redaction by ID
    /// </summary>
    private void RemovePendingRedaction(Guid id)
    {
        _context.Logger.LogInformation("Removing pending redaction: {Id}", id);

        if (Marks.RemovePending(id))
        {
            _context.FileState.PendingRedactionsCount = Marks.PendingCount;
            _context.Document.RaiseEditsChanged();
            _context.Logger.LogInformation("Pending redaction removed. Remaining: {Count}", Marks.PendingCount);
        }
        else
        {
            _context.Logger.LogWarning("Could not find pending redaction with ID: {Id}", id);
        }
    }

    /// <summary>
    /// Clear all pending redactions
    /// </summary>
    private void ClearAllRedactions()
    {
        _context.Logger.LogInformation("Clearing all pending redactions. Count: {Count}", Marks.PendingCount);

        Marks.ClearPending();
        _context.FileState.PendingRedactionsCount = 0;
        _context.Document.RaiseEditsChanged();

        _context.Logger.LogInformation("All pending redactions cleared");
    }

    /// <summary>Apply all pending redactions to create a redacted version of the PDF.</summary>
    internal async Task ApplyAllRedactionsAsync()
    {
        if (Marks.IsApplying)
        {
            _context.Logger.LogWarning("ApplyAllRedactionsAsync ignored: one is already running");
            return;
        }

        _context.Logger.LogInformation("ApplyAllRedactionsAsync START. Pending count: {Count}", Marks.PendingCount);

        if (Marks.PendingCount == 0)
        {
            _context.Logger.LogWarning("No pending redactions to apply");
            return;
        }

        if (string.IsNullOrEmpty(_context.Document.WorkingPath))
        {
            _context.Logger.LogWarning("No document loaded");
            return;
        }

        if (!await ConfirmRedactionMatchingAsync())
        {
            _context.Logger.LogInformation("Apply Redactions cancelled in the matching dialog");
            return;
        }

        try
        {
            var suggestedPath = _filenameSuggestionService.SuggestRedactedFilename(_context.Document.SuggestionPath);

            var saveFilePath = await _unwritten.Copies.PickNewFileAsync(() => ResolveRedactedSavePathAsync(suggestedPath));
            if (saveFilePath == null)
            {
                _context.Logger.LogInformation("User cancelled save file picker (or no destination available)");
                return;
            }

            _context.Logger.LogInformation("Applying {Count} redactions to create: {Path}", Marks.PendingCount, saveFilePath);

            await _context.DocumentService.WaitForAllPagesAsync();
            var document = _context.DocumentService.GetCurrentDocument();
            if (document == null)
            {
                _context.Logger.LogError("Document is null");
                return;
            }

            _unwritten.SyncPendingRedactionPages();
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
                Marks.PendingRedactions,
                _unwritten.TypewriterTextOperations,
                saveFilePath,
                _context.DocumentService.GetReEncryptionOptions(),
                _unwritten.RedactionOptions,
                // #2276: the snapshot re-reads as an undamaged file; the report must still say the source was repaired.
                document.LoadWarnings);
            _context.Status.OperationStatus = Strings.ApplyingRedactions;
            RedactedCopyResult result;
            var sourcePath = _context.Document.FilePath;
            var edits = _context.History.EditRevision;
            Marks.IsApplying = true;
            try
            {
                var runner = _redactedCopyRunnerForTests ?? _redactionWorkflowService.CreateRedactedCopy;
                result = await Task.Run(() => runner(request));
                // #2709: the copy may have replaced a file whose page pictures are still kept.
                Services.ThumbnailCacheService.Forget(saveFilePath, _context.Logger);
            }
            finally
            {
                Marks.IsApplying = false;
                if (_context.Status.OperationStatus == Strings.ApplyingRedactions)
                    _context.Status.OperationStatus = string.Empty;
            }
            // Opening the copy would drop what was changed since, or replace another file opened since.
            if (_context.History.EditRevision == edits && ReferenceEquals(document, _context.DocumentService.GetCurrentDocument()))
                await PublishRedactedCopySuccessAsync(result);
            else
                await ReportRedactedCopyWithoutLaterEditsAsync(result, sourcePath);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _context.Logger.LogError(ex, "Error applying all redactions");
            // #1989: the marks are still pending (MoveToApplied runs only on success), and the
            // engine worked on a private copy, so nothing was removed and nothing was written.
            var count = Marks.PendingCount;
            await _context.Messages.ShowMessageAsync(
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
        if (!_context.Dialogs.HasOwner)
            return true;

        var dialog = new ApplyRedactionsDialogViewModel(
            Marks.Preferences, Marks.PendingCount,
            Marks.PendingRedactions.Count(mark => mark.Match != null),
            Marks.PendingRedactions.Any(mark => mark.Match != null || mark.FromTextSelection));
        await _context.Dialogs.ShowDialogAsync(dialog);
        if (!dialog.Confirmed)
            return false;

        var chosen = dialog.ApplyTo(Marks.Preferences);
        if (chosen != Marks.Preferences)
        {
            Marks.Preferences = chosen;
            _context.Session.SessionHost?.ApplyRedactionPreferencesToOtherSessions(chosen);
            _context.Settings.Update(settings => settings.Redaction = chosen with { });
        }
        return true;
    }

    /// <summary>The redacted copy is written, but the open document has moved on: it, its marks and its edits stay as they are.</summary>
    private async Task ReportRedactedCopyWithoutLaterEditsAsync(RedactedCopyResult result, string sourcePath)
    {
        _context.Logger.LogInformation("The document changed while redactions were applied; {Path} is not opened", result.OutputPath);
        await _context.Messages.ShowMessageAsync(
            RedactedCopyDialogFormatter.Title(result.Application.SafetyReport),
            (_context.Document.FilePath == sourcePath ? RedactedCopyWithoutLaterEdits + "\n\n" : string.Empty)
            + _redactedCopyDialogFormatter.Format(result.OutputPath, result.Application.SafetyReport, sourcePath));
    }

    internal static string RedactedCopyWithoutLaterEdits =>
        Strings.YouChangedTheDocumentWhileThe;

    private async Task PublishRedactedCopySuccessAsync(RedactedCopyResult result)
    {
        var sourcePath = _context.Document.FilePath;
        Marks.MoveToApplied();
        _context.FileState.PendingRedactionsCount = 0;
        _typewriter.ClearPendingTypewriterText();
        _context.History.ClearEditHistory();
        _context.Document.RaiseEditsChanged();

        _context.Logger.LogInformation("Redacted PDF saved successfully");
        if (IsRedactionMode)
            ToggleRedactionMode();

        _context.Logger.LogInformation("Reloading saved document: {Path}", result.OutputPath);
        await _context.Files.LoadDocumentAsync(result.OutputPath);
        // #1989: the reload reset the file state to the output; record what was written
        // and from what, so the status bar can say the original was left alone.
        _context.EditingState.RecordSavedOutput(result.OutputPath, sourcePath, isRedactedCopy: true);
        await _context.Messages.ShowMessageAsync(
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
        _context.Logger.LogInformation(">>> MarkCurrentRedactionAsync START. IsRedactionMode={Mode}, Area=({X:F2},{Y:F2},{W:F2}x{H:F2})",
            IsRedactionMode, Area.Area.X, Area.Area.Y, Area.Area.Width, Area.Area.Height);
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
        return await _context.FilePicker.SaveFileAsync(BuildRedactedSaveRequest(suggestedPath));
    }

    /// <summary>
    /// Right-click ▸ Redact on a text selection (#1659): the selection's page area becomes
    /// a pending redaction through the same path a drawn rectangle takes, so the engine, the
    /// pending list and the apply-all step are shared, not forked. The mark remembers it is a
    /// selection, so Apply also removes the decorations sized to the selected run (#1905).
    /// </summary>
    private Task RedactSelectionAsync()
    {
        if (_context.TextSelection.HasText && _context.TextSelection.PageArea is { } area)
            MarkRedactionPageArea(area, fromTextSelection: true);
        return Task.CompletedTask;
    }

    /// <summary>
    /// The redacted-copy save picker. Its title states the pending count, and
    /// it opens beside the source document; both are preserved verbatim from
    /// the pre-#1500 dialog, as is its own "PDF Document" + MIME-typed filter,
    /// which differs from <see cref="FilePickerFilters.Pdf"/>.
    /// </summary>
    /// <remarks>
    /// Internal rather than private so a test can assert the request shape
    /// without a <c>Window</c>: the title's pending count, the MIME-typed
    /// filter and the start-beside-the-source behaviour were previously
    /// unreachable from a headless test. Internal keeps it out of the public
    /// API baseline.
    /// </remarks>
    internal SaveFileRequest BuildRedactedSaveRequest(string suggestedPath) => new()
    {
        Title = UiText.Plural(nameof(Strings.SaveRedactedPDFAreasWillBe_Other), Marks.PendingCount),
        DefaultExtension = "pdf",
        SuggestedFileName = System.IO.Path.GetFileName(suggestedPath),
        Filters = new[] { FilePickerFilters.PdfDocumentWithMimeType },
        SuggestedStartDirectory = System.IO.Path.GetDirectoryName(suggestedPath),
    };

    PdfDocument? IRedactionReviewHost.ReviewedDocument => _context.DocumentService.GetCurrentDocument();

    RedactionOptions IRedactionReviewHost.RedactionOptions => _unwritten.RedactionOptions;

    IEnumerable<PdfTypewriterTextOperation> IRedactionReviewHost.TypewriterTextOperations => _unwritten.TypewriterTextOperations;

    int IRedactionReviewHost.CurrentPageIndex
    {
        get => _navigation.CurrentPageIndex;
        set => _navigation.CurrentPageIndex = value;
    }

    string IRedactionReviewHost.OperationStatus
    {
        get => _context.Status.OperationStatus;
        set => _context.Status.OperationStatus = value;
    }

    Task IRedactionReviewHost.FinishTypingOnPage() => _unwritten.FinishTypingOnPage();

    Task IRedactionReviewHost.WaitForAllPagesAsync() => _context.DocumentService.WaitForAllPagesAsync();

    bool IRedactionReviewHost.RejectEditWhileApplyingRedactions() => _context.RejectEditWhileApplyingRedactions();
}
