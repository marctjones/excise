using Excise.Authoring;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Rendering.Canvas;
using SkiaSharp;

namespace Excise.Rendering.Paper;

/// <summary>How one page went into the print file.</summary>
/// <param name="PictureShare">How much of it is a picture of the finished page, from 0 to 1.</param>
/// <param name="Problem">Why the whole page is a picture, when it could not be written as shapes.</param>
internal readonly record struct PaperPageReport(double PictureShare, string? Problem = null);

/// <summary>
/// Writes the print file (#2374, #2715): every page as Excise's renderer draws it for paper, written by
/// Excise's own PDF code. Text and lines stay sharp and text can be searched; what is hidden on the page
/// is not in the file.
/// </summary>
internal static class PaperPdf
{
    /// <summary>Largest picture of a page, as on Windows: 600 dpi up to about Legal and A4.</summary>
    private const double MaxPagePixels = 48_000_000;

    public static IReadOnlyList<PaperPageReport> Write(
        PdfDocument document, Stream output, bool asPictures = false,
        Action<int>? pageStarted = null, PdfEncryptionOptions? encryption = null, CancellationToken cancellationToken = default)
    {
        var renderer = new SkiaRenderer();
        var reports = new List<PaperPageReport>();
        using var writer = new DrawnPdfWriter();
        for (var number = 1; number <= document.PageCount; number++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            pageStarted?.Invoke(number);
            reports.Add(AddPage(renderer, writer, document.GetPage(number), asPictures, cancellationToken));
        }
        writer.Save(output, encryption);
        return reports;
    }

    private static PaperPageReport AddPage(
        SkiaRenderer renderer, DrawnPdfWriter writer, PdfPage page, bool asPicture, CancellationToken cancellationToken)
    {
        double width = page.VisualWidth, height = page.VisualHeight;
        var dpi = (int)Math.Clamp(Math.Sqrt(MaxPagePixels / (width / 72 * (height / 72))), 1, PaperPage.MaxDpi);
        var options = new RenderOptions { PrintIntent = true, Dpi = dpi };

        string? problem = null;
        if (!asPicture)
        {
            try
            {
                return AddShapes(renderer, writer, page, options, cancellationToken);
            }
            catch (PaperDrawingException ex)
            {
                problem = ex.Message;
            }
        }

        var content = writer.NewContent();
        using (var finished = renderer.RenderPage(page, options, cancellationToken))
            PaperPageWriter.WritePictureArea(content, writer, finished, new SKRect(0, 0, finished.Width, finished.Height), SKPointI.Empty);
        writer.AddPage(width, height, dpi / 72.0, content);
        return new PaperPageReport(1, problem);
    }

    private static PaperPageReport AddShapes(
        SkiaRenderer renderer, DrawnPdfWriter writer, PdfPage page, RenderOptions options, CancellationToken cancellationToken)
    {
        using var paper = renderer.CollectForPaper(page, options, cancellationToken);
        if (PaperPageFilter.MayHideText(paper))
        {
            var look = options with { Dpi = Math.Min(options.Dpi, PaperPageFilter.LookDpi) };
            using var drawn = renderer.RenderPage(page, look, cancellationToken);
            using var withoutText = renderer.RenderPage(page, look with { OmitText = true }, cancellationToken);
            PaperPageFilter.HideUnseenText(paper, drawn, withoutText);
        }
        PaperPageFilter.LeaveOutHidden(paper);

        var content = new PaperPageWriter(writer, paper).Write();
        double inPictures = 0;
        if (paper.PictureAreas.Count > 0)
        {
            // Only the part of the page that the pictures need: at 600 dpi the rest takes seconds.
            var needed = SKRectI.Round(paper.PictureAreas.Aggregate(SKRect.Union));
            using var finished = renderer.RenderPage(page, options with { PixelRect = needed }, cancellationToken);
            foreach (var area in paper.PictureAreas)
            {
                PaperPageWriter.WritePictureArea(content, writer, finished, area, needed.Location);
                inPictures += area.Width * area.Height;
            }
        }
        writer.AddPage(page.VisualWidth, page.VisualHeight, options.Dpi / 72.0, content);
        return new PaperPageReport(Math.Min(1, inPictures / (paper.Width * paper.Height)));
    }
}
