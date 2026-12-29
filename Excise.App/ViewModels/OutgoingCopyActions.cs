using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Excise.App.Models;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.Core.Editing;
using Excise.Core.Redaction;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>What <see cref="OutgoingCopyActions"/> needs from the window's view-model.</summary>
internal interface IOutgoingCopyHost : IOperationStatus
{
    /// <summary>Put a form field, text box or note still being typed into the document.</summary>
    Task FinishTypingOnPage();

    /// <summary>Bring the pending marks' page numbers up to date before they are read.</summary>
    void SyncPendingRedactionPages();

    /// <summary>Unsaved Add Text boxes.</summary>
    IEnumerable<PdfTypewriterTextOperation> TypewriterTextOperations { get; }

    /// <summary>The saved redaction settings.</summary>
    RedactionOptions RedactionOptions { get; }
}

/// <summary>The status bar's progress text.</summary>
internal interface IOperationStatus
{
    string OperationStatus { get; set; }
}

/// <summary>
/// Unfinished work and new files (#2561). Every command that writes a new file from the open
/// document asks here about areas marked for redaction, before its file picker, and then writes
/// from the copy prepared here, which includes typed text. The open document is not changed.
/// </summary>
internal sealed class OutgoingCopyActions
{
    private const string RedactingStatus = "Redacting the new file…";
    private const string WritingStatus = "Writing the new file…";

    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly RedactionWorkflowService _redactionWorkflow;
    private readonly RedactionWorkflowManager _marks;
    private readonly IUserDialogService _dialogService;
    private readonly RedactedCopyDialogFormatter _reportFormatter;
    private readonly IOutgoingCopyHost _host;

    public OutgoingCopyActions(
        ILogger logger,
        PdfDocumentService documentService,
        RedactionWorkflowService redactionWorkflow,
        RedactionWorkflowManager marks,
        IUserDialogService dialogService,
        RedactedCopyDialogFormatter reportFormatter,
        IOutgoingCopyHost host)
    {
        _logger = logger;
        _documentService = documentService;
        _redactionWorkflow = redactionWorkflow;
        _marks = marks;
        _dialogService = dialogService;
        _reportFormatter = reportFormatter;
        _host = host;
    }

    /// <summary>
    /// Finish typing, then ask what to do about marks on the pages going out. No marks, no question.
    /// </summary>
    /// <param name="pageIndices">The 0-based pages going into the new file; null for all.</param>
    internal async Task<MarkedAreasDecision> AskAsync(IReadOnlyCollection<int>? pageIndices = null)
    {
        await _host.FinishTypingOnPage();
        var count = CountMarks(pageIndices);
        if (count == 0)
            return MarkedAreasDecision.Keep;

        var decision = await _dialogService.AskAboutMarkedAreasAsync("Areas Marked for Redaction", Question(count));
        _logger.LogInformation("{Count} marked area(s) would go into the new file: {Decision}", count, decision);
        return decision;
    }

    internal static string Question(int count, string file = "new") => count == 1
        ? $"1 area is marked for redaction but not removed.\n\nThe {file} file would still contain what is under it."
        : $"{count} areas are marked for redaction but not removed.\n\nThe {file} file would still contain what is under them.";

    /// <summary>The same question for Save and Save As (#2617), once the caller has finished typing.</summary>
    internal async Task<MarkedAreasDecision> AskBeforeSaveAsync()
    {
        var count = CountMarks();
        if (count == 0)
            return MarkedAreasDecision.Keep;

        var decision = await _dialogService.AskToSaveMarkedAreasAsync("Areas Marked for Redaction", Question(count, "saved"));
        _logger.LogInformation("{Count} marked area(s) would stay in the saved file: {Decision}", count, decision);
        return decision;
    }

    /// <summary>
    /// Ask where a new file goes until it is not the open document's own (#2617). The system's save
    /// window only asks whether to replace it, and that would destroy the original.
    /// </summary>
    /// <param name="sources">Files the new one is made from, refused in the same way.</param>
    internal async Task<string?> PickNewFileAsync(Func<Task<string?>> pick, IReadOnlyList<string>? sources = null)
    {
        while (await pick() is { Length: > 0 } path)
        {
            var isOpen = _documentService.CurrentFilePath is { } open && EditingStateText.SamePath(path, open);
            if (!isOpen && sources?.Any(source => EditingStateText.SamePath(path, source)) != true)
                return path;
            await _dialogService.ShowMessageAsync("Choose Another Name",
                (isOpen ? "That is the document you have open. " : "That is one of the files you are combining. ")
                + "This command makes a new file, so that you keep the one you have. Give it another name or folder.");
        }
        return null;
    }

    /// <summary>The marks on the given 0-based pages, or on every page.</summary>
    internal int CountMarks(IReadOnlyCollection<int>? pageIndices = null) => MarksOn(pageIndices).Length;

    /// <summary>The marks on the given 0-based pages as they are now.</summary>
    internal PendingRedaction[] MarksOn(IReadOnlyCollection<int>? pageIndices)
    {
        if (_marks.PendingCount == 0)
            return [];
        _host.SyncPendingRedactionPages();
        return _marks.PendingRedactions
            .Where(m => !m.IsOnRemovedPage && (pageIndices == null || pageIndices.Contains(m.PageNumber - 1)))
            .ToArray();
    }

