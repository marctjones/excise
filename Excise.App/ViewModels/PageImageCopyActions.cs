using ReactiveUI;
using System.Reactive;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using Excise.Rendering;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Excise.App.ViewModels;

/// <summary>
/// Edit ▸ Copy Page as Image and Copy Area as Image (#2327): a page, or the area dragged over, goes to the
/// clipboard as a picture. A picture is pixels only, so it carries no hidden text. Areas marked for
/// redaction are blacked out in it, and it is the way up the reader sees the page.
/// </summary>
internal sealed class PageImageCopyActions
{
    /// <summary>Sharp in a letter or a slide, and about 1 MB for a page of text.</summary>
    internal const int Dpi = 200;

    /// <summary>A drawing sheet is copied at a lower resolution rather than as hundreds of megabytes.</summary>
    internal const int MaxSidePixels = 6000;

    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly IImageClipboard _clipboard;
    private readonly DocumentPermissionGate _permissions;
    private readonly OutgoingCopyActions _outgoing;
    private readonly ToastService _toastService;
    private readonly IPageImageCopyHost _host;
    private readonly SkiaRenderer _renderer = new();

    public PageImageCopyActions(
        ILogger logger,
        PdfDocumentService documentService,
        IImageClipboard clipboard,
        DocumentPermissionGate permissions,
        OutgoingCopyActions outgoing,
        ToastService toastService,
        IPageImageCopyHost host)
    {
        _logger = logger;
        _documentService = documentService;
        _clipboard = clipboard;
        _permissions = permissions;
        _outgoing = outgoing;
        _toastService = toastService;
        _host = host;
        CopyPageImageCommand = ReactiveCommand.CreateFromTask(CopyPageAsync);
    }

    /// <summary>Edit > Copy Page as Image (#2327).</summary>
    public ReactiveCommand<Unit, Unit> CopyPageImageCommand { get; }

    internal bool EnsureAllowed() =>
        _permissions.EnsureDocumentPermission(DocumentAction.Extract, Strings.CopyingThePageAsAnImage);

    internal Task CopyPageAsync() => CopyAsync(_host.CommandTargetPageIndex, area: null);

    /// <param name="area">The part of the page to copy, in the page's own coordinates.</param>
    internal Task CopyAreaAsync(PdfRectangle area, int pageNumber) => CopyAsync(pageNumber - 1, area);

    private async Task CopyAsync(int pageIndex, PdfRectangle? area)
    {
        if (!_documentService.IsDocumentLoaded || !EnsureAllowed())
            return;

        try
        {
            await _outgoing.FinishTyping();
            var turn = _host.ShownViewRotation;
            var marks = _outgoing.MarksOn([pageIndex]).SelectMany(mark => mark.DrawnAreas).ToArray();
            using var copy = _outgoing.PrepareForDrag();
            var page = copy.Document.GetPage(pageIndex + 1);
            using var image = await Task.Run(() => Draw(page, turn, area, marks));

            if (!await _clipboard.SetImageAsync(image))
            {
                _logger.LogWarning("OS clipboard unavailable; the image was not copied");
                _toastService.ShowError(Strings.TheImageWasNotCopied, Strings.TheClipboardIsNotAvailable);
                return;
            }

            _logger.LogInformation("Copied page {Page} as a {Width}x{Height} image", pageIndex + 1, image.Width, image.Height);
            _toastService.ShowInfo(
                area == null ? UiText.Format(Strings.PageCopiedAsAnImage, pageIndex + 1) : Strings.AreaCopiedAsAnImage,
                marks.Length == 0 ? null : Strings.AreasMarkedForRedactionAreBlack);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error copying the page as an image");
            _toastService.ShowError(Strings.TheImageWasNotCopied, ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>The page as seen, or the area of it, with the marked areas black.</summary>
    internal SKBitmap Draw(PdfPage page, int turn, PdfRectangle? area, IReadOnlyList<PdfPageRect> marks)
    {
        var shown = page.TurnedForView(turn);
        var dpi = Math.Max(1, (int)Math.Min(Dpi, MaxSidePixels * 72.0 / Math.Max(shown.VisualWidth, shown.VisualHeight)));
        var image = _renderer.RenderPage(shown, new RenderOptions { Dpi = dpi });

        // Marks are kept in the coordinates of the page as saved, whatever way up it is shown.
        SKRectI Pixels(PdfPageRect rect)
        {
            var points = PdfCoordinateMapper.ToVisualPoints(shown, PdfCoordinateMapper.ToContentPoints(page, rect));
            var scale = dpi / 72.0;
            var pixels = SKRectI.Create(
                (int)Math.Floor(points.X * scale), (int)Math.Floor(points.Y * scale),
                (int)Math.Ceiling(points.Width * scale) + 1, (int)Math.Ceiling(points.Height * scale) + 1);
            pixels.Intersect(new SKRectI(0, 0, image.Width, image.Height));
            return pixels;
        }

        if (marks.Count > 0)
        {
            using var canvas = new SKCanvas(image);
            using var black = new SKPaint { Color = SKColors.Black, IsAntialias = false };
            foreach (var mark in marks)
                canvas.DrawRect(Pixels(mark), black);
        }

        if (area is not { } wanted)
            return image;

        using (image)
        {
            var part = Pixels(PdfPageRect.FromContentPoints(page.PageNumber, wanted));
            if (part.Width <= 0 || part.Height <= 0)
                throw new InvalidOperationException(Strings.TheAreaIsOutsideThePage);
            var result = new SKBitmap(part.Width, part.Height, image.ColorType, image.AlphaType);
            using var canvas = new SKCanvas(result);
            canvas.DrawBitmap(image, -part.Left, -part.Top);
            return result;
        }
    }
}

/// <summary>What <see cref="PageImageCopyActions"/> needs from the window's view-model.</summary>
internal interface IPageImageCopyHost
{
    /// <summary>The page the command acts on: the selected page, else the page on screen.</summary>
    int CommandTargetPageIndex { get; }

    /// <summary>Degrees the view is turned (#2324).</summary>
    int ShownViewRotation { get; }
}
