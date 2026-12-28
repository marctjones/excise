using System;
using System.IO;
using System.Threading.Tasks;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.SingleView;
using Excise.Core.Signatures;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>Giving another app the document as it is on screen (#2695).</summary>
internal sealed class DocumentShareActions
{
    private readonly MainWindowViewModel _vm;
    private readonly OpenDocument _document;
    private bool _isSharing;

    internal DocumentShareActions(MainWindowViewModel vm, OpenDocument document)
    {
        _vm = vm;
        _document = document;
    }

    /// <summary>Null where the app has nothing to share with.</summary>
    internal SharedCopies? SharedCopies { get; set; }

    /// <summary>
    /// Share a copy that has the unsaved changes in it. The open document and its file stay as they
    /// are, and the changes are still unsaved.
    /// </summary>
    internal async Task ShareAsync()
    {
        if (_isSharing || SharedCopies is not { } shared || !_vm._documentService.IsDocumentLoaded)
            return;

        _isSharing = true;
        string? path = null;
        var isShared = false;
        try
        {
            var marked = await _vm.OutgoingCopies.AskAsync();
            if (marked == MarkedAreasDecision.Cancel)
                return;
            path = shared.NewPath(Path.GetFileName(_document.WorkingPath));
            if (!await WriteCopyToShareAsync(path, marked))
                return;
            shared.Share(path);
            isShared = true;
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _vm._logger.LogError(ex, "Could not share the document");
            _vm._toastService.ShowError("The document could not be shared", ex.Message);
        }
#pragma warning restore CA1031
        finally
        {
            _isSharing = false;
            if (path != null && !isShared)
                shared.Discard(path);
        }
    }

    /// <returns>False when the user was asked or told something and there is no copy to share.</returns>
    private async Task<bool> WriteCopyToShareAsync(string path, MarkedAreasDecision marked)
    {
        var openFile = _document.WorkingPath;
        // The file's own bytes, because writing it anew would break signatures in it.
        if (!_document.FileState.DiffersFromFile)
        {
            await Task.Run(() => File.Copy(openFile, path));
            return true;
        }

        if (_vm._documentService.HasSignatures)
        {
            var (answers, reason) = _document.AnswersForSignedFile();
            if (answers != null)
            {
                var expected = _vm._documentService.GetCurrentDocument()!.SourceFileState;
                await Task.Run(() => answers.Save(openFile, path, expected));
                return true;
            }
            var signers = SigningRules.For(_vm._documentService.GetCurrentDocument()!).Signers;
            if (!await _vm._dialogService.ShowConfirmAsync(
                    "Document Is Digitally Signed",
                    $"{reason} The copy you share will have your changes, which breaks {SignatureText.SignatureOf(signers)} in it. Share it anyway?".TrimStart()))
                return false;
        }

        using var copy = await _vm.OutgoingCopies.PrepareAsync(marked, alwaysCopy: true);
        if (copy == null)
            return false;
        await Task.Run(() => copy.Document.Save(path, copy.Encryption));
        await _vm.OutgoingCopies.ReportAsync(copy, Path.GetFileName(path));
        return true;
    }
}
