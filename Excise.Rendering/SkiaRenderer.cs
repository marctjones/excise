using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Rendering.PageContent;
using Excise.Rendering.Resources;
using Excise.Rendering.Skia;
using Excise.Rendering.Transparency;
using SkiaSharp;

namespace Excise.Rendering;

/// <summary>
/// Renders PDF pages to SkiaSharp bitmaps.
/// </summary>
public partial class SkiaRenderer
{
    /// <summary>
    /// #2522: list the installed font families on a background thread, so the
    /// first page with a non-embedded font does not do it inside its render.
    /// Call once at start-up; safe to skip.
    /// </summary>
    public static void WarmInstalledFontFamiliesInBackground()
        => Fonts.SubstituteTypefaces.WarmInstalledFontFamiliesInBackground();

    /// <summary>
    /// Render a PDF page to a bitmap with default options (150 DPI).
    /// </summary>
    public SKBitmap RenderPage(PdfPage page)
    {
        return RenderPage(page, new RenderOptions());
    }

    /// <summary>
    /// Render a PDF page to a bitmap with specified options.
    /// </summary>
    public SKBitmap RenderPage(PdfPage page, RenderOptions options)
        => RenderPage(page, options, CancellationToken.None);

    /// <summary>
    /// Render a PDF page to a bitmap, observing a <see cref="CancellationToken"/>.
    /// The token is checked between content-stream operators, so a long render of
    /// a complex or hostile page can be abandoned promptly (companion to the
    /// cancellable parsing added in #346). Throws <see cref="OperationCanceledException"/>
    /// if cancellation is requested.
    /// </summary>
    public SKBitmap RenderPage(PdfPage page, RenderOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (m, deviceBounds, fullWidth, fullHeight, width, height) = PlacePage(page, options);

        // Create bitmap
        var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);

        // The page group composites against a TRANSPARENT initial backdrop and
        // the paper colour is applied LAST (§11.4.7). Clearing to the background
        // colour first — which is what this did — makes every blend mode
        // composite against opaque white, and against Cb = 1 the separable
        // blend functions collapse: B(1, Cs) = 1 for Screen, ColorDodge,
        // Lighten, SoftLight, Overlay, ColorBurn, Hue, Saturation, Color and
        // half of HardLight. NINE OF SIXTEEN blend modes drew nothing at all,
        // with no error and no diagnostic, because the composite genuinely
        // evaluated to white (#890).
        //
        // NO SaveLayer. That is the obvious implementation and it is wrong
        // here: the bitmap is read directly by the overprint, blend-window and
        // DeviceCMYK-backdrop paths (RenderContext.Paths.cs, .Images.cs,
        // .XObjects.cs, including a raw pixel span in RootPixels()), and inside
        // a layer those would all sample stale white. Clearing to transparent
        // and filling the paper underneath at the end leaves this bitmap as the
        // real page bitmap throughout, so every one of those readers keeps
        // seeing real content.
        //
        // A page that starts in a DeviceCMYK group is no exception: PagePixels reads a pixel without
        // paint as an empty backdrop. It used to start on paper, and everything that Skia draws there
        // (text, gray and RGB fills, shadings, pictures) blended with white (#2935).
        bool startsInDeviceCmykGroup =
            TransparencyGroups.IsDeviceCmyk(page.Dictionary.GetOptional("Group"), page.Document);
        canvas.Clear(SKColors.Transparent);

        if (options.DrawsPartOfPage)
        {
            m.TransX -= deviceBounds.Left;
            m.TransY -= deviceBounds.Top;
        }
        var unclipped = canvas.Save();
        if (options.PixelRect.HasValue)
            canvas.ClipRect(SKRect.Create(-deviceBounds.Left, -deviceBounds.Top, fullWidth, fullHeight));
        canvas.SetMatrix(m);
        if (options.ClipRect.HasValue)
            canvas.ClipRect(options.ClipRect.Value, SKClipOperation.Intersect, options.AntiAlias);

