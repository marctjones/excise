using Excise.Annotations;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using Microsoft.Extensions.Logging;
using System;
using System.Linq;
using System.Threading.Tasks;
using Excise.Formats.Pictures;

namespace Excise.App.ViewModels;

/// <summary>
/// A picture dropped on a page (#2462): put it there, place it as a signature, or draw it as a
/// watermark. The window shows the menu; opening it as a document is
/// <see cref="MainWindowViewModel.OpenDroppedFilesAsync"/>.
/// </summary>
internal sealed class PictureDropActions
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly AnnotationWorkflowService _annotations;
    private readonly SignatureActions _signatures;
    private readonly ToastService _toastService;
    private readonly EditHistoryService _history;
    private readonly IAnnotationHost _annotationHost;
    private readonly ISignatureHost _window;
    private readonly IPageOrganizationHost _pages;

    public PictureDropActions(
        ILogger logger, PdfDocumentService documentService, AnnotationWorkflowService annotations,
        SignatureActions signatures, ToastService toastService, EditHistoryService history,
        IAnnotationHost annotationHost, ISignatureHost window, IPageOrganizationHost pages)
    {
        _logger = logger;
        _documentService = documentService;
        _annotations = annotations;
        _signatures = signatures;
        _toastService = toastService;
        _history = history;
        _annotationHost = annotationHost;
        _window = window;
        _pages = pages;
    }

    /// <summary>Whether a content point is on the visible part of a page, so there is a place to put a picture.</summary>
    public bool IsOnPage(int pageNumber, double pdfX, double pdfY) =>
        PageAt(pageNumber)?.EffectiveCropBox.Normalize() is { } box
        && pdfX >= box.Left && pdfX <= box.Right && pdfY >= box.Bottom && pdfY <= box.Top;

    /// <summary>Add Picture Here: the frame opens where it was dropped, to move or resize before it is written.</summary>
    public Task AddHereAsync(string path, int pageNumber, double pdfX, double pdfY) => TryAsync(Strings.AddThePicture, async () =>
    {
        if (PageAt(pageNumber) is not { } page
            || !_annotationHost.EnsureDocumentPermission(DocumentAction.Annotate, Strings.AddingAPicture))
            return;

        var picture = ImagePages.ToPicture(path);
        // Its own size, but no more than half the page: a photo would otherwise cover it.
        var (pageWidth, pageHeight) = PagePlacementViewModel.VisualSize(page);
        var scale = Math.Min(1, Math.Min(pageWidth / 2 / picture.Width, pageHeight / 2 / picture.Height));
        var (width, height) = (picture.Width * scale, picture.Height * scale);
        using var preview = ImagePages.ToDocument(path);

        await _window.BeginPlacementAsync(
            new PlacementRequest(Strings.Picture, SignaturePictures.ToPreview(preview.GetPage(1)), width, height, (on, rect) => Add(picture, on, rect))
            {
                StartAt = (pageNumber, CentredAt(page, pageNumber, pdfX, pdfY, width, height)),
            },
            pageNumber);
    });

    /// <summary>Place as Signature.</summary>
    public Task PlaceAsSignatureAsync(string path, int pageNumber, double pdfX, double pdfY) => TryAsync(Strings.PlaceTheSignature, () =>
        PageAt(pageNumber) is { } page
            ? _signatures.PlaceFileAsync(path, (width, height) => (pageNumber, CentredAt(page, pageNumber, pdfX, pdfY, width, height)))
            : Task.CompletedTask);

    /// <summary>Add as Watermark…: ask how and on which pages, then draw it into them.</summary>
    public Task AddWatermarkAsync(string path, int pageNumber) => TryAsync(Strings.AddTheWatermark2, async () =>
    {
        if (PageAt(pageNumber) == null
            || !_pages.EnsureDocumentPermission(DocumentAction.ModifyContents, Strings.AddingAWatermark))
            return;

        var picture = ImagePages.ToPicture(path);
        var dialog = new PictureWatermarkDialogViewModel(pageNumber, _pages.GetSelectedPageIndices(), _pages.TotalPages);
        if (!await _pages.ShowDialogAsync(dialog) || !dialog.Confirmed)
            return;

        var numbers = dialog.PageIndices.Select(i => i + 1).ToArray();
        var options = dialog.ToOptions();
        var pageCount = _pages.TotalPages;
        var before = _documentService.GetCurrentDocument()!.AddWatermark(numbers, picture, options);
        await ChangedAsync(1);
        _history.Push(Strings.AddWatermark2,
            () =>
            {
                Document().RemoveWatermark(before);
                return ChangedAsync(-1);
            },
            () =>
            {
                before = Document().AddWatermark(numbers, picture, options);
                return ChangedAsync(1);
            });

        // Later edits are undone first, so the pages are the same ones; if not, restoring by number would corrupt them.
        PdfDocument Document() =>
            _documentService.GetCurrentDocument() is { } document && document.PageCount == pageCount
                ? document
                : throw new InvalidOperationException(Strings.ThePageCountChangedSinceThe);
    });

    private Task ChangedAsync(int direction)
    {
        _pages.RequestPreserveReadingPosition();
        _pages.MarkPageOrganizationChanged(direction: direction);
        return _pages.RefreshAfterDocumentMutationAsync();
    }

    private void Add(PdfPicture picture, int pageNumber, PdfRectangle rect)
    {
        PdfAnnotation AddTo() => _annotations.AddPicture(pageNumber, rect, picture);
        try
        {
            var annotation = AddTo();
            _annotationHost.MarkAnnotationEdited(pageNumber);
            _annotationHost.RecordAnnotationAdd(Strings.AddPicture, pageNumber, annotation, AddTo);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            Failed(Strings.AddThePicture, ex);
        }
#pragma warning restore CA1031
    }

    private async Task TryAsync(string what, Func<Task> action)
    {
        try
        {
            await action();
        }
#pragma warning disable CA1031 // UI boundary: a menu item has no caller to tell; the failure is logged and shown (#2385)
        catch (Exception ex)
        {
            Failed(what, ex);
        }
#pragma warning restore CA1031
    }

    private void Failed(string what, Exception ex)
    {
        _logger.LogError(ex, "Could not {What}", what);
        _toastService.ShowError(UiText.Format(Strings.CouldNot, what), ex.Message);
    }

    /// <summary>A box of a size as seen, centred on a content point but kept on the page.</summary>
    private static PdfRectangle CentredAt(PdfPage page, int pageNumber, double pdfX, double pdfY, double width, double height)
    {
        var (pageWidth, pageHeight) = PagePlacementViewModel.VisualSize(page);
        var scale = Math.Min(1, Math.Min(pageWidth / width, pageHeight / height));
        (width, height) = (width * scale, height * scale);
        var at = PdfCoordinateMapper.ToVisualPoints(
            page, PdfPageRect.FromContentPoints(pageNumber, new PdfRectangle(pdfX, pdfY, pdfX, pdfY)));
        var x = Math.Clamp(at.X - width / 2, 0, pageWidth - width);
        var y = Math.Clamp(at.Y - height / 2, 0, pageHeight - height);
        return PdfCoordinateMapper.ToContentPoints(page, PdfPageRect.VisualPoints(pageNumber, x, y, width, height)).ToPdfRectangle();
    }

    private PdfPage? PageAt(int pageNumber) =>
        _documentService.GetCurrentDocument() is { } document && pageNumber >= 1 && pageNumber <= document.PageCount
            ? document.GetPage(pageNumber)
            : null;
}
