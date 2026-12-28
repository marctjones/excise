using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Excise.App.Services.Host;
using Excise.Core.Writing;
using Excise.Rendering;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>Document ▸ Reduce File Size… (#1550).</summary>
internal sealed class ReduceFileSizeActions
{
    private readonly MainWindowViewModel _vm;
    private readonly OpenDocument _document;

    internal ReduceFileSizeActions(MainWindowViewModel vm, OpenDocument document)
    {
        _vm = vm;
        _document = document;
    }

    internal Func<PdfOptimizationPreset?>? PresetOverride { get; set; }

    internal async Task ReduceFileSizeAsync()
    {
        var document = _vm._documentService.GetCurrentDocument();
        if (document == null)
            return;

        if (_document.FileState.HasUnsavedChanges)
        {
            await _vm._dialogService.ShowMessageAsync(
                "Reduce File Size",
                "Save your changes first. Reduce File Size makes a smaller copy of the saved file, " +
                "so the edits on screen would not be in it.");
            return;
        }

        var preset = PresetOverride != null
            ? PresetOverride()
            : await PromptForReduceFileSizePresetAsync();
        if (preset is not { } chosen)
        {
            _vm._logger.LogInformation("Reduce File Size cancelled");
            return;
        }

        var outputPath = await _vm._filePicker.SaveFileAsync(new SaveFileRequest
        {
            Title = "Save Smaller Copy",
            DefaultExtension = "pdf",
            SuggestedFileName = SuggestReducedFilename(_document.SuggestionPath),
            SuggestedStartDirectory = MainWindowViewModel.SuggestedStartDirectoryOf(_document.SuggestionPath),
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
            await _vm._dialogService.ShowMessageAsync(
                "Reduce File Size",
                "Choose a different file name. Reduce File Size never replaces the original.");
            return;
        }

        await ReduceFileSizeToAsync(outputPath, chosen);
    }

    private async Task<PdfOptimizationPreset?> PromptForReduceFileSizePresetAsync()
    {
        if (!_vm._dialogs.HasOwner)
        {
            _vm._logger.LogWarning("Could not get main window for the Reduce File Size dialog");
            return null;
        }

        var dialogViewModel = new ReduceFileSizeDialogViewModel();
        await _vm._dialogs.ShowDialogAsync(dialogViewModel);
        return dialogViewModel.Confirmed ? dialogViewModel.Selected.Preset : null;
    }

    internal async Task<PdfOptimizationResult?> ReduceFileSizeToAsync(string outputPath, PdfOptimizationPreset preset)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        var document = _vm._documentService.GetCurrentDocument();
        if (document == null)
            return null;

        var saved = document.SaveToBytes();
        var encryption = _vm._documentService.GetReEncryptionOptions();
        var beforeBytes = !string.IsNullOrWhiteSpace(_document.WorkingPath) && File.Exists(_document.WorkingPath)
            ? new FileInfo(_document.WorkingPath).Length
            : saved.LongLength;

        _vm.OperationStatus = "Reducing file size…";
        PdfOptimizationResult result;
        try
        {
            var options = PdfOptimizationOptions.ForPreset(preset, PdfImageCodecs.CreateJpegCodec());
            result = await Task.Run(() =>
                PdfDocumentOptimizer.SaveOptimizedCopy(saved, outputPath, options, encryption));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _vm._logger.LogError(ex, "Reduce File Size failed");
            _vm.OperationStatus = string.Empty;
            await _vm._dialogService.ShowMessageAsync("Reduce File Size", $"Could not write the smaller copy: {ex.Message}");
            return null;
        }

        _vm.OperationStatus = string.Empty;
        _vm._logger.LogInformation(
            "Reduce File Size ({Preset}): {Before} -> {After} bytes",
            preset, beforeBytes, result.OutputSizeBytes);
        var summary = DescribeReduceFileSizeResult(outputPath, beforeBytes, result);
        var certification = Excise.Core.Signatures.CertificationStripper.Describe(document.CertificationRemovals).ToList();
        if (document.DescribeUnreadableObjects() is { } lost)
            certification.Add(lost);
        if (certification.Count > 0)
            summary += Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, certification);
        await _vm._dialogService.ShowMessageAsync("Reduce File Size", summary);
        return result;
    }

    internal static string DescribeReduceFileSizeResult(string outputPath, long beforeBytes, PdfOptimizationResult result)
    {
        var text = new StringBuilder();
        var ratio = beforeBytes > 0 ? (double)result.OutputSizeBytes / beforeBytes : 1.0;
        text.Append(CultureInfo.CurrentCulture,
            $"{FormatFileSize(beforeBytes)} → {FormatFileSize(result.OutputSizeBytes)}");
        text.Append(ratio < 1.0
            ? string.Format(CultureInfo.CurrentCulture, " ({0:0}% smaller)", (1.0 - ratio) * 100.0)
            : " (not smaller)");
        text.AppendLine();
        text.AppendLine();
        text.AppendLine(CultureInfo.CurrentCulture, $"Saved to {outputPath}");
        if (result.ImagesDownsampled > 0)
            text.AppendLine(CultureInfo.CurrentCulture, $"{result.ImagesDownsampled} image(s) downsampled.");
        var skipped = result.ImagesSkipped.Values.Sum();
        if (skipped > 0)
            text.AppendLine(CultureInfo.CurrentCulture, $"{skipped} high-resolution image(s) left unchanged.");
        if (ratio >= 1.0)
            text.AppendLine("This document is already stored compactly.");
        foreach (var warning in result.Warnings)
            text.AppendLine(warning);
        return text.ToString().TrimEnd();
    }

    internal static string FormatFileSize(long bytes) => bytes switch
    {
        >= 1024 * 1024 => string.Format(CultureInfo.CurrentCulture, "{0:0.0} MB", bytes / (1024.0 * 1024.0)),
        >= 1024 => string.Format(CultureInfo.CurrentCulture, "{0:0} KB", bytes / 1024.0),
        _ => string.Format(CultureInfo.CurrentCulture, "{0} bytes", bytes),
    };

    internal static string SuggestReducedFilename(string currentFilePath)
    {
        if (string.IsNullOrWhiteSpace(currentFilePath))
            return "document_reduced.pdf";

        return $"{Path.GetFileNameWithoutExtension(currentFilePath)}_reduced.pdf";
    }
}
