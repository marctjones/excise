using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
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
    internal async Task SaveAsync(IReadOnlyList<SafetyFinding> found, bool wasRepaired)
    {
        if (_isRunning || !documentService.IsDocumentLoaded
            || !host.EnsureDocumentPermission(DocumentAction.ModifyContents, Strings.RemovingHarmfulParts))
            return;
        _isRunning = true;
        try
        {
            if (!await dialogService.ShowConfirmAsync(Strings.SaveACleanedCopyQuestion, Question(found, documentService.HasSignatures)))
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

    /// <summary>What the copy will lose that the user may want.</summary>
    internal static string Question(IReadOnlyList<SafetyFinding> found, bool hasSignatures)
    {
        var lines = new List<string> { Strings.CleaningMakesACopy };
        if (found.Any(f => f.Level == SafetyLevel.Suspicious))
            lines.Add(Strings.CleaningRemovesScripts);
        if (found.Any(f => f.Kind is SafetyFindingKind.AttachedProgram or SafetyFindingKind.MisleadingAttachmentName))
            lines.Add(Strings.CleaningRemovesAttachments);
        if (hasSignatures)
            lines.Add(Strings.CleaningRemovesSignatures);
        lines.Add(Strings.TheCopyMayStillBeHarmful);
        return string.Join(Environment.NewLine + Environment.NewLine, lines);
    }

    /// <summary>What was removed and what is still there. It never says that the copy is safe.</summary>
    internal static string ResultMessage(string path, SafetyCleanedCopy copy, bool wasRepaired)
    {
        var text = new StringBuilder();
        text.AppendLine(UiText.Format(Strings.SavedTo, path));
        if (wasRepaired)
            Paragraph(Strings.TheCopyHoldsWhatCouldBeRead);
        var removed = copy.Removed.Select(f => f.Text).ToList();
        if (copy.ScriptsRemoved > 0)
            removed.Add($"{HiddenContentWords.FullTitle(HiddenContentChoice.Scripts)}: {copy.ScriptsRemoved}");
        if (copy.AttachmentsRemoved > 0)
            removed.Add($"{HiddenContentWords.FullTitle(HiddenContentChoice.Attachments)}: {copy.AttachmentsRemoved}");
        Section(Strings.Removed3, removed);
        Section(Strings.StillInTheCopy, [.. copy.Left.Select(f => f.Text), .. copy.NotRemoved.Select(n => n.RefusedReason ?? n.Carrier)]);
        if (copy.SignaturesRemoved > 0)
            Paragraph(SignatureText.RemovedFromCopy(copy.SignaturesRemoved));
        Paragraph(Strings.TheCopyMayStillBeHarmful);
        return text.ToString().TrimEnd();

        void Section(string title, List<string> lines)
        {
            if (lines.Count == 0)
                return;
            Paragraph(title + ":");
            foreach (var line in lines)
                text.AppendLine("• " + line);
        }

        void Paragraph(string line) => text.AppendLine().AppendLine(line);
    }
}
