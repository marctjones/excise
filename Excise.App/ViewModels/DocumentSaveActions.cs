using System.IO;
using System.Threading.Tasks;
using Excise.App.Services;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// Save and Save As (#2814): decide with the user where the document goes, and whether it may.
/// <see cref="DocumentWriteActions"/> then writes it.
/// </summary>
internal sealed class DocumentSaveActions
{
    private readonly ILogger _logger;
    private readonly OpenDocument _document;
    private readonly DocumentWriteActions _writer;
    private readonly WriteBackActions _writeBack;
    private readonly OutgoingCopyActions _outgoingCopies;
    private readonly CertificateSigningActions _signing;
    private readonly DocumentFilePicker _picker;
    private readonly FilenameSuggestionService _filenames;
    private readonly IUserDialogService _dialogService;
    private readonly ToastService _toastService;
    private readonly PageTyping _typing;
    private readonly IDocumentSaveHost _host;

    internal DocumentSaveActions(
        ILogger logger,
        OpenDocument document,
        DocumentWriteActions writer,
        WriteBackActions writeBack,
        OutgoingCopyActions outgoingCopies,
        CertificateSigningActions signing,
        DocumentFilePicker picker,
        FilenameSuggestionService filenames,
        IUserDialogService dialogService,
        ToastService toastService,
        PageTyping typing,
        IDocumentSaveHost host)
    {
        _logger = logger;
        _document = document;
        _writer = writer;
        _writeBack = writeBack;
        _outgoingCopies = outgoingCopies;
        _signing = signing;
        _picker = picker;
        _filenames = filenames;
        _dialogService = dialogService;
        _toastService = toastService;
        _typing = typing;
        _host = host;
    }

    /// <param name="original">
    /// The answer to "replace the file you opened?" when a prompt already got it (#2614); null asks.
    /// </param>
    /// <param name="marks">The answer about areas marked for redaction, likewise (#2617).</param>
    /// <returns>True when the open file was written over.</returns>
    internal async Task<bool> SaveFileAsync(
        SaveOverOriginalDecision? original = null, MarkedAreasDecision? marks = null)
    {
        _logger.LogInformation("Save command triggered");

        if (!_document.IsLoaded)
        {
            _logger.LogWarning("Cannot save: No document loaded");
            return false;
        }

        // #2284: text still being typed is an edit, so it must count before the route is chosen;
        // otherwise an original whose only edit is that text would seem to have nothing to save.
        await _typing.Finish();

        // With nothing to save, writing would replace the original with a rewritten file all the
        // same, without its signatures: a form's only edit had been refused, and Save took the
        // certification off the author's file.
        if (_document.FileState.SaveRoute == SaveRoute.InPlace && _document.FileState.IsOriginalFile && !_document.FileState.HasUnsavedChanges)
        {
            _logger.LogInformation("Save: the original has no unsaved changes, so it is not written");
            _toastService.ShowInfo("There are no changes to save");
            return false;
        }

        // The last save is in the app's copy and did not get further (#2679): saving again would
        // change nothing in it, and could break its signatures.
        if (_document.FileState.IsNotWrittenBack && !_document.FileState.DiffersFromFile && !_document.FileState.IsTemporaryCopy)
            return await _writeBack.WriteBackAsync(_document.WorkingPath);

        // #2617: a file made with Save As is written over as it is, marked content included. An
        // original with marks takes the redacted-copy route below, so there is nothing to ask.
        if (_document.FileState.SaveRoute == SaveRoute.InPlace)
        {
            switch (marks ?? await _outgoingCopies.AskBeforeSaveAsync())
            {
                case MarkedAreasDecision.Redact:
                    await _host.ApplyAllRedactionsAsync();
                    return false;
                case MarkedAreasDecision.Cancel:
                    _logger.LogInformation("Save cancelled: areas are marked for redaction");
                    return false;
            }
        }

        var (proceed, answers) = await _signing.ConfirmProceedIfDocumentSignedAsync();
        if (!proceed)
        {
            _logger.LogInformation("Save cancelled: user declined the signed-document warning");
            return false;
        }

        // CRITICAL: an original is only replaced after the user agreed to it (#2599), and never
        // by a redaction: pending ones force the redacted-copy workflow.
        switch (_document.FileState.SaveRoute)
        {
            case SaveRoute.RedactedCopy:
                _logger.LogInformation("Original file with pending redactions detected - triggering redacted-copy workflow");
                await _host.ApplyAllRedactionsAsync();
                return false;
            case SaveRoute.SaveAsCopy:
                _logger.LogInformation("The open file must not be written over - triggering Save As workflow");
                if (_writeBack.Copies?.IsReadOnly(_document.WorkingPath) == true && !await _writeBack.ConfirmSaveCopyOfReadOnlyAsync())
                    return false;
                await SaveAsAsync();
                return false;
            case SaveRoute.AskToReplaceOriginal:
                switch (original ?? await AskToReplaceOriginalAsync())
                {
                    case SaveOverOriginalDecision.Replace:
                        _document.FileState.MayReplaceOriginal = true;
                        break;
                    case SaveOverOriginalDecision.SaveCopy:
                        await SaveAsAsync();
                        return false;
                    default:
                        _logger.LogInformation("Save cancelled: the original is not replaced");
                        return false;
                }
                break;
        }

        return await _writer.WriteAsync(null, answers);
    }