        // Render content. The facade owns the per-page resource scope; nested
        // contexts borrow it and therefore cannot dispose resources still in
        // use by a sibling form, pattern, mask, or transparency group.
        using var resourceScope = new RenderResourceScope(
            options.ReleaseDecodedImageSamples, options.ImageSampleStreamSink, page.Dictionary);
        using var context = new RenderContext(
            canvas,
            page,
            options,
            resourceScope,
            cancellationToken,
            bitmap,
            startsInDeviceCmykGroup,
            rootBitmapIsTransparencyGroupBitmap: false)
        {
            DrawsOnPageBitmap = true,
            PageInDevice = SKRect.Create(-deviceBounds.Left, -deviceBounds.Top, fullWidth, fullHeight),
            PageGridPhase = options.ClipRect.HasValue
                ? new SKPoint(
                    deviceBounds.Left - MathF.Round(deviceBounds.Left),
                    deviceBounds.Top - MathF.Round(deviceBounds.Top))
                : default,
        };
        try
        {
            context.Render();
            context.MixInksWithPaper();
        }
        finally
        {
            // #1613: the page's inflated content is not needed once it is
            // drawn; without this every page rendered kept it until close.
            // Same opt-in as the image samples, so the viewer (which keeps its
            // pages warm) is untouched. A later read re-decodes, verified.
            if (options.ReleaseDecodedImageSamples && !resourceScope.AnotherRenderKeepsPage())
                page.ReleaseDecodedContentStreams();
        }

        // Paper last. Everything drawn above composited against a transparent
        // backdrop; DstOver puts the page colour UNDER it, which is the
        // "apply the paper at the end" half of §11.4.7.
        //
        // Done after annotations as well as content, so an annotation using a
        // blend mode gets the same correct backdrop the page content did.
        //
        // Reset the matrix first: content rendering leaves the PDF-space
        // transform on the canvas, and the paper must cover the whole DEVICE
        // bitmap regardless of what the page's own coordinate system was.
        if (options.PixelRect.HasValue)
            canvas.RestoreToCount(unclipped);
        canvas.ResetMatrix();
        using (var paper = new SKPaint
        {
            Color = options.BackgroundColor,
            BlendMode = SKBlendMode.DstOver,
            Style = SKPaintStyle.Fill,
        })
        {
            canvas.DrawRect(new SKRect(0, 0, width, height), paper);
        }

