using Excise.Core.Document;
using Excise.Rendering.Canvas;
using Excise.Rendering.PageContent;
using Excise.Rendering.Resources;
using Excise.Rendering.Transparency;
using SkiaSharp;

namespace Excise.Rendering;

public partial class SkiaRenderer
{
    /// <summary>
    /// Draw a page into finished shapes at the printer's resolution, so that line widths and picture
    /// detail are chosen for paper, instead of into a bitmap.
    /// </summary>
    internal PaperPage CollectForPaper(PdfPage page, RenderOptions options, CancellationToken cancellationToken)
    {
        var scale = options.Dpi / 72f;
        var box = ResolveEffectiveRenderBox(page);
        float left = (float)box.Left * scale, bottom = (float)box.Bottom * scale;
        float right = (float)box.Right * scale, top = (float)box.Top * scale;
        var isTurned = page.Rotation is 90 or 270;
        var width = isTurned ? top - bottom : right - left;
        var height = isTurned ? right - left : top - bottom;
        var toPaper = page.Rotation switch
        {
            90 => new SKMatrix(0, scale, -bottom, scale, 0, -left, 0, 0, 1),
            180 => new SKMatrix(-scale, 0, right, 0, scale, -bottom, 0, 0, 1),
            270 => new SKMatrix(0, -scale, top, -scale, 0, right, 0, 0, 1),
            _ => new SKMatrix(scale, 0, -left, 0, -scale, top, 0, 0, 1),
        };

#pragma warning disable CA2000 // returned to the caller, or disposed below
        var paper = new PaperPage(
            width, height, options.Dpi, TransparencyGroups.IsDeviceCmyk(page.Dictionary.GetOptional("Group"), page.Document));
#pragma warning restore CA2000
        try
        {
            using var nowhere = new SKNoDrawCanvas((int)Math.Ceiling(width), (int)Math.Ceiling(height));
            nowhere.SetMatrix(toPaper);
            using var scope = new RenderResourceScope(
                options.ReleaseDecodedImageSamples, options.ImageSampleStreamSink, page.Dictionary);
            using var context = new RenderContext(nowhere, page, options, scope, cancellationToken, paper: paper)
            {
                PageInDevice = SKRect.Create(0, 0, width, height),
            };
            context.Render();
            return paper;
        }
        catch
        {
            paper.Dispose();
            throw;
        }
    }
}