    private PdfTypewriterTextOperation[] TypedText() =>
        _host.TypewriterTextOperations.Where(operation => operation.IsPending && operation.HasText).ToArray();

    /// <summary>
    /// What to write the new file from. With nothing pending this is the open document, at once.
    /// Null: redacting failed, the user has been told, and no file may be written.
    /// </summary>
    /// <param name="alwaysCopy">The caller changes the document it is given, so it needs a private copy.</param>
    internal async Task<OutgoingCopy?> PrepareAsync(
        MarkedAreasDecision decision, IReadOnlyCollection<int>? pageIndices = null, bool alwaysCopy = false)
    {
        if (decision == MarkedAreasDecision.Cancel)
            throw new ArgumentException("A cancelled command writes no file.", nameof(decision));

        // A few pages without anything pending are read from the open document, which has them when they are needed.
        if (pageIndices == null || alwaysCopy || CountMarks(pageIndices) > 0 || TypedText().Length > 0)
            await _documentService.WaitForAllPagesAsync();
        var original = RequireDocument();
        var marks = decision == MarkedAreasDecision.Redact
            ? MarksOn(pageIndices).Select(RedactionAreaTransaction.FromPending).ToArray()
            : [];
        var typed = TypedText();
        if (marks.Length == 0 && typed.Length == 0 && !alwaysCopy)
            return Unchanged(original);

        // The snapshot is taken here, on the UI thread, so it is consistent; the rest touches only the copy.
        var path = _documentService.CurrentFilePath;
        var encryption = _documentService.GetReEncryptionOptions();
        var options = _host.RedactionOptions;
        var loadWarnings = original.LoadWarnings;
        if (marks.Length > 0)
            _host.OperationStatus = RedactingStatus;
        try
        {
            var bytes = original.SaveToBytes();
            var (copy, report) = await Task.Run(
                () => _redactionWorkflow.PrepareCopy(bytes, marks, typed, options, loadWarnings, pageIndices));
            return new OutgoingCopy(original, copy, path, encryption, report);
        }
#pragma warning disable CA1031 // UI boundary: a failed redaction is logged and shown, and the caller writes nothing (#2385)
        catch (Exception ex) when (marks.Length > 0)
        {
            _logger.LogError(ex, "Error redacting the new file");
            await _dialogService.ShowMessageAsync(RedactionsNotApplied.Title, RedactionsNotApplied.Message(ex, marks.Length));
            return null;
        }
#pragma warning restore CA1031
        finally
        {
            if (_host.OperationStatus == RedactingStatus)
                _host.OperationStatus = string.Empty;
        }
    }

    /// <summary>
    /// Finish and write a new file beside the window (#2895). The document can be edited or closed meanwhile,
    /// so <paramref name="write"/> may use only a private copy (<c>alwaysCopy</c>) and values read before.
    /// </summary>
    internal async Task WriteAsync(Action write)
    {
        _host.OperationStatus = WritingStatus;
        try
        {
            await Task.Run(write);
        }
        finally
        {
            if (_host.OperationStatus == WritingStatus)
                _host.OperationStatus = string.Empty;
        }
    }

    /// <summary>Tell the user what redacting the new file did, as Apply Redactions does. Nothing when it was not redacted.</summary>
    internal Task ReportAsync(OutgoingCopy copy, string savedPath) =>
        copy.SafetyReport is { } report
            ? _dialogService.ShowMessageAsync(RedactedCopyDialogFormatter.Title(report), _reportFormatter.FormatNewFile(savedPath, report))
            : Task.CompletedTask;

    /// <summary>
    /// For pages dragged out of the window (#2566), which cannot stop to ask: what to write them
    /// from, typed text included. Marks are the caller's to refuse. Runs on the UI thread, and does
    /// no work unless text was typed.
    /// </summary>
    internal OutgoingCopy PrepareForDrag()
    {
        var original = RequireDocument();
        var typed = TypedText();
        if (typed.Length == 0)
            return Unchanged(original);

        var (copy, _) = _redactionWorkflow.PrepareCopy(
            original.SaveToBytes(), [], typed, _host.RedactionOptions, original.LoadWarnings);
        return new OutgoingCopy(
            original, copy, _documentService.CurrentFilePath, _documentService.GetReEncryptionOptions(), safetyReport: null);
    }

    /// <summary>Count what is still being typed on the page as part of the document.</summary>
    internal Task FinishTyping() => _host.FinishTypingOnPage();

    private OutgoingCopy Unchanged(PdfDocument original) =>
        new(original, original, _documentService.CurrentFilePath, _documentService.GetReEncryptionOptions(), safetyReport: null);

    private PdfDocument RequireDocument() =>
        _documentService.GetCurrentDocument() ?? throw new InvalidOperationException("No document loaded.");
}

/// <summary>The message when a redaction failed and nothing was written (#1989).</summary>
internal static class RedactionsNotApplied
{
    public const string Title = "Redactions Not Applied";

    public static string Message(Exception ex, int count) =>
        $"Could not create the redacted copy: {ex.Message}\n\n" +
        $"Nothing was removed and no file was written. Your {count} marked {(count == 1 ? "area is" : "areas are")} " +
        "still pending; fix the problem and choose Apply Redactions again.";
}