        return bitmap;
    }

    /// <summary>Where the page goes in the bitmap: its size in pixels, turned, and the part of it that is drawn.</summary>
    /// <param name="ToDevice">Content space to pixels of the whole page.</param>
    /// <param name="DeviceBounds">The part to draw, in pixels of the whole page.</param>
    private readonly record struct PagePlacement(
        SKMatrix ToDevice, SKRect DeviceBounds, int FullWidth, int FullHeight, int Width, int Height);

    private static PagePlacement PlacePage(PdfPage page, RenderOptions options)
    {
        if (options.ClipRect.HasValue && options.PixelRect.HasValue)
            throw new ArgumentException("ClipRect and PixelRect cannot be used together.", nameof(options));
        if (options.Turn is not (0 or 90 or 180 or 270))
            throw new ArgumentException("Turn must be 0, 90, 180 or 270.", nameof(options));
        var scale = options.PixelsPerUnit;
        if (!double.IsFinite(scale))
            throw new ArgumentException("The scale must be a finite number.", nameof(options));
        var displayBox = ResolveEffectiveRenderBox(page);
        float s = (float)scale;
        float L = (float)displayBox.Left;
        float B = (float)displayBox.Bottom;
        float R = (float)displayBox.Right;
        float T = (float)displayBox.Top;

        // The page /Rotate entry rotates the page clockwise when displayed.
        // The output bitmap is in *visual* dimensions (W/H swap for 90/270).
        int rot = (page.Rotation + options.Turn) % 360;   // file rotation, then any extra turn
        bool quarter = rot is 90 or 270;
        var fullWidth = CeilingPixelCount((quarter ? displayBox.Height : displayBox.Width) * scale);
        var fullHeight = CeilingPixelCount((quarter ? displayBox.Width : displayBox.Height) * scale);
        if (fullWidth <= 0 || fullHeight <= 0)
            throw new InvalidPageGeometryException(
                $"Page resolves to an invalid bitmap size: {fullWidth} x {fullHeight} pixels.");

        // Map content space (PDF: bottom-left origin, Y up) to device pixels
        // (top-left origin, Y down) of the visible CropBox bitmap, applying /Rotate.
        // The 0° case is the classic scale+flip+translate with the CropBox
        // origin subtracted. SKMatrix args are
        // (scaleX, skewX, transX, skewY, scaleY, transY, persp0, persp1, persp2)
        // where px = scaleX*cx + skewX*cy + transX, py = skewY*cx + scaleY*cy + transY.
        SKMatrix m = rot switch
        {
            90 => new SKMatrix(0, s, -s * B, s, 0, -s * L, 0, 0, 1),
            180 => new SKMatrix(-s, 0, s * R, 0, s, -s * B, 0, 0, 1),
            270 => new SKMatrix(0, -s, s * T, -s, 0, s * R, 0, 0, 1),
            _ => new SKMatrix(s, 0, -s * L, 0, -s, s * T, 0, 0, 1),
        };

        var deviceBounds = options.ClipRect.HasValue
            ? TransformBounds(m, options.ClipRect.Value)
            : new SKRect(0, 0, fullWidth, fullHeight);
        deviceBounds.Intersect(new SKRect(0, 0, fullWidth, fullHeight));
        if (options.PixelRect is { } pixels)
            deviceBounds = pixels;

        var width = (int)Math.Ceiling(deviceBounds.Width);
        var height = (int)Math.Ceiling(deviceBounds.Height);
        if (width <= 0 || height <= 0)
            throw new InvalidPageGeometryException(
                $"Page clip resolves to an invalid bitmap size: {width} x {height} pixels.");

        var pixelCount = (long)width * height;
        if (pixelCount > options.MaxPixelCount)
            throw new RenderResourceLimitException(
                $"Page render would allocate {width} x {height} pixels ({pixelCount:N0}), " +
                $"exceeding the configured limit of {options.MaxPixelCount:N0} pixels.");

        return new PagePlacement(m, deviceBounds, fullWidth, fullHeight, width, height);
    }

    private static SKRect TransformBounds(SKMatrix matrix, SKRect rect)
    {
        var p1 = matrix.MapPoint(new SKPoint(rect.Left, rect.Top));
        var p2 = matrix.MapPoint(new SKPoint(rect.Right, rect.Top));
        var p3 = matrix.MapPoint(new SKPoint(rect.Right, rect.Bottom));
        var p4 = matrix.MapPoint(new SKPoint(rect.Left, rect.Bottom));

        var left = MathF.Min(MathF.Min(p1.X, p2.X), MathF.Min(p3.X, p4.X));
        var top = MathF.Min(MathF.Min(p1.Y, p2.Y), MathF.Min(p3.Y, p4.Y));
        var right = MathF.Max(MathF.Max(p1.X, p2.X), MathF.Max(p3.X, p4.X));
        var bottom = MathF.Max(MathF.Max(p1.Y, p2.Y), MathF.Max(p3.Y, p4.Y));
        return new SKRect(left, top, right, bottom);
    }

    public static PdfRectangle ResolveEffectiveRenderBox(PdfPage page) => page.EffectiveCropBox;

    private static int CeilingPixelCount(double value)
    {
        if (value <= 0)
            return 0;

        var rounded = Math.Round(value);
        if (Math.Abs(value - rounded) < 1e-4)
            return Math.Max(1, (int)rounded);
        return Math.Max(1, (int)Math.Ceiling(value));
    }

    /// <summary>
    /// Render a PDF page and encode it as a PNG into <paramref name="destination"/>.
    /// Convenience for framework-neutral consumers that want bytes/streams rather
    /// than an <see cref="SKBitmap"/> (e.g. a web handler or a non-Skia UI). For an
    /// <see cref="SKImage"/>/<see cref="SKPicture"/> path, call <see cref="RenderPage(PdfPage, RenderOptions)"/>
    /// and use SkiaSharp directly.
    /// </summary>
    public void RenderPageToPng(PdfPage page, Stream destination, RenderOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        using var bitmap = RenderPage(page, options ?? new RenderOptions(), cancellationToken);
        BitmapPng.Write(bitmap, destination);
    }
}
