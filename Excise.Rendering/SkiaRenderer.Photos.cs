using System.Runtime.CompilerServices;
using Excise.Core.Primitives;
using SkiaSharp;

namespace Excise.Rendering;

/// <summary>A picture a render drew, and whether it is a photo.</summary>
/// <param name="Area">
/// Fractions of the displayed page's width and height, from its top left, cut to the render's clip.
/// </param>
internal readonly record struct DrawnPicture(SKRect Area, PhotoVerdict Verdict);

/// <summary>
/// Whether a picture is a photo; one per picture, shared by every render of it. A band may decode only
/// its own part of a picture (#2352), too little to judge by, so it counts as a photo until a render
/// has all of it.
/// </summary>
internal sealed class PhotoVerdict
{
    private volatile bool _isPhoto = true;

    internal bool IsPhoto => _isPhoto;

    internal bool IsSettled { get; private set; }

    internal void Settle(bool isPhoto)
    {
        _isPhoto = isPhoto;
        IsSettled = true;
    }
}

/// <summary>
/// Reports where a page's photos were drawn (<see cref="RenderOptions.PhotoSink"/>), so the viewer's
/// dark pages can leave them in their own colours (#2615).
/// </summary>
internal partial class RenderContext
{
    /// <summary>From this share of the page on, a picture is the page itself: a scan or a background.</summary>
    private const double PageSizedPictureShare = 0.8;

    /// <summary>Pictures smaller than this share of the page are icons and rules, not photos.</summary>
    private const double SmallestPhotoShare = 0.001;

    // Weak, so it never roots a stream.
    private static readonly ConditionalWeakTable<PdfStream, PhotoVerdict> s_photos = new();

    /// <summary>
    /// The whole page in this context's device pixels, or empty where a picture's place on the page
    /// is not known: pattern cells and soft-mask groups.
    /// </summary>
    internal SKRect PageInDevice { get; init; }

    /// <summary>The same page seen from a group bitmap whose corner is at this context's device pixel.</summary>
    private SKRect PageSeenFrom(int left, int top)
    {
        var page = PageInDevice;
        if (!page.IsEmpty)
            page.Offset(-left, -top);
        return page;
    }

    /// <param name="bitmap">The decoded picture, or null when it was drawn another way.</param>
    private void ReportPhoto(PdfStream imageStream, int bitsPerComponent, SKBitmap? bitmap)
    {
        var page = PageInDevice;
        if (_options.PhotoSink is not { } sink || page.IsEmpty || CurrentFillAlpha < 0.5f)
            return;

        var placed = MapRect(_canvas.TotalMatrix, new SKRect(0, 0, 1, 1));
        var onPage = SKRect.Intersect(placed, page);
        var share = (double)onPage.Width * onPage.Height / ((double)page.Width * page.Height);
        if (!(share >= SmallestPhotoShare && share < PageSizedPictureShare)
            || bitsPerComponent == 1
            || imageStream.GetBool("ImageMask")
            || imageStream.Filters.Any(f => f is "CCITTFaxDecode" or "CCF" or "JBIG2Decode"))
            return;

        // What the page shows of it: a crop frame is a clip. Pictures are drawn on whole pixels.
        var clip = _canvas.DeviceClipBounds;
        var shown = SKRect.Intersect(onPage, new SKRect(clip.Left, clip.Top, clip.Right, clip.Bottom));
        shown = new SKRect(
            MathF.Floor(shown.Left + 0.01f), MathF.Floor(shown.Top + 0.01f),
            MathF.Ceiling(shown.Right - 0.01f), MathF.Ceiling(shown.Bottom - 0.01f));
        if (shown.Width <= 0 || shown.Height <= 0)
            return;

        var verdict = s_photos.GetValue(imageStream, static _ => new PhotoVerdict());
        if (!verdict.IsSettled && bitmap != null && (!MayDecodeOnlyBandPixels(imageStream)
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
