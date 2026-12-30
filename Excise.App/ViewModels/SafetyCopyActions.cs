using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.HiddenContent;
using Excise.Core.IO;
using Excise.Core.Safety;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// Save Cleaned Copy in the banner of a hostile or damaged file: says what the copy will lose, asks where it goes,
/// and writes it in the background. The open document and its file stay as they are.
/// </summary>
internal sealed class SafetyCopyActions(
    ILogger logger,
    PdfDocumentService documentService,
    OutgoingCopyActions outgoing,
    IFilePicker filePicker,
    IUserDialogService dialogService,
    ToastService toastService,
    IHiddenContentHost host)
{
    private bool _isRunning;

    /// <param name="found">What the banner is about.</param>
    /// <param name="wasRepaired">The document could only be opened by repairing it.</param>
    /// <param name="hasXfa">It has an XFA form, whose scripts the scan doesn't count.</param>
    internal async Task SaveAsync(IReadOnlyList<SafetyFinding> found, bool wasRepaired, bool hasXfa)
    {
        if (_isRunning || !documentService.IsDocumentLoaded
            || !host.EnsureDocumentPermission(DocumentAction.ModifyContents, Strings.RemovingHarmfulParts))
            return;
        _isRunning = true;
        try
        {
            if (!await dialogService.ShowConfirmAsync(
                    Strings.SaveCleanedCopy2, Question(found, wasRepaired, hasXfa, documentService.HasSignatures), Strings.SaveTheCopy))
                return;
            var decision = await outgoing.AskAsync();
            if (decision == MarkedAreasDecision.Cancel)
                return;
            var source = documentService.CurrentFilePath;
            var path = await outgoing.PickNewFileAsync(() => filePicker.SaveFileAsync(new SaveFileRequest
            {
                Title = Strings.SaveCleanedCopy2,
                DefaultExtension = "pdf",
                SuggestedFileName = HiddenContentPaneViewModel.SuggestedName(source),
                SuggestedStartDirectory = FormFieldActions.SuggestedStartDirectoryOf(source ?? string.Empty),
                Filters = [FilePickerFilters.Pdf],
            }));
            if (path == null)
                return;

            using var copy = await outgoing.PrepareAsync(decision);
            if (copy == null)
                return;
            var read = copy.Bytes();
            var encryption = copy.Encryption;
            SafetyCleanedCopy? cleaned = null;
            await outgoing.WriteAsync(() =>
            {
                cleaned = SafetyCleaner.Clean(new MemoryStream(read()), encryption: encryption);
                AtomicFileReplace.Write(path, stream => stream.Write(cleaned.Bytes));
            });
            logger.LogInformation("Saved a cleaned copy to {Path}", path);

            await outgoing.ReportAsync(copy, path);
            await dialogService.ShowMessageAsync(Strings.CleanedCopySaved, ResultMessage(path, cleaned!, wasRepaired));
            toastService.ShowSuccess(Strings.CleanedCopySaved2, Path.GetFileName(path),
                ToastService.ToastAction.Open(path, host.OpenSavedFileAsync));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not save a cleaned copy");
            toastService.ShowError(Strings.TheCleanedCopyWasNotSaved, ex.Message);
        }
#pragma warning restore CA1031
        finally
        {
            _isRunning = false;
        }
    }

    /// <summary>What the copy leaves out, and what goes with it that the user may want.</summary>
    internal static string Question(IReadOnlyList<SafetyFinding> found, bool wasRepaired, bool hasXfa, bool hasSignatures)
    {
        var suspicious = SafetyWords.Suspicious(found);
        var losses = new List<string>();
        if (suspicious.Count > 0 && (hasXfa || found.Any(f =>
                f.Kind is SafetyFindingKind.Scripts or SafetyFindingKind.AttackScript or SafetyFindingKind.ScriptActsByItself)))
            losses.Add(Strings.CleaningRemovesScripts);
        if (found.Any(f => f.Kind is SafetyFindingKind.AttachedProgram or SafetyFindingKind.MisleadingAttachmentName))
            losses.Add(Strings.CleaningRemovesAttachments);
        if (hasSignatures)
            losses.Add(Strings.CleaningRemovesSignatures);

        var text = new SafetyText();
        text.Paragraph(Strings.CleaningMakesACopy);
        text.Section(Strings.LeftOutOfTheCopy, [.. suspicious.Select(f => f.Text)]);
        text.Section(Strings.TheCopyAlsoLoses, losses);
        if (wasRepaired)
            text.Paragraph(Strings.TheCopyHoldsWhatCouldBeRead);
        text.Paragraph(Strings.TheCopyMayStillBeHarmful);
        return text.ToString();
    }

    /// <summary>What was removed and what is still there. It never says that the copy is safe.</summary>
    internal static string ResultMessage(string path, SafetyCleanedCopy copy, bool wasRepaired)
    {
        var text = new SafetyText();
        text.Paragraph(UiText.Format(Strings.SavedTo, path));
        if (wasRepaired)
            text.Paragraph(Strings.TheCopyHoldsWhatCouldBeRead);
        var removed = copy.Removed.Select(f => f.Text).ToList();
        if (copy.ScriptsRemoved > 0)
            removed.Add($"{HiddenContentWords.FullTitle(HiddenContentChoice.Scripts)}: {copy.ScriptsRemoved}");
        if (copy.AttachmentsRemoved > 0)
            removed.Add($"{HiddenContentWords.FullTitle(HiddenContentChoice.Attachments)}: {copy.AttachmentsRemoved}");
        text.Section(Strings.Removed3, removed);
        text.Section(Strings.StillInTheCopy, [.. copy.Left.Select(f => f.Text), .. copy.NotRemoved.Select(n => n.RefusedReason ?? n.Carrier)]);
        if (copy.SignaturesRemoved > 0)
            text.Paragraph(SignatureText.RemovedFromCopy(copy.SignaturesRemoved));
        text.Paragraph(Strings.TheCopyMayStillBeHarmful);
        return text.ToString();
    }
}