    internal Task<SaveOverOriginalDecision> AskToReplaceOriginalAsync() =>
        _dialogService.AskToReplaceOriginalAsync(
            "Replace the Original?",
            $"Saving replaces {Path.GetFileName(_document.WorkingPath)} with your edited version. "
            + "To keep the file as it was, save a copy instead. Excise won't ask again while this document is open.");

    // File Menu Commands

    internal async Task SaveAsAsync()
    {
        _logger.LogInformation("Save As command triggered");

        if (!_document.IsLoaded)
        {
            _logger.LogWarning("Cannot save: No document loaded");
            return;
        }

        await _typing.Finish();
        switch (await _outgoingCopies.AskBeforeSaveAsync()) // #2617
        {
            case MarkedAreasDecision.Redact:
                await _host.ApplyAllRedactionsAsync();
                return;
            case MarkedAreasDecision.Cancel:
                _logger.LogInformation("Save As cancelled: areas are marked for redaction");
                return;
        }

        // Route through the shared picker helper rather than reaching for the
        // storage provider inline. It is behaviourally identical (same title,
        // extension, file-type patterns) but honours DocumentFilePicker.PickSavePdfPathOverride,
        // the #816 test seam that Combine/Extract already use.
        //
        // Without this, SaveAsCommand — the Save As a user actually clicks —
        // was unreachable from a headless test: GetStorageProvider() returns
        // null there, so the command returned having written nothing. Every GUI
        // test that wanted to save therefore called SaveFileAsAsync(path)
        // directly, which cannot catch the command being mis-wired.
        var filePath = await _picker.PickSavePdfPathAsync("Save PDF As", _document.Image != null
            ? Path.GetFileName(_document.SuggestionPath)
            : _filenames.SuggestCopyFilename(_document.WorkingPath), isSaveAs: true);

        if (string.IsNullOrWhiteSpace(filePath))
        {
            _logger.LogInformation("Save As dialog cancelled or unavailable");
            return;
        }

        await SaveFileAsAsync(filePath);
    }

    internal async Task SaveFileAsAsync(string filePath)
    {
        _logger.LogInformation("Saving document to: {FilePath}", filePath);

        await _typing.Finish();
        var (proceed, answers) = await _signing.ConfirmProceedIfDocumentSignedAsync();
        if (!proceed)
        {
            _logger.LogInformation("Save cancelled: user declined the signed-document warning");
            await _writeBack.AbandonSaveAsAsync(filePath);
            return;
        }

        await _writer.WriteAsync(filePath, answers);
    }
}
