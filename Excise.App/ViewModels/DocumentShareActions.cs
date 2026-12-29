using System;
using System.IO;
using System.Threading.Tasks;
using Excise.App.Models;
using Excise.App.Services.Host;
using Excise.App.Services;
using Excise.App.SingleView;
using Excise.Core.Signatures;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>Giving another app the document as it is on screen (#2695).</summary>
internal sealed class DocumentShareActions
{
    private readonly ILogger _logger;
    private readonly OpenDocument _document;
    private readonly PdfDocumentService _documentService;
    private readonly OutgoingCopyActions _outgoingCopies;
    private readonly IUserDialogService _dialogService;
    private readonly ToastService _toastService;
    private bool _isSharing;

    internal DocumentShareActions(
        ILogger logger,
        OpenDocument document,
        PdfDocumentService documentService,
        OutgoingCopyActions outgoingCopies,
        IUserDialogService dialogService,
        ToastService toastService)
    {
        _logger = logger;
        _document = document;
        _documentService = documentService;
        _outgoingCopies = outgoingCopies;
        _dialogService = dialogService;
        _toastService = toastService;
    }

    /// <summary>Null where the app has nothing to share with.</summary>
    internal SharedCopies? SharedCopies { get; set; }

    /// <summary>
    /// Share a copy that has the unsaved changes in it. The open document and its file stay as they
    /// are, and the changes are still unsaved.
    /// </summary>
    internal async Task ShareAsync()
    {
        if (_isSharing || SharedCopies is not { } shared || !_documentService.IsDocumentLoaded)
            return;

        _isSharing = true;
        string? path = null;
        var isShared = false;
        try
        {
            var marked = await _outgoingCopies.AskAsync();
            if (marked == MarkedAreasDecision.Cancel)
                return;
            path = shared.NewPath(Path.GetFileName(_document.FileState.DiffersFromFile ? _document.WorkingPath : UnchangedFile));
            if (!await WriteCopyToShareAsync(path, marked))
                return;
            shared.Share(path);
            isShared = true;
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not share the document");
            _toastService.ShowError("The document could not be shared", ex.Message);
        }
#pragma warning restore CA1031
        finally
        {
            _isSharing = false;
            if (path != null && !isShared)
                shared.Discard(path);
        }
    }

    /// <summary>What to share when nothing was edited: a signed file whole, because its signature is around the PDF.</summary>
    private string UnchangedFile =>
        _document.Image is { IsSignedFile: true } signed && File.Exists(signed.ImagePath) ? signed.ImagePath : _document.WorkingPath;

    /// <returns>False when the user was asked or told something and there is no copy to share.</returns>
    private async Task<bool> WriteCopyToShareAsync(string path, MarkedAreasDecision marked)
    {
        var openFile = _document.WorkingPath;
        // The file's own bytes, because writing it anew would break signatures in it.
        if (!_document.FileState.DiffersFromFile)
        {
            await _documentService.WaitForAllPagesAsync();
            var unchanged = UnchangedFile;
            await Task.Run(() => File.Copy(unchanged, path));
            return true;
        }

        if (_documentService.HasSignatures)
        {
            var (answers, reason) = _document.AnswersForSignedFile();
            if (answers != null)
            {
                var expected = _documentService.GetCurrentDocument()!.SourceFileState;
                await Task.Run(() => answers.Save(openFile, path, expected));
                return true;
            }
            var signers = SigningRules.For(_documentService.GetCurrentDocument()!).Signers;
            if (!await _dialogService.ShowConfirmAsync(
                    "Document Is Digitally Signed",
                    $"{reason} The copy you share will have your changes, which breaks {SignatureText.SignatureOf(signers)} in it. Share it anyway?".TrimStart()))
                return false;
        }

        using var copy = await _outgoingCopies.PrepareAsync(marked, alwaysCopy: true);
        if (copy == null)
            return false;
        await Task.Run(() => copy.Document.Save(path, copy.Encryption));
        await _outgoingCopies.ReportAsync(copy, Path.GetFileName(path));
        return true;
    }
}
