using System;
using System.Threading;
using Excise.Core.Document;
using Excise.Rendering;
using SkiaSharp;

namespace Excise.App.Services.Printing;

/// <summary>Draws a sheet of paper with a page on it, as it will print, for a preview (#2374).</summary>
internal static class PrintSheetPicture
{
    /// <param name="pixelsPerInch">Of paper, not of the page.</param>
    internal static SKBitmap Draw(
        PdfDocument document, int pageIndex, PrintDeviceGeometry sheet, PrintScalingMode scaling, double pixelsPerInch,
        CancellationToken cancellationToken)
    {
        var page = document.GetPage(pageIndex + 1);
        var place = PrintPageLayout.Place(page.VisualWidth, page.VisualHeight, sheet, scaling);

        var picture = new SKBitmap(new SKImageInfo(
            Math.Max(1, (int)Math.Round(sheet.PaperWidth * pixelsPerInch)),
            Math.Max(1, (int)Math.Round(sheet.PaperHeight * pixelsPerInch)),
            SKColorType.Bgra8888, SKAlphaType.Premul));
        try
        {
            using var canvas = new SKCanvas(picture);
            canvas.Clear(SKColors.White);
            using var drawn = new SkiaRenderer().RenderPage(
                page,
                new RenderOptions { Dpi = Math.Max(1, (int)Math.Ceiling(pixelsPerInch * place.Scale)), PrintIntent = true },
                cancellationToken);
            using var image = SKImage.FromBitmap(drawn);
            canvas.DrawImage(
                image,
                SKRect.Create(
                    (float)(place.X * pixelsPerInch), (float)(place.Y * pixelsPerInch),
                    (float)(place.Width * pixelsPerInch), (float)(place.Height * pixelsPerInch)),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            return picture;
        }
        catch
        {
            picture.Dispose();
            throw;
        }
    }
}
