using ReactiveUI;
using System.Reactive;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Excise.App.Services.Host;
using Excise.App.Services;
using Excise.Assembly;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Rendering;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>Document ▸ Reduce File Size… (#1550).</summary>
/// <remarks>
/// <para>Always writes a NEW file the user picks; the open document and its
/// source file are never changed, and the new file is not opened in their
/// place. The lossy presets are not reversible, so the original has to stay
/// where it is.</para>
/// <para>Runs only on saved content: a document with unsaved edits is refused,
/// so the copy is exactly "the file on disk, smaller" and the size comparison
/// the user sees is against that file. The optimizer itself works on a copy
/// reopened from an ordinary save (<see cref="PdfDocumentOptimizer.SaveOptimizedCopy"/>),
/// so it cannot see anything a save would not write — including text a
/// redaction removed.</para>
/// </remarks>
internal sealed class ReduceFileSizeActions
{
    private readonly ILogger _logger;
    private readonly OpenDocument _document;
    private readonly PdfDocumentService _documentService;
    private readonly IFilePicker _filePicker;
    private readonly IDialogPresenter _dialogs;
    private readonly IUserDialogService _dialogService;
    private readonly Action<string> _showStatus;

    internal ReduceFileSizeActions(
        ILogger logger,
        OpenDocument document,
        PdfDocumentService documentService,
        IFilePicker filePicker,
        IDialogPresenter dialogs,
        IUserDialogService dialogService,
        Action<string> showStatus)
    {
        _logger = logger;
        _document = document;
        _documentService = documentService;
        _filePicker = filePicker;
        _dialogs = dialogs;
        _dialogService = dialogService;
        _showStatus = showStatus;
        ReduceFileSizeCommand = ReactiveCommand.CreateFromTask(ReduceFileSizeAsync);
        ReduceFileSizeCommand.ThrownExceptions.Subscribe(ex =>
            _logger.LogError(ex, "ReduceFileSizeCommand threw exception"));
    }

    /// <summary>#1550 — write a smaller copy of the document.</summary>
    public ReactiveCommand<Unit, Unit> ReduceFileSizeCommand { get; }

    internal Func<PdfOptimizationPreset?>? PresetOverride { get; set; }

    internal async Task ReduceFileSizeAsync()
    {
        var document = _documentService.GetCurrentDocument();
        if (document == null)
            return;

        if (_document.FileState.HasUnsavedChanges)
        {
            await _dialogService.ShowMessageAsync(
                Strings.ReduceFileSize,
                Strings.SaveYourChangesFirstReduceFile);
            return;
        }

        var preset = PresetOverride != null
            ? PresetOverride()
            : await PromptForReduceFileSizePresetAsync();
        if (preset is not { } chosen)
        {
            _logger.LogInformation("Reduce File Size cancelled");
            return;
        }

        var outputPath = await _filePicker.SaveFileAsync(new SaveFileRequest
        {
            Title = Strings.SaveSmallerCopy,
            DefaultExtension = "pdf",
            SuggestedFileName = SuggestReducedFilename(_document.SuggestionPath),
            SuggestedStartDirectory = FormFieldActions.SuggestedStartDirectoryOf(_document.SuggestionPath),
            Filters = new[] { FilePickerFilters.Pdf },
        });
        if (outputPath is not { Length: > 0 })
            return;

        if (!string.IsNullOrWhiteSpace(_document.WorkingPath)
            && string.Equals(
                Path.GetFullPath(outputPath),
                Path.GetFullPath(_document.WorkingPath),
                OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal))
        {
            await _dialogService.ShowMessageAsync(
                Strings.ReduceFileSize,
                Strings.ChooseADifferentFileNameReduce);
            return;
        }

        await ReduceFileSizeToAsync(outputPath, chosen);
    }

    private async Task<PdfOptimizationPreset?> PromptForReduceFileSizePresetAsync()
    {
        if (!_dialogs.HasOwner)
        {
            _logger.LogWarning("Could not get main window for the Reduce File Size dialog");
            return null;
        }

        var dialogViewModel = new ReduceFileSizeDialogViewModel();
        await _dialogs.ShowDialogAsync(dialogViewModel);
        return dialogViewModel.Confirmed ? dialogViewModel.Selected.Preset : null;
    }

    internal async Task<PdfOptimizationResult?> ReduceFileSizeToAsync(string outputPath, PdfOptimizationPreset preset)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        var document = _documentService.GetCurrentDocument();
        if (document == null)
            return null;

        await _documentService.WaitForAllPagesAsync();
        var saved = document.SaveToBytes();
        var encryption = _documentService.GetReEncryptionOptions();
        var beforeBytes = !string.IsNullOrWhiteSpace(_document.WorkingPath) && File.Exists(_document.WorkingPath)
            ? new FileInfo(_document.WorkingPath).Length
            : saved.LongLength;

        _showStatus(Strings.ReducingFileSize);
        PdfOptimizationResult result;
        try
        {
            var options = PdfOptimizationOptions.ForPreset(preset, PdfImageCodecs.CreateJpegCodec());
            result = await Task.Run(() =>
                PdfDocumentOptimizer.SaveOptimizedCopy(saved, outputPath, options, encryption));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError(ex, "Reduce File Size failed");
            _showStatus(string.Empty);
            await _dialogService.ShowMessageAsync(Strings.ReduceFileSize, UiText.Format(Strings.CouldNotWriteTheSmallerCopy, ex.Message));
            return null;
        }

        _showStatus(string.Empty);
        _logger.LogInformation(
            "Reduce File Size ({Preset}): {Before} -> {After} bytes",
            preset, beforeBytes, result.OutputSizeBytes);
        var summary = DescribeReduceFileSizeResult(outputPath, beforeBytes, result);
        var certification = Excise.Core.Document.Signing.CertificationStripper.Describe(document.CertificationRemovals).ToList();
        if (document.DescribeUnreadableObjects() is { } lost)
            certification.Add(lost);
        if (certification.Count > 0)
            summary += Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, certification);
        await _dialogService.ShowMessageAsync(Strings.ReduceFileSize, summary);
        return result;
    }

    internal static string DescribeReduceFileSizeResult(string outputPath, long beforeBytes, PdfOptimizationResult result)
    {
        var text = new StringBuilder();
        var ratio = beforeBytes > 0 ? (double)result.OutputSizeBytes / beforeBytes : 1.0;
        text.Append(CultureInfo.CurrentCulture,
            $"{FormatFileSize(beforeBytes)} → {FormatFileSize(result.OutputSizeBytes)} ");
        text.Append(ratio < 1.0 ? UiText.Format(Strings.Smaller, (1.0 - ratio) * 100.0) : Strings.NotSmaller);
        text.AppendLine();
        text.AppendLine();
        text.AppendLine(UiText.Format(Strings.SavedTo, outputPath));
        if (result.ImagesDownsampled > 0)
            text.AppendLine(UiText.Format(Strings.ImageSDownsampled, result.ImagesDownsampled));
        var skipped = result.ImagesSkipped.Values.Sum();
        if (skipped > 0)
            text.AppendLine(UiText.Format(Strings.HighResolutionImageSLeftUnchanged, skipped));
        if (ratio >= 1.0)
            text.AppendLine(Strings.ThisDocumentIsAlreadyStoredCompactly);
        foreach (var warning in result.Warnings)
            text.AppendLine(warning);
        return text.ToString().TrimEnd();
    }

    internal static string FormatFileSize(long bytes) => bytes switch
    {
        >= 1024 * 1024 => UiText.Format(Strings.MB2, bytes / (1024.0 * 1024.0)),
        >= 1024 => UiText.Format(Strings.KB2, bytes / 1024.0),
        _ => UiText.Format(Strings.Bytes2, bytes),
    };

    internal static string SuggestReducedFilename(string currentFilePath)
    {
        if (string.IsNullOrWhiteSpace(currentFilePath))
            return "document_reduced.pdf";

        return $"{Path.GetFileNameWithoutExtension(currentFilePath)}_reduced.pdf";
    }
}
