using System.Runtime.CompilerServices;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Rendering.Canvas;
using SkiaSharp;
using static Excise.Rendering.Images.DeviceMapping;

namespace Excise.Rendering.Images;

/// <summary>
/// Reports where a page's photos were drawn (<see cref="RenderOptions.PhotoSink"/>), so the viewer's
/// dark pages can leave them in their own colours (#2615).
/// </summary>
internal static class PhotoReport
{
    /// <summary>From this share of the page on, a picture is the page itself: a scan or a background.</summary>
    private const double PageSizedPictureShare = 0.8;

    /// <summary>Pictures smaller than this share of the page are icons and rules, not photos.</summary>
    private const double SmallestPhotoShare = 0.001;

    // Weak, so it never roots a stream.
    private static readonly ConditionalWeakTable<PdfStream, PhotoVerdict> s_photos = new();

    /// <param name="page">The whole page in the canvas's device pixels.</param>
    /// <param name="bitmap">The decoded picture, or null when it was drawn another way.</param>
    /// <param name="mayBePart">The decoded picture may hold only the part the canvas shows.</param>
    internal static void Add(
        ICollection<DrawnPicture> sink, SKRect page, PageCanvas canvas,
        PdfDocument document, PdfStream imageStream, int bitsPerComponent, SKBitmap? bitmap, bool mayBePart)
    {
        var placed = MapRect(canvas.TotalMatrix, new SKRect(0, 0, 1, 1));
        var onPage = SKRect.Intersect(placed, page);
        var share = (double)onPage.Width * onPage.Height / ((double)page.Width * page.Height);
        if (!(share >= SmallestPhotoShare && share < PageSizedPictureShare)
            || bitsPerComponent == 1
            || imageStream.ResolveBool(document, "ImageMask")
            || imageStream.Filters.Any(f => f is "CCITTFaxDecode" or "CCF" or "JBIG2Decode"))
            return;

        // What the page shows of it: a crop frame is a clip. Pictures are drawn on whole pixels.
        var clip = canvas.DeviceClipBounds;
        var shown = SKRect.Intersect(onPage, new SKRect(clip.Left, clip.Top, clip.Right, clip.Bottom));
        shown = new SKRect(
            MathF.Floor(shown.Left + 0.01f), MathF.Floor(shown.Top + 0.01f),
            MathF.Ceiling(shown.Right - 0.01f), MathF.Ceiling(shown.Bottom - 0.01f));
        if (shown.Width <= 0 || shown.Height <= 0)
            return;

        var verdict = s_photos.GetValue(imageStream, static _ => new PhotoVerdict());
        if (!verdict.IsSettled && bitmap != null && (!mayBePart
            || (placed.Left >= clip.Left && placed.Top >= clip.Top && placed.Right <= clip.Right && placed.Bottom <= clip.Bottom)))
            verdict.Settle(LooksLikePhoto(bitmap));
        sink.Add(new DrawnPicture(
            new SKRect(
                (shown.Left - page.Left) / page.Width, (shown.Top - page.Top) / page.Height,
                (shown.Right - page.Left) / page.Width, (shown.Bottom - page.Top) / page.Height),
            verdict));
    }

    /// <summary>
    /// False for a picture on light paper (a logo, a scanned signature or paragraph) and for one of a
    /// single tone (a rule, a shadow): kept as they are, those would be light boxes on a dark page.
    /// </summary>
    internal static bool LooksLikePhoto(SKBitmap bitmap)
    {
        const int samples = 16, bins = 16;
        Span<int> shades = stackalloc int[bins];
        for (var y = 0; y < samples; y++)
        {
            for (var x = 0; x < samples; x++)
            {
                var pixel = bitmap.GetPixel(
                    ((2 * x) + 1) * bitmap.Width / (2 * samples), ((2 * y) + 1) * bitmap.Height / (2 * samples));
                var luma = ((pixel.Red * 299) + (pixel.Green * 587) + (pixel.Blue * 114)) / 1000;
                var onPaper = 255 - ((255 - luma) * pixel.Alpha / 255);
                shades[onPaper * bins / 256]++;
            }
        }

        const int all = samples * samples;
        for (var i = 0; i + 1 < bins; i++)
        {
            var oneTone = shades[i] + shades[i + 1];
            if (oneTone >= all * 0.95 || (i >= 11 && oneTone >= all * 0.5))
                return false;
        }
        return true;
    }
}
