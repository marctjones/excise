using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.Core.Encryption;
using Excise.Core.Primitives;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// Crop Pages (#2375): the area dragged with the Crop tool becomes the visible part of this page,
/// the selected pages or every page, as one undo step. It reaches the window through
/// <see cref="IPageOrganizationHost"/>, like the other page commands.
/// </summary>
internal sealed class PageCropActions
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly ToastService _toastService;
    private readonly EditHistoryService _history;
    private readonly IPageOrganizationHost _host;

    public PageCropActions(
        ILogger logger,
        PdfDocumentService documentService,
        ToastService toastService,
        EditHistoryService history,
        IPageOrganizationHost host)
    {
        _logger = logger;
        _documentService = documentService;
        _toastService = toastService;
        _history = history;
        _host = host;
    }

    /// <summary>The /P gate for the Crop tool. Cropping is not page assembly, so bit 4 governs it.</summary>
    public bool EnsureAllowed() =>
        _host.EnsureDocumentPermission(DocumentAction.ModifyContents, "Cropping pages");

    /// <summary>
    /// Ask which pages <paramref name="keep"/> applies to and crop them.
    /// </summary>
    /// <param name="keep">The area to keep, in content points of the page it was drawn on.</param>
    /// <param name="pageNumber">The 1-based page it was drawn on.</param>
    /// <returns>True when pages were cropped.</returns>
    public async Task<bool> CropAsync(PdfRectangle keep, int pageNumber)
    {
        if (!_documentService.IsDocumentLoaded || !EnsureAllowed())
            return false;
        if (keep.Width < PageCropMargins.MinimumSide || keep.Height < PageCropMargins.MinimumSide)
        {
            _toastService.ShowInfo("That area is too small to crop to", "Drag over the part of the page to keep.");
            return false;
        }

        var drawnOn = pageNumber - 1;
        var selected = _host.GetSelectedPageIndices();
        var dialog = new CropPagesDialogViewModel(pageNumber, selected, _host.TotalPages);
        if (!await _host.ShowDialogAsync(dialog) || !dialog.Confirmed)
            return false;

        try
        {
            var target = dialog.PageIndices;
            foreach (var index in target)
                _host.FreezePendingMarksOnPage(index);
            _host.RequestPreserveReadingPosition();
            var previous = _documentService.CropPages(keep, drawnOn, target, _host.IgnoreDocumentPermissions);
            if (previous.Count == 0)
                return false;

            _host.MarkPageOrganizationChanged();
            PushUndo(previous);
            await _host.RefreshAfterDocumentMutationAsync();
            _logger.LogInformation("Cropped {Count} of {Target} page(s)", previous.Count, target.Count);

            var skipped = target.Count - previous.Count;
            if (skipped > 0)
                _toastService.ShowInfo(
                    skipped == 1 ? "1 page was too small to crop" : $"{skipped} pages were too small to crop",
                    "They are unchanged.");
            return true;
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error cropping pages");
            _toastService.ShowError("Failed to crop", ex.Message);
            return false;
        }
#pragma warning restore CA1031
    }

    private void PushUndo(IReadOnlyList<PageCropBox> previous)
    {
        var other = previous;
        _history.Push(previous.Count == 1 ? "Crop page" : "Crop pages",
            () => SwapAsync(direction: -1),
            () => SwapAsync(direction: 1));

        async Task SwapAsync(int direction)
        {
            foreach (var box in other)
                _host.FreezePendingMarksOnPage(box.PageIndex);
            other = _documentService.RestoreCropBoxes(other);
            _host.MarkPageOrganizationChanged(direction: direction);
            await _host.RefreshAfterDocumentMutationAsync();
        }
    }
}
