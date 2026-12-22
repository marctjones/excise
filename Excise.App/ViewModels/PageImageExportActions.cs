using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Core.Encryption;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// File ▸ Export ▸ Current Page as Image… and All Pages as Images… Each entry point reads the
/// target page once and checks the document's /P extract bit (#642, #1650). Moved out of the
/// main view-model (#2381).
/// </summary>
internal sealed class PageImageExportActions
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly DocumentImageExportWorkflowService _imageExportWorkflow;
    private readonly IFilePicker _filePicker;
    private readonly DocumentPermissionGate _permissions;
    private readonly OutgoingCopyActions _outgoing;
    private readonly IUserDialogService _dialogService;
    private readonly ToastService _toastService;
    private readonly IPageImageExportHost _host;

    public PageImageExportActions(
        ILogger logger,
        PdfDocumentService documentService,
        DocumentImageExportWorkflowService imageExportWorkflow,
        IFilePicker filePicker,
        DocumentPermissionGate permissions,
        OutgoingCopyActions outgoing,
        IUserDialogService dialogService,
        ToastService toastService,
        IPageImageExportHost host)
    {
        _logger = logger;
        _documentService = documentService;
        _imageExportWorkflow = imageExportWorkflow;
        _filePicker = filePicker;
        _permissions = permissions;
        _outgoing = outgoing;
        _dialogService = dialogService;
        _toastService = toastService;
        _host = host;
    }

    internal async Task ExportCurrentPageAsync()
    {
        // #1650: read the target page ONCE — the file name, the render and the
        // log line must all name the same page, and the viewport can scroll
        // while the save picker is open.
        var exportPageIndex = _host.CommandTargetPageIndex;
        _logger.LogInformation("Export current page command triggered (page {PageNumber})", exportPageIndex + 1);

        if (!_documentService.IsDocumentLoaded || string.IsNullOrEmpty(_host.CurrentFilePath))
        {
            _logger.LogWarning("Cannot export: No document loaded");
            return;
        }

        if (!_permissions.EnsureDocumentPermission(DocumentAction.Extract, "Exporting the page as an image"))
        {
            return;
        }

        var marked = await _outgoing.AskAsync([exportPageIndex]);
        if (marked == MarkedAreasDecision.Cancel)
            return;

        var suggestedFileName = System.IO.Path.GetFileNameWithoutExtension(_host.CurrentFilePath) +
                                $"_page{exportPageIndex + 1}.png";

        var exportPath = await _filePicker.SaveFileAsync(new SaveFileRequest
        {
            Title = "Export Current Page",
            SuggestedFileName = suggestedFileName,
            Filters = new[] { FilePickerFilters.Png, FilePickerFilters.Jpeg },
            DefaultExtension = "png",
        });

        if (exportPath == null)
        {
            _logger.LogInformation("Export dialog cancelled");
            return;
        }

        await ExportPageAsync(exportPath, exportPageIndex, dpi: 150, marked);
    }

    public async Task ExportCurrentPageToImageAsync(string outputPath, int dpi = 150)
    {
        var pageIndex = _host.CommandTargetPageIndex; // #1650
        _logger.LogInformation("Exporting current page {PageNumber} to: {Path}, DPI: {DPI}",
            pageIndex + 1, outputPath, dpi);

        if (!_documentService.IsDocumentLoaded || string.IsNullOrEmpty(_host.CurrentFilePath))
        {
            _logger.LogError("Cannot export: No document loaded");
            return;
        }

        // Public entry point (also scripting-reachable) — gate here too so
        // no caller path bypasses the /P bit 5 check (#642).
        if (!_permissions.EnsureDocumentPermission(DocumentAction.Extract, "Exporting the page as an image"))
        {
            return;
        }

        var marked = await _outgoing.AskAsync([pageIndex]);
        if (marked != MarkedAreasDecision.Cancel)
            await ExportPageAsync(outputPath, pageIndex, dpi, marked);
    }

    private async Task ExportPageAsync(string outputPath, int pageIndex, int dpi, MarkedAreasDecision marked)
    {
        try
        {
            using var copy = await _outgoing.PrepareAsync(marked, [pageIndex]);
            if (copy == null)
                return;
            var result = await _imageExportWorkflow.ExportPageAsync(
                new PageImageExportRequest(copy.Document, pageIndex, outputPath, dpi));
            if (!result.WasWritten)
            {
                _toastService.ShowError("Failed to export the page", $"Page {pageIndex + 1} could not be drawn.");
                return;
            }

            _toastService.ShowSuccess($"Exported page {pageIndex + 1} to {Path.GetFileName(outputPath)}");
            await _outgoing.ReportAsync(copy, outputPath);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error exporting current page");
            _toastService.ShowError("Failed to export the page", ex.Message);
        }
#pragma warning restore CA1031
    }

    internal async Task ExportPagesAsync()
    {
        _logger.LogInformation("Export pages command triggered");

        if (!_documentService.IsDocumentLoaded)
        {
            _logger.LogWarning("Cannot export: No document loaded");
            return;
        }

        if (!_permissions.EnsureDocumentPermission(DocumentAction.Extract, "Exporting pages as images"))
        {
            return;
        }

        var marked = await _outgoing.AskAsync();
        if (marked == MarkedAreasDecision.Cancel)
            return;

        var folderPath = await _filePicker.PickFolderAsync("Select Folder for Exported Images");
        if (folderPath == null)
        {
            _logger.LogInformation("Export dialog cancelled");
            return;
        }

        await ExportAllPagesAsync(folderPath, "png", 150, marked);
    }

    public async Task ExportPagesToImagesAsync(string outputFolder, string format = "png", int dpi = 150)
    {
        _logger.LogInformation("Exporting pages to: {Folder}, Format: {Format}, DPI: {DPI}",
            outputFolder, format, dpi);

        if (!_documentService.IsDocumentLoaded || string.IsNullOrEmpty(_host.CurrentFilePath))
        {
            _logger.LogError("Cannot export: No document loaded");
            return;
        }

        if (!_permissions.EnsureDocumentPermission(DocumentAction.Extract, "Exporting pages as images"))
        {
            return;
        }

        var marked = await _outgoing.AskAsync();
        if (marked != MarkedAreasDecision.Cancel)
            await ExportAllPagesAsync(outputFolder, format, dpi, marked);
    }

    private async Task ExportAllPagesAsync(string outputFolder, string format, int dpi, MarkedAreasDecision marked)
    {
        try
        {
            var baseName = Path.GetFileNameWithoutExtension(_host.CurrentFilePath);
            if (string.IsNullOrEmpty(baseName))
                baseName = "document";
            if (!await ConfirmReplacingAsync(outputFolder, baseName, format))
                return;

            using var copy = await _outgoing.PrepareAsync(marked);
            if (copy == null)
                return;
            var result = await _imageExportWorkflow.ExportPagesAsync(
                new DocumentImageExportRequest(
                    copy.Document,
                    outputFolder,
                    baseName,
                    format,
                    dpi));
            _logger.LogInformation(
                "Exported {WrittenCount}/{RequestedCount} pages successfully",
                result.WrittenPaths.Count,
                result.RequestedPageCount);
            var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(outputFolder));
            if (result.SkippedPageCount == 0)
                _toastService.ShowSuccess($"Exported {Pages(result.WrittenPaths.Count)} to {folderName}");
            else
                _toastService.ShowError(
                    $"Exported {result.WrittenPaths.Count} of {Pages(result.RequestedPageCount)} to {folderName}",
                    $"{Pages(result.SkippedPageCount)} could not be drawn.");
            await _outgoing.ReportAsync(copy, outputFolder);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error exporting pages");
            _toastService.ShowError("Failed to export the pages", ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>#2602: the folder picker, unlike a save picker, does not ask about files already there.</summary>
    private async Task<bool> ConfirmReplacingAsync(string folder, string baseName, string format)
    {
        var existing = DocumentImageExportWorkflowService
            .PagePaths(folder, baseName, format, _documentService.PageCount)
            .Where(File.Exists)
            .ToArray();
        if (existing.Length == 0)
            return true;

        var first = Path.GetFileName(existing[0]);
        return await _dialogService.ShowConfirmAsync("Replace Files", existing.Length == 1
            ? $"\"{first}\" is already in this folder.\n\nExporting replaces it."
            : $"\"{first}\" and {existing.Length - 1} more of the images to export are already in this folder.\n\nExporting replaces them.");
    }

    private static string Pages(int count) => count == 1 ? "1 page" : $"{count} pages";
}
