using System.Globalization;
using Excise.Core.ColorSpaces;
using Excise.Core.Filters.Jpx;
using Excise.Core.Primitives;
using Excise.Rendering.Paper;
using SkiaSharp;

namespace Excise.Rendering;

internal partial class RenderContext
{
    private void RenderImageXObject(Excise.Core.Primitives.PdfStream imageStream)
    {
        var width = imageStream.GetInt("Width", 0);
        var height = imageStream.GetInt("Height", 0);
        if (width <= 0 || height <= 0)
            return;

        // Type 3 clipping text render modes (Tr 4-7, #514): an image painted
        // by the CharProc contributes its unit-square bounds to the glyph's
        // clip shape. This is a bbox approximation — for an /ImageMask glyph
        // the reference behaviour clips to the mask's inked pixels, which a
        // path-based clip cannot express; the declared d1 box (applied as a
        // clip on the glyph) still bounds it. Exact raster-mask clip
        // contribution is a documented follow-up on #514.
        if (_type3ClipCollector != null)
        {
            using var unitSquare = new SKPath();
            unitSquare.AddRect(new SKRect(0, 0, 1, 1));
            CollectType3ClipCoverage(unitSquare, null);
        }
        if (_type3ClipOnlyPass)
            return;

        if (ImageMissesBandClip())
            return;

        // Before the first sample read below (the pattern stencil reads them
        // too), so the scope can tell whether this render is the one that
        // decoded them (#1468).
        _resourceScope.NoteImageSampleRead(imageStream);

        if (imageStream.GetBool("ImageMask") &&
            CurrentFillPatternName != null &&
            (_canvas.IsCollecting
                ? FillImageMaskOnPaper(imageStream, width, height)
                : TryDrawImageMaskWithPattern(imageStream, width, height)))
        {
            return;
        }

        // ISO 32000-2 §8.9.6.2: an /ImageMask true image dictionary's
        // /BitsPerComponent "shall not be specified" -- implicitly 1. Real
        // producers commonly omit it (it's the norm, not an edge case), and
        // GetInt's default-to-8 for the missing key meant CreateBitmapFromRawData's
        // `bitsPerComponent == 1 && isImageMask` check never triggered for a
        // spec-conformant stencil mask: it fell through into the non-mask
        // decode path and rendered as a blank page, silently. Force 1 for
        // ImageMask regardless of what the key says (or doesn't).
        var isImageMaskForBpc = imageStream.GetBool("ImageMask");
        var bitsPerComponent = isImageMaskForBpc ? 1 : imageStream.GetInt("BitsPerComponent", 8);
        var colorSpace = ResolveImageColorSpaceFamilyName(imageStream);
        if (TryDrawProcessColorantImageWithOverprint(imageStream, width, height, bitsPerComponent))
        {
            ReportPhoto(imageStream, bitsPerComponent, bitmap: null);
            return;
        }

        SKBitmap? mutableBitmap = null;
        try
        {
            var bitmap = GetOrDecodeImageBitmap(
                imageStream, width, height, bitsPerComponent, colorSpace, MayDecodeOnlyBandPixels(imageStream));
            if (bitmap == null)
            {
                // The single common exit for EVERY image that fails to produce
                // a bitmap, and it used to be silent.
                //
                // #878's guard made the RAW-SAMPLE path announce itself, but a
                // codec path (DCTDecode / JPX) fails earlier and never reaches
                // it — pdf.js issue18042.pdf declares a 7300x7600 DeviceRGB
                // /DCTDecode image whose stream is FOUR BYTES, so the JPEG
                // decode simply returns null and four pages rendered blank
                // with nothing anywhere saying why.
                //
                // Drawing nothing is the RIGHT behaviour here and is not being
                // changed: pdftocairo also renders it blank ("Could not find
                // start of jpeg data"), while mutool fills the image area with
                // a SOLID BLACK BOX. excise must not copy mutool — a black
                // rectangle where an undecodable image was is indistinguishable
                // from a successful redaction, which is the precise hazard #874
                // and #878 exist to prevent. So: same pixels, but say so.
                _options.Diagnostics?.Add(
                    $"Image XObject produced no bitmap ({DescribeFilters(imageStream)}, " +
                    $"{width}x{height}, {bitsPerComponent} bpc, {colorSpace}); nothing drawn.");
                return;
            }

            ReportPhoto(imageStream, bitsPerComponent, bitmap);
            var interpolate = imageStream.GetBool("Interpolate");

            // Draw the image at unit square (0,0)-(1,1), the CTM handles positioning
            using var paint = new SKPaint
            {
                BlendMode = CurrentBlendMode,
                IsAntialias = _options.AntiAlias
            };
            if (CurrentFillAlpha < 1.0f)
            {
                paint.Color = paint.Color.WithAlpha((byte)(CurrentFillAlpha * 255));
            }

            // §11.6.4.3: the graphics state's soft mask applies to images as it
            // does to paths and text, unless the image brings its own mask
            // (/SMask, /Mask, or /SMaskInData other than 0), which overrides it
            // for this image only. Images never went through it, so an
            // ExtGState /SMask on an image was dropped and the image drew
            // unmasked (#2172). The layer bounds are the unit square in USER
            // space, before the image-pixel scale below; the mask group itself
            // is placed by the gs-time CTM (RenderFormSoftMaskBitmap).
            var drawImage = () =>
            {
                _canvas.Save();
                try
                {
                    // Images are drawn into a 1x1 unit square, scaled by the CTM
                    // We need to flip Y because images have origin at top-left
                    _canvas.Scale(1.0f / width, -1.0f / height);
                    _canvas.Translate(0, -height);

                    if (!TryDrawImageWithSoftMask(bitmap, imageStream, width, height, paint) &&
                        !TryDrawImageWithExplicitMask(bitmap, imageStream, width, height, paint))
                    {
                        var bitmapToDraw = bitmap;
                        if (imageStream.GetOptional("SMask") != null)
                        {
                            mutableBitmap = bitmap.Copy(SKColorType.Rgba8888);
                            if (mutableBitmap != null)
                            {
                                ApplySoftMask(mutableBitmap, imageStream);
                                bitmapToDraw = mutableBitmap;
                            }
                        }

                        DrawBitmapShared(bitmapToDraw, new SKRect(0, 0, width, height), paint, interpolate);
                        CompositeImageIntoDeviceCmykBackdrop(bitmapToDraw, width, height, paint);
                    }
                }
                finally
                {
                    _canvas.Restore();
                }
            };
            var unitSquare = new SKRect(0, 0, 1, 1);
            if (_canvas.IsCollecting)
            {
                DrawImageOnPaper(imageStream, width, height, drawImage);
                return;
            }

            if (CurrentSoftMask == null || ImageOverridesGraphicsStateSoftMask(imageStream))
            {
                drawImage();
            }
            else if (CanWriteDeviceCmykDirectly)
            {
                // On a DeviceCMYK page the image would also be composited
                // straight into the retained CMYK backdrop, around the mask
                // layer, and later CMYK paint would blend with the UNMASKED
                // image (#1395's escape). Contain it in the layer and fold the
                // masked result back into the backdrop afterwards.
                var syncRegion = GetDeviceCmykSyncRegion(unitSquare);
                _deviceCmykDirectWriteSuppression++;
                try
                {
                    RenderWithCurrentSoftMask(drawImage, paint, unitSquare);
                }
                finally
                {
                    _deviceCmykDirectWriteSuppression--;
                }

                if (syncRegion is { } region)
                    SyncDeviceCmykBackdropForThisBitmap(region.Left, region.Top, region.Width, region.Height);
            }
            else
            {
                RenderWithCurrentSoftMask(drawImage, paint, unitSquare);
            }
        }
        finally
        {
            mutableBitmap?.Dispose();
        }
    }

    /// <summary>
    /// A zero-copy <see cref="SKImage"/> view of <paramref name="bitmap"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="SKImage.FromBitmap"/> copies every pixel of a MUTABLE bitmap,
    /// and <see cref="SKCanvas.DrawBitmap(SKBitmap, SKRect, SKPaint)"/> is exactly
    /// <c>FromBitmap</c> + <c>DrawImage</c>, so every image draw duplicated its
    /// decoded bitmap: 17-24 MB per page-1 cover image on the #1804 fixtures,
    /// allocated and freed on every render. For an IMMUTABLE bitmap Skia shares
    /// the refcounted pixel ref instead, so the pixels are identical and stay
    /// alive as long as the image does, including inside a recorded
    /// pattern-cell picture. Only for bitmaps nothing writes to after this call.
    /// </remarks>
    private static SKImage ShareAsImage(SKBitmap bitmap)
    {
        if (!bitmap.IsImmutable)
            bitmap.SetImmutable();
        return SKImage.FromBitmap(bitmap);
    }

    /// <summary>
    /// <see cref="SKCanvas.DrawBitmap(SKBitmap, SKRect, SKPaint)"/> without its
    /// pixel copy: the same <c>DrawImage(image, dest, paint)</c> call on a shared
    /// image (<see cref="ShareAsImage"/>).
    /// </summary>
    private void DrawBitmapShared(SKBitmap bitmap, SKRect dest, SKPaint? paint = null, bool interpolate = false)
    {
        if (_canvas.IsCollecting)
        {
            if (!bitmap.IsImmutable)
                bitmap.SetImmutable();
            _canvas.CollectBitmap(bitmap, dest, paint);
            return;
        }

        using var image = ShareAsImage(bitmap);

        // #2529: a bitmap reduced to its place's device pixels is copied onto them, not sampled again.
        var matrix = _canvas.TotalMatrix;
        if (TrySnapToDevicePixels(matrix, dest, out var snapped, out var width, out var height) &&
            width == bitmap.Width && height == bitmap.Height)
        {
            _canvas.Save();
            _canvas.SetMatrix(snapped);
            _canvas.DrawImage(image, dest, new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None), paint);
            _canvas.Restore();
            return;
        }

        _canvas.DrawImage(image, dest, ImageSampling(matrix, bitmap.Width, bitmap.Height, dest, interpolate), paint);
    }

    /// <summary>
    /// The matrix that puts <paramref name="dest"/> on whole device pixels, growing it outward
    /// by less than a pixel a side, and the pixels it then covers along the image's own width
    /// and height (#2529). An image reduced to exactly that size reaches the page in one
    /// resampling. mutool and pdftocairo place images on the same outer rectangle. False for
    /// a skewed placement, and on a DeviceCMYK page, whose backdrop copy of the image
    /// (<see cref="CompositeImageIntoDeviceCmykBackdrop"/>) uses the unsnapped matrix.
    /// </summary>
    private bool TrySnapToDevicePixels(SKMatrix matrix, SKRect dest, out SKMatrix snapped, out int width, out int height)
    {
        snapped = matrix;
        width = height = 0;
        var upright = matrix.SkewX == 0 && matrix.SkewY == 0;
        var quarterTurn = matrix.ScaleX == 0 && matrix.ScaleY == 0;
        if ((!upright && !quarterTurn) || CanWriteDeviceCmykDirectly)
            return false;

        // Far enough from a pixel edge that float noise does not add a pixel.
        const double tolerance = 0.01;
        const double limit = 1 << 20;
        var device = MapRect(matrix, dest);
        if (!(device.Left > -limit && device.Top > -limit && device.Right < limit && device.Bottom < limit) ||
            device.Width <= tolerance || device.Height <= tolerance)
            return false;

        var left = Math.Floor(device.Left + PageGridPhase.X + tolerance);
        var top = Math.Floor(device.Top + PageGridPhase.Y + tolerance);
        var right = Math.Max(left + 1, Math.Ceiling(device.Right + PageGridPhase.X - tolerance));
        var bottom = Math.Max(top + 1, Math.Ceiling(device.Bottom + PageGridPhase.Y - tolerance));
        var scaleX = (float)((right - left) / device.Width);
        var scaleY = (float)((bottom - top) / device.Height);
        snapped = SKMatrix.CreateScaleTranslation(
                scaleX, scaleY, (float)(left - (device.Left * scaleX)), (float)(top - (device.Top * scaleY)))
            .PreConcat(matrix);
        width = (int)(upright ? right - left : bottom - top);
        height = (int)(upright ? bottom - top : right - left);
        return true;
    }

    /// <summary>
    /// How an image's pixels are sampled when drawn to <paramref name="dest"/>
    /// under <paramref name="deviceFromLocal"/>, by the device length of each
    /// image axis (so rotation counts):
    /// <list type="bullet">
    /// <item>Drawn SMALLER on either axis, by at least a whole device pixel:
    /// linear with linear mipmaps, an average over each pixel's footprint
    /// (#2228). Point sampling drops whole source rows and columns, so thin
    /// lines vanish and scanned text breaks up. ISO 32000-2 leaves the sample
    /// to device mapping to the processor; mutool, pdftocairo and pdfium
    /// average whatever /Interpolate says (Ghostscript only when it is true).</item>
    /// <item>Drawn LARGER with /Interpolate true: bilinear (#2227). §8.9.5.3
    /// asks for interpolation when source samples cover many device pixels;
    /// mutool, Ghostscript and pdftocairo all honour it.</item>
    /// <item>Otherwise nearest. /Interpolate false or absent leaves enlargement
    /// to the processor, and at 4x and 10x all three references keep hard sample
    /// edges. Below 2x they split (Ghostscript nearest, mutool and pdftocairo
    /// smooth), and nearest is the spec-plain reading. Within a pixel of 1:1
    /// (an image already decoded at its device size) nearest copies pixels.</item>
    /// </list>
    /// </summary>
    internal static SKSamplingOptions ImageSampling(
        SKMatrix deviceFromLocal, int bitmapWidth, int bitmapHeight, SKRect dest, bool interpolate)
    {
        var deviceWidth = Math.Abs(dest.Width) * Math.Sqrt(
            ((double)deviceFromLocal.ScaleX * deviceFromLocal.ScaleX) + ((double)deviceFromLocal.SkewY * deviceFromLocal.SkewY));
        var deviceHeight = Math.Abs(dest.Height) * Math.Sqrt(
            ((double)deviceFromLocal.SkewX * deviceFromLocal.SkewX) + ((double)deviceFromLocal.ScaleY * deviceFromLocal.ScaleY));

        if (deviceWidth + 1 <= bitmapWidth || deviceHeight + 1 <= bitmapHeight)
            return new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);

        if (interpolate && (deviceWidth >= bitmapWidth + 1 || deviceHeight >= bitmapHeight + 1))
            return new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);

        return new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None);
    }

    private bool TryDrawImageMaskWithPattern(
        Excise.Core.Primitives.PdfStream imageStream,
        int width,
        int height)
    {
        if (CurrentFillPatternName == null)
            return false;

        // A name that resolves to no pattern (an unknown name, or a Pattern space before
        // any scn, #2428) paints nothing, as a path fill does.
        if (ResolvePatternFromActiveResources(CurrentFillPatternName) == null)
            return true;

        SKBitmap? stencil = null;
        try
        {
            stencil = CreateImageMaskStencilBitmap(imageStream.DecodedDataOrEmpty, width, height, imageStream);
            if (stencil == null)
                return false;

            _canvas.Save();
            try
            {
                // Image XObjects paint into the unit square in the current
                // user space. The source pixel grid is only the stencil
                // sampler; pattern colors must still be evaluated in that
                // current user space, not in source-pixel coordinates.
                var dest = new SKRect(0, 0, 1, 1);
                using var clipPath = new SKPath();
                clipPath.AddRect(dest);

                _canvas.SaveLayer();
                try
                {
                    if (!RenderFillPattern(clipPath))
                        return false;

                    using var maskPaint = new SKPaint
                    {
                        BlendMode = SKBlendMode.DstIn,
                        IsAntialias = _options.AntiAlias
                    };
                    DrawImageMaskStencil(stencil, dest, maskPaint);
                }
                finally
                {
                    _canvas.Restore();
                }

                return true;
            }
            finally
            {
                _canvas.Restore();
            }
        }
        catch (Exception __ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(__ex))
        {
            return false;
        }
        finally
        {
            stencil?.Dispose();
        }
    }

    private void DrawImageMaskStencil(SKBitmap stencil, SKRect dest, SKPaint maskPaint)
    {
#pragma warning disable CA2000 // #2363: disposed by the using block below
        if (TryCreateDeviceSpaceAreaResampledStencil(stencil, dest, out var coverage, out var deviceDest) &&
#pragma warning restore CA2000
            coverage != null)
        {
            using (coverage)
            {
                _canvas.Save();
                try
                {
                    _canvas.SetMatrix(SKMatrix.Identity);
                    DrawBitmapShared(coverage, deviceDest, maskPaint);
                }
                finally
                {
                    _canvas.Restore();
                }
            }

            return;
        }

        using var stencilImage = ShareAsImage(stencil);
        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
        _canvas.Save();
        try
        {
            _canvas.Translate(dest.Left, dest.Bottom);
            _canvas.Scale(dest.Width / stencil.Width, -dest.Height / stencil.Height);
            _canvas.DrawImage(
                stencilImage,
                new SKRect(0, 0, stencil.Width, stencil.Height),
                sampling,
                maskPaint);
        }
        finally
        {
            _canvas.Restore();
        }
    }

    private bool TryCreateDeviceSpaceAreaResampledStencil(
        SKBitmap stencil,
        SKRect dest,
        out SKBitmap? coverage,
        out SKRect deviceDest)
    {
        coverage = null;
        deviceDest = default;
        var matrix = _canvas.TotalMatrix;
        const float epsilon = 0.001f;
        if (Math.Abs(matrix.SkewX) > epsilon ||
            Math.Abs(matrix.SkewY) > epsilon ||
            Math.Abs(matrix.ScaleX) <= epsilon ||
            Math.Abs(matrix.ScaleY) <= epsilon)
            return false;

        var deviceBounds = MapAxisAlignedRect(matrix, dest);
        var deviceLeft = (int)Math.Floor(deviceBounds.Left);
        var deviceTop = (int)Math.Floor(deviceBounds.Top);
        var deviceRight = (int)Math.Ceiling(deviceBounds.Right);
        var deviceBottom = (int)Math.Ceiling(deviceBounds.Bottom);
        var destWidth = deviceRight - deviceLeft;
        var destHeight = deviceBottom - deviceTop;
        if (destWidth <= 0 || destHeight <= 0)
            return false;
        if (destWidth >= stencil.Width && destHeight >= stencil.Height)
            return false;

        const int maxCoveragePixels = 16_000_000;
        if ((long)destWidth * destHeight > maxCoveragePixels)
            return false;

        coverage = CreateDeviceSpaceAreaResampledStencil(
            stencil,
            dest,
            matrix,
            deviceLeft,
            deviceTop,
            destWidth,
            destHeight);
        if (coverage == null)
            return false;

        deviceDest = new SKRect(deviceLeft, deviceTop, deviceRight, deviceBottom);
        return true;
    }

    private static SKRect MapAxisAlignedRect(SKMatrix matrix, SKRect rect)
    {
        var x0 = matrix.ScaleX * rect.Left + matrix.TransX;
        var x1 = matrix.ScaleX * rect.Right + matrix.TransX;
        var y0 = matrix.ScaleY * rect.Top + matrix.TransY;
        var y1 = matrix.ScaleY * rect.Bottom + matrix.TransY;
        return new SKRect(
            Math.Min(x0, x1),
            Math.Min(y0, y1),
            Math.Max(x0, x1),
            Math.Max(y0, y1));
    }

    private static SKRect MapRect(SKMatrix matrix, SKRect rect)
    {
        var p0 = MapPoint(matrix, rect.Left, rect.Top);
        var p1 = MapPoint(matrix, rect.Right, rect.Top);
        var p2 = MapPoint(matrix, rect.Right, rect.Bottom);
        var p3 = MapPoint(matrix, rect.Left, rect.Bottom);
        return new SKRect(
            Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X)),
            Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y)),
            Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X)),
            Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y)));
    }

    private static SKPoint MapPoint(SKMatrix matrix, float x, float y)
        => new(
            (matrix.ScaleX * x) + (matrix.SkewX * y) + matrix.TransX,
            (matrix.SkewY * x) + (matrix.ScaleY * y) + matrix.TransY);

    private bool TryGetLayerBounds(SKRect? preferredBounds, out SKRect bounds)
    {
        bounds = preferredBounds ?? _canvas.LocalClipBounds;
        var clipBounds = _canvas.LocalClipBounds;
        if (bounds.Width > 0 && bounds.Height > 0 && clipBounds.Width > 0 && clipBounds.Height > 0)
        {
            bounds.Intersect(clipBounds);
            return bounds.Width > 0 && bounds.Height > 0;
        }

        if (bounds.Width <= 0 || bounds.Height <= 0)
            bounds = clipBounds;

        if (bounds.Width <= 0 || bounds.Height <= 0)
            bounds = _canvas.DeviceClipBounds;

        return bounds.Width > 0 && bounds.Height > 0;
    }

    private (int Width, int Height) EstimateSoftMaskBitmapSize(SKRect localBounds)
    {
        var deviceBounds = MapRect(_canvas.TotalMatrix, localBounds);
        var targetWidth = Math.Max(1, (int)Math.Ceiling(deviceBounds.Width));
        var targetHeight = Math.Max(1, (int)Math.Ceiling(deviceBounds.Height));
        return ClampSoftMaskTargetSize(targetWidth, targetHeight, targetWidth, targetHeight);
    }

    private static SKBitmap? CreateDeviceSpaceAreaResampledStencil(
        SKBitmap source,
        SKRect dest,
        SKMatrix deviceFromLocal,
        int deviceLeft,
        int deviceTop,
        int destWidth,
        int destHeight)
    {
        if (destWidth <= 0 || destHeight <= 0)
            return null;

        var pixels = new byte[destWidth * destHeight * 4];
        var sourceScaleX = source.Width / (double)dest.Width;
        var sourceScaleY = source.Height / (double)dest.Height;
        var localPixelWidth = Math.Abs(1.0 / deviceFromLocal.ScaleX);
        var localPixelHeight = Math.Abs(1.0 / deviceFromLocal.ScaleY);
        var localPixelArea = localPixelWidth * localPixelHeight;
        var dst = 0;

        for (var y = 0; y < destHeight; y++)
        {
            var localY0 = (deviceTop + y - deviceFromLocal.TransY) / deviceFromLocal.ScaleY;
            var localY1 = (deviceTop + y + 1 - deviceFromLocal.TransY) / deviceFromLocal.ScaleY;
            var localTop = Math.Min(localY0, localY1);
            var localBottom = Math.Max(localY0, localY1);
            var clippedTop = Math.Max(dest.Top, localTop);
            var clippedBottom = Math.Min(dest.Bottom, localBottom);

            for (var x = 0; x < destWidth; x++)
            {
                var localX0 = (deviceLeft + x - deviceFromLocal.TransX) / deviceFromLocal.ScaleX;
                var localX1 = (deviceLeft + x + 1 - deviceFromLocal.TransX) / deviceFromLocal.ScaleX;
                var localLeft = Math.Min(localX0, localX1);
                var localRight = Math.Max(localX0, localX1);
                var clippedLeft = Math.Max(dest.Left, localLeft);
                var clippedRight = Math.Min(dest.Right, localRight);

                byte alpha = 0;
                if (clippedRight > clippedLeft && clippedBottom > clippedTop)
                {
                    var sourceLeft = (clippedLeft - dest.Left) * sourceScaleX;
                    var sourceRight = (clippedRight - dest.Left) * sourceScaleX;
                    // PDF image space maps the first image sample row to the
                    // top of the unit-square image area. Normal image drawing
                    // applies this as a Y flip; the device-space stencil path
                    // must do the same while sampling coverage directly.
                    var sourceTop = (dest.Bottom - clippedBottom) * sourceScaleY;
                    var sourceBottom = (dest.Bottom - clippedTop) * sourceScaleY;
                    var averageAlpha = AverageAlphaOverSourceRect(
                        source,
                        sourceLeft,
                        sourceTop,
                        sourceRight,
                        sourceBottom);
                    var coveredLocalArea = (clippedRight - clippedLeft) * (clippedBottom - clippedTop);
                    var devicePixelCoverage = localPixelArea > 0
                        ? Math.Clamp(coveredLocalArea / localPixelArea, 0, 1)
                        : 0;
                    alpha = (byte)Math.Clamp(
                        (int)Math.Round(averageAlpha * devicePixelCoverage),
                        0,
                        255);
                }

                // The bitmap is declared premultiplied, so partial stencil
                // pixels must use premultiplied white rather than RGB 255.
                pixels[dst++] = alpha;
                pixels[dst++] = alpha;
                pixels[dst++] = alpha;
                pixels[dst++] = alpha;
            }
        }

        return CreateBitmapFromRgbaBytes(destWidth, destHeight, pixels);
    }

    private static double AverageAlphaOverSourceRect(
        SKBitmap source,
        double left,
        double top,
        double right,
        double bottom)
    {
        left = Math.Clamp(left, 0, source.Width);
        right = Math.Clamp(right, 0, source.Width);
        top = Math.Clamp(top, 0, source.Height);
        bottom = Math.Clamp(bottom, 0, source.Height);
        if (right <= left || bottom <= top)
            return 0;

        var firstSourceX = Math.Max(0, (int)Math.Floor(left));
        var lastSourceX = Math.Min(source.Width - 1, (int)Math.Ceiling(right) - 1);
        var firstSourceY = Math.Max(0, (int)Math.Floor(top));
        var lastSourceY = Math.Min(source.Height - 1, (int)Math.Ceiling(bottom) - 1);
        var weightedAlpha = 0.0;
        var coveredArea = 0.0;

        for (var sy = firstSourceY; sy <= lastSourceY; sy++)
        {
            var yCoverage = Math.Min(sy + 1, bottom) - Math.Max(sy, top);
            if (yCoverage <= 0)
                continue;

            for (var sx = firstSourceX; sx <= lastSourceX; sx++)
            {
                var xCoverage = Math.Min(sx + 1, right) - Math.Max(sx, left);
                if (xCoverage <= 0)
                    continue;

                var area = xCoverage * yCoverage;
                weightedAlpha += source.GetPixel(sx, sy).Alpha * area;
                coveredArea += area;
            }
        }

        return coveredArea > 0 ? weightedAlpha / coveredArea : 0;
    }

    /// <summary>
    /// True when this is a band render (<see cref="RenderOptions.ClipRect"/>) and
    /// the image's unit square, mapped to device space and padded for
    /// antialiasing and filtering, lies wholly outside the canvas's device clip.
    /// Nothing the image draws can then reach the canvas, so skipping it is
    /// pixel-identical, and it saves decoding and reducing the whole image at
    /// the band's dpi: the viewer draws a zoomed page as several bands, and each
    /// paid for every image on the page (see issue #2343).
    /// Full-page renders are left alone, so what they report about an image
    /// they cannot decode is unchanged.
    /// </summary>
    private bool ImageMissesBandClip()
    {
        if (!_options.ClipRect.HasValue)
            return false;

        var device = _canvas.TotalMatrix.MapRect(new SKRect(0, 0, 1, 1));
        if (!float.IsFinite(device.Left) || !float.IsFinite(device.Top)
            || !float.IsFinite(device.Right) || !float.IsFinite(device.Bottom))
            return false;

        device.Inflate(2, 2);
        var clip = _canvas.DeviceClipBounds;
        return device.Right <= clip.Left || device.Left >= clip.Right
            || device.Bottom <= clip.Top || device.Top >= clip.Bottom;
    }

    /// <summary>
    /// The context that draws straight onto the page bitmap, set by <see cref="SkiaRenderer"/>.
    /// Child contexts (pattern cells, groups, masks) draw onto canvases that are later
    /// replayed or composited elsewhere, so their device clip is not what the page shows.
    /// </summary>
    internal bool DrawsOnPageBitmap { get; init; }

    /// <summary>
    /// How far a band's pixels sit from the whole page's, within half a pixel: the viewer's bands
    /// start between pixels at most zooms. Images snap to the page's pixels (#2529), so every
    /// band gives an image the same size.
    /// </summary>
    internal SKPoint PageGridPhase { get; init; }

    /// <summary>
    /// #2352: true when this draw of <paramref name="imageStream"/> may decode only the
    /// target pixels inside the band's clip (<see cref="BandDecodeWindow"/>). Only for a
    /// band render on the page bitmap, and only where the decoded bitmap is drawn as it
    /// is: no /SMask, /Mask or graphics-state soft mask (those resample or composite the
    /// bitmap through another grid) and no direct DeviceCMYK backdrop write (which reads
    /// the whole bitmap). A JPX codec and a DCT codec drawing its own colours decode whole
    /// images, so their cache key stays window-free. A DCT image in an Indexed, Separation
    /// or DeviceN space is read as samples and reduced by <see cref="RawSampleImageDecoder"/>
    /// like a Flate image (#2517): that reduction fills only the window.
    /// </summary>
    private bool MayDecodeOnlyBandPixels(Excise.Core.Primitives.PdfStream imageStream)
        => _options.ClipRect.HasValue
            && (!IsTerminalDctFilter(imageStream.Filters) || TryResolveColorantSampleColorSpace(imageStream) != null)
            && !imageStream.Filters.Contains("JPXDecode")
            && DrawsOnPageBitmap
            && _type3ClipCollector == null
            && CurrentSoftMask == null
            && !CanWriteDeviceCmykDirectly
            && !imageStream.GetBool("ImageMask")
            && !ImageOverridesGraphicsStateSoftMask(imageStream);

    /// <summary>Target pixels kept around the clip for the draw's filter (bilinear reads one neighbour).</summary>
    private const int BandDecodeWindowMargin = 2;

    /// <summary>
    /// #2352: the rows and columns of a <paramref name="targetWidth"/> x
    /// <paramref name="targetHeight"/> image grid that can reach the device clip, padded
    /// by <see cref="BandDecodeWindowMargin"/>, or null for the whole grid. The canvas
    /// matrix maps the image's unit square at this point (decode runs before the draw's
    /// pixel scale), with row 0 at unit y = 1. A draw at least a device pixel smaller
    /// than the grid samples mipmaps, whose coarser levels average pixels across the
    /// window's edge, so it keeps the whole grid.
    /// </summary>
    private SKRectI? BandDecodeWindow(int targetWidth, int targetHeight)
    {
        var matrix = _canvas.TotalMatrix;
        if (TrySnapToDevicePixels(matrix, new SKRect(0, 0, 1, 1), out var snapped, out var snappedWidth, out var snappedHeight) &&
            snappedWidth == targetWidth && snappedHeight == targetHeight)
            matrix = snapped; // the draw's own placement (#2529)
        if (matrix.Persp0 != 0 || matrix.Persp1 != 0 || matrix.Persp2 != 1)
            return null;
        var deviceWidth = Math.Sqrt(((double)matrix.ScaleX * matrix.ScaleX) + ((double)matrix.SkewY * matrix.SkewY));
        var deviceHeight = Math.Sqrt(((double)matrix.SkewX * matrix.SkewX) + ((double)matrix.ScaleY * matrix.ScaleY));
        if (deviceWidth + 1 <= targetWidth || deviceHeight + 1 <= targetHeight)
            return null;
        if (!matrix.TryInvert(out var inverse))
            return null;

        var unit = inverse.MapRect(_canvas.DeviceClipBounds);
        if (!float.IsFinite(unit.Left) || !float.IsFinite(unit.Top)
            || !float.IsFinite(unit.Right) || !float.IsFinite(unit.Bottom))
            return null;

        var left = Math.Max(0, Math.Floor(unit.Left * (double)targetWidth) - BandDecodeWindowMargin);
        var right = Math.Min(targetWidth, Math.Ceiling(unit.Right * (double)targetWidth) + BandDecodeWindowMargin);
        var top = Math.Max(0, Math.Floor((1 - (double)unit.Bottom) * targetHeight) - BandDecodeWindowMargin);
        var bottom = Math.Min(targetHeight, Math.Ceiling((1 - (double)unit.Top) * targetHeight) + BandDecodeWindowMargin);
        if (left <= 0 && top <= 0 && right >= targetWidth && bottom >= targetHeight)
            return null;
        if (right <= left || bottom <= top)
            return SKRectI.Empty;
        return new SKRectI((int)left, (int)top, (int)right, (int)bottom);
    }

    private SKBitmap? GetOrDecodeImageBitmap(
        Excise.Core.Primitives.PdfStream imageStream,
        int width,
        int height,
        int bitsPerComponent,
        string colorSpace,
        bool mayDecodeOnlyBandPixels = false)
    {
        var key = CreateImageBitmapCacheKey(imageStream, width, height, bitsPerComponent, colorSpace);
        var window = mayDecodeOnlyBandPixels ? BandDecodeWindow(key.TargetWidth, key.TargetHeight) : null;
        key = key with { Window = window };
        if (_resourceScope.TryGetDecodedImage(imageStream, key, out var bitmap))
        {
            ImageBitmapCacheHits++;
            return bitmap;
        }

        // A picture drawn in several places can round to sizes a pixel apart (#2529), which
        // the codec decodes alike.
        var sharedKey = SharedJpegKey(imageStream, key);
        if (sharedKey is { } shared && _resourceScope.TryGetDecodedImage(imageStream, shared, out bitmap))
        {
            _resourceScope.CacheDecodedImage(imageStream, key, bitmap);
            ImageBitmapCacheHits++;
            return bitmap;
        }

        ImageBitmapCacheMisses++;
        bitmap = DecodeImageBitmap(imageStream, width, height, bitsPerComponent, colorSpace, window);
        _resourceScope.CacheDecodedImage(imageStream, key, bitmap);
        if (sharedKey is { } reduced && bitmap?.Width == reduced.TargetWidth && bitmap.Height == reduced.TargetHeight)
            _resourceScope.CacheDecodedImage(imageStream, reduced, bitmap);
        // The bitmap is all the rest of this draw needs from the samples.
        var released = _resourceScope.ReleaseImageSamplesEarly(imageStream);

        // F3 (#1207): and nothing else needs the ENCODED bytes either. The store
        // pins every resolved object for the document's lifetime; for a one-shot
        // render that held ~110 MB of compressed image data at the x4 peak after
        // F2. Forget the object: the bitmap cache is keyed by object number, so a
        // second draw of the same image still hits it, and if anything does
        // resolve the object again the store re-parses it from the file. Only
        // when this render releases samples (the viewer opts out and keeps its
        // pages warm) and only if the release actually happened — a stream still
        // holding decoded bytes refused it, which means someone else wrote them,
        // and that stream is not ours to forget. The store refuses anything
        // that is not byte-for-byte the file's object (edited, replaced, added):
        // the cache is where an edit lives until the save. Nor while another
        // render reads the stream (#2344): the viewer would keep drawing from
        // the instance the store forgot, and its next render would inflate a
        // fresh copy of every image on the page.
        if (released && !imageStream.IsDecoded)
            _page.Document.TryEvictFromCache(imageStream);
        return bitmap;
    }

    private SKBitmap? DecodeImageBitmap(
        Excise.Core.Primitives.PdfStream imageStream,
        int width,
        int height,
        int bitsPerComponent,
        string colorSpace,
        SKRectI? bandWindow = null)
    {
        try
        {
            var filters = imageStream.Filters;
            if (IsTerminalDctFilter(filters))
            {
                var (targetWidth, targetHeight) = EstimateImageDecodeSize(width, height);
                var dctData = GetTerminalDctData(imageStream, filters);
                var decodeParametersColorTransform = GetTerminalDctDecodeParmsColorTransform(imageStream, filters);

                // #2182 / #2223 — an Indexed, Separation or DeviceN DCT image:
                // the decoded bytes are palette indices or colorant tints
                // (§8.6.6.3-5). The generic decode below would paint the JPEG's
                // own components as RGB and skip the lookup table or tint
                // transform.
                if (TryResolveColorantSampleColorSpace(imageStream) is { } colorantColorSpace)
                {
#pragma warning disable CA2000 // #2363: returned to the caller, which owns it
                    var colorants = DctImageDecoder.DecodeColorantSamples(new DctColorantDecodeRequest(
#pragma warning restore CA2000
                        dctData,
                        width,
                        height,
                        targetWidth,
                        targetHeight,
                        colorantColorSpace,
                        decodeParametersColorTransform,
                        GetImageDecodeArray(imageStream),
                        TryGetColorKeyMask(imageStream, colorantColorSpace.Components),
                        _cancellationToken,
                        TargetWindow: bandWindow),
                        out var colorantFailure,
                        out var colorantReducedForCeiling);
                    if (colorantFailure == DctImageDecoder.DctDecodeFailure.ComponentCountContradictsColorSpace)
                    {
                        AddDiagnostic(
                            "recovered malformation: DCTDecode image refused — its SOF has fewer " +
                            $"components than the dictionary's /ColorSpace ({colorantColorSpace.Type}, " +
                            $"{colorantColorSpace.Components}) needs; no image drawn (#2223)");
                        return null;
                    }

                    return NoteCeilingReducedDecode(colorants, colorantReducedForCeiling, width, height);
                }

                if (DctImageDecoder.ResolveColorTransform(
                        dctData,
                        colorSpace,
                        decodeParametersColorTransform) is { } colorTransform)
                {
                    var resolvedColorSpace = ResolveSampleColorSpace(imageStream, colorSpace);
                    var decoded = DctImageDecoder.Decode(new DctImageDecodeRequest(
                        dctData,
                        width,
                        height,
                        targetWidth,
                        targetHeight,
                        colorSpace,
                        colorTransform,
                        resolvedColorSpace,
                        GetImageDecodeArray(imageStream),
                        TryGetColorKeyMask(imageStream, resolvedColorSpace.Components),
                        _cancellationToken),
                        out var dctFailure,
                        out var dctReducedForCeiling);
                    if (decoded != null)
                    {
                        return NoteCeilingReducedDecode(
                            InterpretDecodedJpegSamples(decoded, imageStream, resolvedColorSpace),
                            dctReducedForCeiling, width, height);
                    }

                    // #1383 — a JPEG whose component count contradicts the
                    // dictionary's /ColorSpace describes two incompatible
                    // images, not one ambiguous one. Draw NOTHING rather than
                    // handing it to a generic decode that ignores the
                    // dictionary and paints Skia's 0x80 fill as a flat grey
                    // rectangle the reader cannot distinguish from content.
                    if (dctFailure == DctImageDecoder.DctDecodeFailure
                            .ComponentCountContradictsColorSpace)
                    {
                        AddDiagnostic(
                            "recovered malformation: DCTDecode image refused — its SOF " +
                            "component count contradicts the dictionary's /ColorSpace " +
                            $"({colorSpace}); no image drawn (#1383)");
                        return null;
                    }
                }

                var encoded = EncodedImageDecoder.Decode(
                    new EncodedImageDecodeRequest(
                        dctData,
                        GetDecodeSize(width, height, targetWidth, targetHeight),
                        _cancellationToken),
                    out var encodedReducedForCeiling);
                if (encoded != null)
                    encoded = InterpretDecodedJpegSamples(encoded, imageStream, ResolveSampleColorSpace(imageStream, colorSpace));
                return NoteCeilingReducedDecode(encoded, encodedReducedForCeiling, width, height);
            }

            if (filters.Contains("JPXDecode"))
            {
                var bitmap = DecodeJpxImage(imageStream, width, height);
                bitmap ??= EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(
                    imageStream.EncodedData,
                    CancellationToken: _cancellationToken));
                return bitmap;
            }

            // #1396 — a filter that attempted this stream and refused says why,
            // and that reason must reach the user. Without it the refusal
            // arrives as a bare "not decoded", indistinguishable from a stream
            // nothing has got to yet, and an unimplemented JBIG2 feature (our
            // gap) reads the same as a corrupt codestream (the file's).
            //
            // #1468: image decodes are deferred to first read, so the reason
            // does not exist until something attempts the decode. Attempt it
            // HERE — after the DCT/JPX branches, which read EncodedData and
            // must not inflate — so a refusal is recorded before it is checked
            // instead of vanishing into the catch below.
            // F2 (#1207/#1677): when this render releases samples anyway (the CLI,
            // thumbnails, print — the viewer opts out) and the draw is smaller than
            // the source, read the Flate stream row by row straight into the target
            // grid. The 88 MiB source array for a 6784x3392 CMYK image is never
            // allocated; the previous image's copy therefore never lingers as garbage
            // either. Falls through to the materialised path for anything it does not
            // handle, so pixels and refusals are unchanged there. Not while another
            // render of this page keeps its samples (#2349): that render needs the
            // decoded samples anyway, and a streamed read inflates the image a second
            // time, beside it, instead of once for both.
            if (_options.ReleaseDecodedImageSamples && !imageStream.IsDecoded
                && !_resourceScope.AnotherRenderKeepsPage()
#pragma warning disable CA2000 // #2363: returned to the caller, which owns it
                && TryDecodeStreamedSubsampled(imageStream, width, height, bitsPerComponent, colorSpace) is { } streamed)
#pragma warning restore CA2000
                return streamed;

#pragma warning disable CA2000 // #2363: returned to the caller, which owns it
            if (!_options.ReleaseDecodedImageSamples
                && TryDecodeThroughKeptLevels(imageStream, width, height, bitsPerComponent, colorSpace, bandWindow, out var leveled))
                return leveled;
#pragma warning restore CA2000

            imageStream.TryEnsureDecoded();
            if (imageStream.DecodeFailureReason is { } reason)
            {
                AddDiagnostic(
                    $"recovered malformation: {reason} — no image drawn " +
                    $"({width}x{height}, {bitsPerComponent} bpc, {colorSpace}) (#1396)");
                return null;
            }

            return CreateBitmapFromRawData(
                imageStream.DecodedData,
                width,
                height,
                bitsPerComponent,
                colorSpace,
                imageStream,
                bandWindow);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Excise.Core.Parsing.PdfParseException ex) when (ex.IsResourceGuard)
        {
            // #2225: a valid JPEG past the ceiling that no codec can decode at
            // a reduced cost (progressive, arithmetic-coded). Nothing was
            // decoded; draw a placeholder so the image's place is not silently
            // empty, and say so.
            if (DctImageDecoder.UnreducibleReason(ex) is { } unreducible)
            {
                AddDiagnostic(
                    $"DCTDecode image {width}x{height} is past the decode ceiling and, being " +
                    $"{unreducible}, cannot be decoded at a reduced scale; drawn as a placeholder (#2225)");
                return CreateUndecodedImagePlaceholder();
            }

            // #2104: an image codec refused a geometry past the decode ceiling.
            // Draw nothing (retrying the same bytes through another codec would
            // allocate what was just refused) and say so.
            AddDiagnostic(
                $"recovered malformation: {ex.Message} — no image drawn " +
                $"({width}x{height}, {bitsPerComponent} bpc, {colorSpace}) (#2104)");
            return null;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// #2225: what stands in for an image that is valid but was not decoded.
    /// A small light-grey tile with a darker border and diagonal cross, the
    /// usual "image not shown" mark, stretched over the image's place by the
    /// draw. Deliberately neither black (indistinguishable from a redaction
    /// box, #874/#878) nor a flat mid-grey (reads as image content, #1383).
    /// </summary>
    internal static SKBitmap CreateUndecodedImagePlaceholder()
    {
        const int size = 32;
        var bitmap = new SKBitmap(size, size, SKColorType.Rgba8888, SKAlphaType.Premul);
        bitmap.Erase(new SKColor(0xE6, 0xE6, 0xE6));
        var mark = new SKColor(0xA0, 0xA0, 0xA0);
        for (var i = 0; i < size; i++)
        {
            bitmap.SetPixel(i, i, mark);
            bitmap.SetPixel(size - 1 - i, i, mark);
            bitmap.SetPixel(i, 0, mark);
            bitmap.SetPixel(i, size - 1, mark);
            bitmap.SetPixel(0, i, mark);
            bitmap.SetPixel(size - 1, i, mark);
        }

        return bitmap;
    }

    /// <summary>
    /// #2187: a JPEG past the decode ceiling at full size is decoded at a
    /// reduced scale instead of refused. Say so: the image is drawn, but from
    /// fewer samples than the file holds.
    /// </summary>
    private SKBitmap? NoteCeilingReducedDecode(SKBitmap? bitmap, bool reducedForCeiling, int width, int height)
    {
        if (bitmap != null && reducedForCeiling)
        {
            AddDiagnostic(
                $"DCTDecode image {width}x{height} is past the decode ceiling at full size; " +
                $"drawn from a reduced-scale decode ({bitmap.Width}x{bitmap.Height}) (#2187)");
        }

        return bitmap;
    }

    /// <summary>
    /// <paramref name="key"/> with the size the codec reduces this JPEG to in place of the size
    /// asked for, or null when <see cref="DecodeImageBitmap"/> does not decode it that way.
    /// </summary>
    private ImageBitmapCacheKey? SharedJpegKey(PdfStream imageStream, ImageBitmapCacheKey key)
    {
        var filters = imageStream.Filters;
        if (key.ImageMask || key.DctColorTransform != null || !IsTerminalDctFilter(filters))
            return null;

        try
        {
            return TryResolveColorantSampleColorSpace(imageStream) == null &&
                EncodedImageDecoder.ReducedSize(
                    GetTerminalDctData(imageStream, filters),
                    GetDecodeSize(key.Width, key.Height, key.TargetWidth, key.TargetHeight)) is { } size
                ? key with { TargetWidth = size.Width, TargetHeight = size.Height }
                : null;
        }
        // DecodeImageBitmap meets the same fault, and reports it.
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { return null; }
    }

    private ImageBitmapCacheKey CreateImageBitmapCacheKey(
        Excise.Core.Primitives.PdfStream imageStream,
        int width,
        int height,
        int bitsPerComponent,
        string colorSpace)
    {
        var filters = imageStream.Filters;
        var isImageMask = imageStream.GetBool("ImageMask");
        var usesSoftMaskBudgetCappedEstimate = IsTerminalDctFilter(filters) || filters.Contains("JPXDecode");
        // #1403: the raw-sample path is now target-size-aware too (not just
        // DCT/JPX), so its cache key must vary with target size the same
        // way — otherwise a bitmap decoded small for a thumbnail draw would
        // be wrongly reused for a later full-resolution draw of the same
        // XObject. ImageMask stencils included: a reduced stencil is averaged
        // at decode too (TryCreateReducedImageMaskBitmap, #2228). The DCT/JPX
        // branch keeps using the budget-capped EstimateImageDecodeSize
        // (matches DecodeImageBitmap's routing exactly); the raw-sample branch
        // uses the uncapped EstimateDeviceTargetSize, matching what
        // CreateBitmapFromRawData actually asks RawSampleImageDecoder to decode.
        var (targetWidth, targetHeight) = usesSoftMaskBudgetCappedEstimate && !isImageMask
            ? EstimateImageDecodeSize(width, height)
            : EstimateDeviceTargetSize(width, height);
        var fillAlpha = isImageMask
            ? (byte)Math.Clamp(CurrentFillAlpha * 255, 0, 255)
            : (byte)0;
        var dctColorTransform = IsTerminalDctFilter(filters)
            ? DctImageDecoder.ResolveColorTransform(
                GetTerminalDctData(imageStream, filters),
                colorSpace,
                GetTerminalDctDecodeParmsColorTransform(imageStream, filters))
            : null;

        return new ImageBitmapCacheKey(
            width,
            height,
            bitsPerComponent,
            colorSpace,
            targetWidth,
            targetHeight,
            isImageMask,
            isImageMask ? CurrentFillColor.Red : (byte)0,
            isImageMask ? CurrentFillColor.Green : (byte)0,
            isImageMask ? CurrentFillColor.Blue : (byte)0,
            fillAlpha,
            dctColorTransform);
    }

    private void DisposeOwnedResources()
    {
        foreach (var typeface in _embeddedTypefaces.Values)
            typeface.Dispose();
        _embeddedTypefaces.Clear();
        _deviceCmyk.Dispose();
    }

    private bool TryDrawImageWithSoftMask(
        SKBitmap bitmap,
        Excise.Core.Primitives.PdfStream imageStream,
        int width,
        int height,
        SKPaint imagePaint)
    {
        var maskObj = imageStream.GetOptional("SMask");
        if (maskObj == null)
            return false;

        var resolved = _page.Document.Resolve(maskObj);
        if (resolved is not Excise.Core.Primitives.PdfStream maskStream)
            return false;

        if (string.Equals(maskStream.GetNameOrNull("Subtype"), "Form", StringComparison.Ordinal))
            return false;

        var maskWidth = maskStream.GetInt("Width", 0);
        var maskHeight = maskStream.GetInt("Height", 0);
        if (maskWidth <= 0 || maskHeight <= 0)
            return false;

        if (IsFullyOpaqueSoftMask(maskStream, maskWidth, maskHeight))
        {
            var directDest = new SKRect(0, 0, width, height);
            DrawBitmapShared(bitmap, directDest, imagePaint, imageStream.GetBool("Interpolate"));
            CompositeImageIntoDeviceCmykBackdrop(bitmap, width, height, imagePaint);
            return true;
        }

        var (targetWidth, targetHeight) = EstimateImageSoftMaskTargetSize(
            _canvas.TotalMatrix,
            width,
            height,
            bitmap.Width,
            bitmap.Height,
            maskWidth,
            maskHeight);
        var maskData = GetSoftMaskData(maskObj, maskStream, maskWidth, maskHeight, targetWidth, targetHeight);
        if (maskData == null || maskData.Data.Length == 0)
            return false;

        var maskedBitmap = AcquireSoftMaskedImageBitmap(
            bitmap, maskData, ResolveSoftMaskMatte(imageStream, maskStream), out var ownsMaskedBitmap);
        if (maskedBitmap == null)
            return false;

        using var ownedMaskedBitmap = ownsMaskedBitmap ? maskedBitmap : null;

        var dest = new SKRect(0, 0, width, height);
        if ((maskedBitmap.Width != bitmap.Width || maskedBitmap.Height != bitmap.Height) &&
            TryDrawSoftMaskedImageInDeviceSpace(maskedBitmap, dest, imagePaint, imageStream.GetBool("Interpolate")))
        {
            CompositeImageIntoDeviceCmykBackdrop(maskedBitmap, width, height, imagePaint);
            return true;
        }

        DrawBitmapShared(maskedBitmap, dest, imagePaint, imageStream.GetBool("Interpolate"));
        CompositeImageIntoDeviceCmykBackdrop(maskedBitmap, width, height, imagePaint);
        return true;
    }

    internal static (int Width, int Height) EstimateImageSoftMaskTargetSize(
        SKMatrix canvasMatrix,
        int imageWidth,
        int imageHeight,
        int decodedImageWidth,
        int decodedImageHeight,
        int maskWidth,
        int maskHeight)
    {
        // The device length of each image axis, so a rotated or skewed CTM
        // counts. An axis-aligned box drops the skew terms: under a 90°
        // rotation (ScaleX = ScaleY = 0) it measured 0x0, the mask collapsed
        // to one sample and the image drew unmasked (#2197).
        var deviceWidth = imageWidth * Math.Sqrt(
            ((double)canvasMatrix.ScaleX * canvasMatrix.ScaleX) + ((double)canvasMatrix.SkewY * canvasMatrix.SkewY));
        var deviceHeight = imageHeight * Math.Sqrt(
            ((double)canvasMatrix.SkewX * canvasMatrix.SkewX) + ((double)canvasMatrix.ScaleY * canvasMatrix.ScaleY));
        var targetWidth = (int)Math.Clamp(Math.Ceiling(deviceWidth), 1, int.MaxValue);
        var targetHeight = (int)Math.Clamp(Math.Ceiling(deviceHeight), 1, int.MaxValue);
        if (decodedImageWidth == maskWidth && decodedImageHeight == maskHeight)
        {
            // A matching source/mask grid says nothing about the output size (#1821).
            // Keep two samples per device pixel for mask edges, without expanding
            // the decoded grid when rendering at or above its native resolution.
            targetWidth = (int)Math.Min(decodedImageWidth, (long)targetWidth * 2);
            targetHeight = (int)Math.Min(decodedImageHeight, (long)targetHeight * 2);
        }
        return ClampSoftMaskTargetSize(maskWidth, maskHeight, targetWidth, targetHeight);
    }

    private bool TryDrawSoftMaskedImageInDeviceSpace(SKBitmap bitmap, SKRect dest, SKPaint imagePaint, bool interpolate)
    {
        var matrix = _canvas.TotalMatrix;
        const float epsilon = 0.001f;
        if (Math.Abs(matrix.SkewX) > epsilon ||
            Math.Abs(matrix.SkewY) > epsilon ||
            Math.Abs(matrix.ScaleX) <= epsilon ||
            Math.Abs(matrix.ScaleY) <= epsilon)
        {
            return false;
        }

        var deviceDest = MapAxisAlignedRect(matrix, dest);
        if (deviceDest.Width <= epsilon || deviceDest.Height <= epsilon)
            return false;

        _canvas.Save();
        try
        {
            _canvas.SetMatrix(SKMatrix.Identity);

            // #2245: the box is axis-aligned, so the sign of the scale terms is the only record of a
            // mirrored placement (a negative d or a). The matrix is the image-pixel-to-device one with
            // the usual top-left origin folded in, so a normal image has ScaleX > 0 and ScaleY > 0;
            // a negative term means the stored rows or columns run the other way. Without this the
            // masked picture drew upside down where the unmasked path drew it right (0011718 p2).
            var flipX = matrix.ScaleX < 0;
            var flipY = matrix.ScaleY < 0;
            if (flipX || flipY)
            {
                _canvas.Translate(deviceDest.MidX, deviceDest.MidY);
                _canvas.Scale(flipX ? -1f : 1f, flipY ? -1f : 1f);
                _canvas.Translate(-deviceDest.MidX, -deviceDest.MidY);
            }

            DrawBitmapShared(bitmap, deviceDest, imagePaint, interpolate);
        }
        finally
        {
            _canvas.Restore();
        }

        return true;
    }

    /// <summary>
    /// #2268: the <c>/Matte</c> colour of an image's soft mask, as RGB, or null when
    /// there is none to apply. ISO 32000-2 §11.6.5.3: with <c>/Matte</c> the image
    /// samples were preblended with that colour, <c>c' = m + α(c − m)</c>, the colour
    /// is in the parent image's colour space, and the mask and image have the same
    /// dimensions. A mask whose grid differs from the image's, or a Matte with the
    /// wrong number of components, is ignored, as mutool does.
    /// </summary>
    private (byte R, byte G, byte B)? ResolveSoftMaskMatte(
        Excise.Core.Primitives.PdfStream imageStream,
        Excise.Core.Primitives.PdfStream maskStream)
    {
        if (maskStream.GetOptional("Matte") is not { } matteObject ||
            _page.Document.Resolve(matteObject) is not Excise.Core.Primitives.PdfArray matte ||
            maskStream.GetInt("Width", 0) != imageStream.GetInt("Width", -1) ||
            maskStream.GetInt("Height", 0) != imageStream.GetInt("Height", -1))
        {
            return null;
        }

        try
        {
            var colorSpaceObject = imageStream.GetOptional("ColorSpace") ?? imageStream.GetOptional("CS");
            var colorSpace = colorSpaceObject != null ? ResolveImageColorSpace(colorSpaceObject) : PdfColorSpace.DeviceRGB;
            if (matte.Count != colorSpace.Components || colorSpace.Type == PdfColorSpaceType.Indexed)
                return null;

            var values = new double[matte.Count];
            for (var i = 0; i < values.Length; i++)
            {
                if (_page.Document.Resolve(matte[i]) is not { } item || !TryGetNumber(item, out var value))
                    return null;
                values[i] = value;
            }

            var (r, g, b) = colorSpace.ToRgb(values);
            return (UnitToByte(r), UnitToByte(g), UnitToByte(b));
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }

        static byte UnitToByte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);

        static bool TryGetNumber(Excise.Core.Primitives.PdfObject item, out double value)
        {
            switch (item)
            {
                case Excise.Core.Primitives.PdfInteger integer:
                    value = integer.Value;
                    return true;
                case Excise.Core.Primitives.PdfReal real:
                    value = real.Value;
                    return true;
                default:
                    value = 0;
                    return false;
            }
        }
    }

    /// <param name="matte">#2268: the soft mask's <c>/Matte</c> colour as RGB. The
    /// image samples were preblended with it (§11.6.5.3), so each pixel is
    /// un-premultiplied, <c>c = m + (c' − m)/α</c>, with α the mask value. This runs
    /// after the image's colour conversion: exact for DeviceRGB and DeviceGray, an
    /// approximation for a non-linear space such as DeviceCMYK.</param>
    internal static SKBitmap? CreateSoftMaskedImageBitmap(
        SKBitmap source, SoftMaskAlpha mask, (byte R, byte G, byte B)? matte = null)
    {
        if (source.Width <= 0 || source.Height <= 0 || mask.Width <= 0 || mask.Height <= 0)
            return null;

        // Compose at the finer of the two grids on each axis. §8.9.5 maps the
        // image and its /SMask onto the unit square independently, at their
        // own resolutions; composing at the mask's grid alone resampled a
        // 64x64 image to the 2x2 grid of its mask (Isartor 6-4-t01-fail-b,
        // #2172). Where the mask grid is at least as fine, this is the mask
        // grid exactly as before (MapTargetToSource(x, n, n) == x).
        var width = Math.Max(mask.Width, source.Width);
        var height = Math.Max(mask.Height, source.Height);
        var result = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        try
        {
            var pixels = SkiaBitmapPixelBuffer.GetWritableSpan(result);
            var sourcePixels = source.GetPixelSpan();
            if (sourcePixels.IsEmpty || pixels.IsEmpty)
            {
                result.Dispose();
                return null;
            }

            var dst = 0;
            var sourceInfo = source.Info;
            var sourceRowBytes = source.RowBytes;
            // #2357: the column maps are the same for every row.
            var sourceColumns = CreateTargetToSourceMap(width, sourceInfo.Width);
            var maskColumns = CreateTargetToSourceMap(width, mask.Width);
            if (matte == null && TryComposeStraightRgbaWithSoftMask(
                    sourceInfo, sourcePixels, sourceRowBytes, sourceColumns, maskColumns, mask, width, height, pixels))
            {
                return result;
            }

            for (int y = 0; y < height; y++)
            {
                var sourceY = MapTargetToSource(y, height, sourceInfo.Height);
                var sourceRow = sourceY * sourceRowBytes;
                var maskRow = MapTargetToSource(y, height, mask.Height) * mask.Width;
                for (int x = 0; x < width; x++)
                {
                    var sourceX = sourceColumns[x];
                    var sourceColor = ReadStraightImagePixel(source, sourceInfo, sourcePixels, sourceRow, sourceX, sourceY);
                    var maskIndex = maskRow + maskColumns[x];
                    var maskAlpha = maskIndex < mask.Data.Length ? mask.Data[maskIndex] : (byte)0;
                    var alpha = (byte)((sourceColor.Alpha * maskAlpha + 127) / 255);
                    if (matte is { } m && maskAlpha is > 0 and < 255)
                    {
                        pixels[dst++] = Unmatte(sourceColor.Red, m.R, maskAlpha);
                        pixels[dst++] = Unmatte(sourceColor.Green, m.G, maskAlpha);
                        pixels[dst++] = Unmatte(sourceColor.Blue, m.B, maskAlpha);
                    }
                    else
                    {
                        pixels[dst++] = sourceColor.Red;
                        pixels[dst++] = sourceColor.Green;
                        pixels[dst++] = sourceColor.Blue;
                    }

                    pixels[dst++] = alpha;
                }
            }

            return result;
        }
        catch (Exception __ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(__ex))
        {
            result.Dispose();
            return null;
        }
    }

    /// <summary>
    /// #2357: <see cref="CreateSoftMaskedImageBitmap"/>'s loop for the codec formats that need
    /// no conversion (RGBA or BGRA, opaque or unpremultiplied) and no <c>/Matte</c>: the same
    /// bytes, without a <see cref="SKColor"/> per pixel. Premultiplied sources take the general
    /// loop, which un-premultiplies.
    /// </summary>
    private static bool TryComposeStraightRgbaWithSoftMask(
        SKImageInfo sourceInfo,
        ReadOnlySpan<byte> sourcePixels,
        int sourceRowBytes,
        int[] sourceColumns,
        int[] maskColumns,
        SoftMaskAlpha mask,
        int width,
        int height,
        Span<byte> pixels)
    {
        if (sourceInfo.ColorType is not (SKColorType.Rgba8888 or SKColorType.Bgra8888) ||
            sourceInfo.AlphaType is not (SKAlphaType.Opaque or SKAlphaType.Unpremul))
        {
            return false;
        }

        var redOffset = sourceInfo.ColorType == SKColorType.Rgba8888 ? 0 : 2;
        var blueOffset = 2 - redOffset;
        var opaque = sourceInfo.AlphaType == SKAlphaType.Opaque;
        var maskData = mask.Data;
        var dst = 0;
        for (var y = 0; y < height; y++)
        {
            var sourceRow = MapTargetToSource(y, height, sourceInfo.Height) * sourceRowBytes;
            var maskRow = MapTargetToSource(y, height, mask.Height) * mask.Width;
            for (var x = 0; x < width; x++)
            {
                var offset = sourceRow + (sourceColumns[x] * 4);
                var maskIndex = maskRow + maskColumns[x];
                var maskAlpha = maskIndex < maskData.Length ? maskData[maskIndex] : 0;
                var sourceAlpha = opaque ? 255 : sourcePixels[offset + 3];
                pixels[dst] = sourcePixels[offset + redOffset];
                pixels[dst + 1] = sourcePixels[offset + 1];
                pixels[dst + 2] = sourcePixels[offset + blueOffset];
                pixels[dst + 3] = (byte)(((sourceAlpha * maskAlpha) + 127) / 255);
                dst += 4;
            }
        }

        return true;
    }

    // #2268: c = m + (c' - m) / alpha, rounded and clamped to a byte.
    private static byte Unmatte(byte preblended, byte matte, byte alpha)
        => (byte)Math.Clamp(
            (int)Math.Round(matte + ((preblended - matte) * 255.0 / alpha)),
            0,
            255);

    // Read the common codec formats directly without SKBitmap.Pixels' whole-image
    // managed copy or per-pixel SKImageInfo/colour-space native references (#1821).
    private static SKColor ReadStraightImagePixel(
        SKBitmap bitmap, SKImageInfo info, ReadOnlySpan<byte> pixels, int row, int x, int y)
    {
        if (info.ColorType is not (SKColorType.Rgba8888 or SKColorType.Bgra8888))
            return bitmap.GetPixel(x, y);

        var offset = row + x * 4;
        var redOffset = info.ColorType == SKColorType.Rgba8888 ? 0 : 2;
        var alpha = info.AlphaType == SKAlphaType.Opaque ? (byte)255 : pixels[offset + 3];
        var red = pixels[offset + redOffset];
        var green = pixels[offset + 1];
        var blue = pixels[offset + 2 - redOffset];
        if (info.AlphaType == SKAlphaType.Premul && alpha != 255)
        {
            red = UnpremultiplyChannel(red, alpha);
            green = UnpremultiplyChannel(green, alpha);
            blue = UnpremultiplyChannel(blue, alpha);
        }
        return new SKColor(red, green, blue, alpha);
    }

    private bool TryDrawImageWithExplicitMask(
        SKBitmap bitmap,
        Excise.Core.Primitives.PdfStream imageStream,
        int width,
        int height,
        SKPaint imagePaint)
    {
        var maskObj = imageStream.GetOptional("Mask");
        if (maskObj == null)
            return false;

        var resolved = _page.Document.Resolve(maskObj) ?? maskObj;
        if (resolved is not Excise.Core.Primitives.PdfStream maskStream)
            return false;

        var maskWidth = maskStream.GetInt("Width", 0);
        var maskHeight = maskStream.GetInt("Height", 0);
        if (maskWidth <= 0 || maskHeight <= 0)
            return false;

        // Uncached, so released when the render ends rather than early (#1468).
        _resourceScope.NoteImageSampleRead(maskStream);
        using var maskBitmap = CreateExplicitImageMaskBitmap(maskStream, maskWidth, maskHeight);
        if (maskBitmap == null)
            return false;

        var dest = new SKRect(0, 0, width, height);
        if (_canvas.IsCollecting)
        {
            // Picture and mask as one: the picture's own pixels, each with its mask.
            using var masked = CreateImageBitmapWithAlphaMask(bitmap, maskBitmap);
            DrawBitmapShared(masked ?? throw new PaperDrawingException("a picture with an empty mask"), dest, imagePaint);
            return true;
        }

        using var layerPaint = new SKPaint
        {
            BlendMode = imagePaint.BlendMode,
            Color = imagePaint.Color,
            IsAntialias = imagePaint.IsAntialias
        };

        _canvas.SaveLayer(dest, layerPaint);
        DrawBitmapShared(bitmap, dest, interpolate: imageStream.GetBool("Interpolate"));

        using var maskPaint = new SKPaint
        {
            BlendMode = SKBlendMode.DstIn,
            IsAntialias = _options.AntiAlias
        };
        DrawBitmapShared(maskBitmap, dest, maskPaint, maskStream.GetBool("Interpolate"));
        _canvas.Restore();

        using var maskedForBackdrop = CreateImageBitmapWithAlphaMask(bitmap, maskBitmap);
        CompositeImageIntoDeviceCmykBackdrop(maskedForBackdrop ?? bitmap, width, height, imagePaint);
        return true;
    }

    private static SKBitmap? CreateImageBitmapWithAlphaMask(SKBitmap source, SKBitmap mask)
    {
        if (source.Width <= 0 || source.Height <= 0 || mask.Width <= 0 || mask.Height <= 0)
            return null;

        var pixels = new byte[checked(source.Width * source.Height * 4)];
        var dst = 0;
        for (var y = 0; y < source.Height; y++)
        {
            var maskY = MapTargetToSource(y, source.Height, mask.Height);
            for (var x = 0; x < source.Width; x++)
            {
                var sourceColor = source.GetPixel(x, y);
                var maskX = MapTargetToSource(x, source.Width, mask.Width);
                var maskAlpha = mask.GetPixel(maskX, maskY).Alpha;
                var alpha = (byte)((sourceColor.Alpha * maskAlpha + 127) / 255);
                pixels[dst++] = sourceColor.Red;
                pixels[dst++] = sourceColor.Green;
                pixels[dst++] = sourceColor.Blue;
                pixels[dst++] = alpha;
            }
        }

        return CreateBitmapFromRgbaBytes(source.Width, source.Height, pixels, SKAlphaType.Unpremul);
    }

    private void CompositeImageIntoDeviceCmykBackdrop(SKBitmap image, int imageWidth, int imageHeight, SKPaint imagePaint)
    {
        if (!CanWriteDeviceCmykDirectly ||
            image.Width <= 0 ||
            image.Height <= 0 ||
            imageWidth <= 0 ||
            imageHeight <= 0)
        {
            return;
        }

        var imageBounds = new SKRect(0, 0, imageWidth, imageHeight);
        var matrix = _canvas.TotalMatrix;
        var deviceBounds = MapRect(matrix, imageBounds);
        var clipBounds = _canvas.LocalClipBounds;
        if (clipBounds.Width > 0 && clipBounds.Height > 0)
        {
            var deviceClip = MapRect(matrix, clipBounds);
            deviceBounds.Intersect(deviceClip);
            if (deviceBounds.Width <= 0 || deviceBounds.Height <= 0)
                return;
        }

        var left = Math.Clamp((int)Math.Floor(deviceBounds.Left) - 1, 0, _rootBitmap.Width);
        var top = Math.Clamp((int)Math.Floor(deviceBounds.Top) - 1, 0, _rootBitmap.Height);
        var right = Math.Clamp((int)Math.Ceiling(deviceBounds.Right) + 1, 0, _rootBitmap.Width);
        var bottom = Math.Clamp((int)Math.Ceiling(deviceBounds.Bottom) + 1, 0, _rootBitmap.Height);
        if (right <= left || bottom <= top)
            return;

        if (!TryInvertAffine(matrix, out var inverse))
            return;

        // #2250. The image itself is already in the bitmap (drawn just before
        // this call), so the sync covers only what was there before it plus the
        // image; the composite below then overwrites the image's own pixels.
        SyncPageDeviceCmykBackdropBeforeRead(left, top, right, bottom);

        var paintAlpha = imagePaint.Color.Alpha / 255.0;
        var isNormalBlend = imagePaint.BlendMode == SKBlendMode.SrcOver;
        PdfSeparableBlendMode blend = default;
        if (!isNormalBlend && !TryMapSkiaBlendToPdfBlend(imagePaint.BlendMode, out blend))
            return;

        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                var sourcePoint = MapPoint(inverse, x + 0.5f, y + 0.5f);
                if (sourcePoint.X < imageBounds.Left ||
                    sourcePoint.X >= imageBounds.Right ||
                    sourcePoint.Y < imageBounds.Top ||
                    sourcePoint.Y >= imageBounds.Bottom)
                {
                    continue;
                }

                var sourceX = Math.Clamp(
                    (int)((sourcePoint.X - imageBounds.Left) * image.Width / imageBounds.Width),
                    0,
                    image.Width - 1);
                var sourceY = Math.Clamp(
                    (int)((sourcePoint.Y - imageBounds.Top) * image.Height / imageBounds.Height),
                    0,
                    image.Height - 1);
                var pixel = image.GetPixel(sourceX, sourceY);
                var alpha = (pixel.Alpha / 255.0) * paintAlpha;
                if (alpha <= 0)
                    continue;

                var source = RgbToDeviceCmyk(
                    pixel.Red / 255.0,
                    pixel.Green / 255.0,
                    pixel.Blue / 255.0);
                var backdrop = _deviceCmyk.Backdrop!.Get(x, y);
                var blended = isNormalBlend
                    ? source
                    : BlendDeviceCmykWithBackdropAlpha(
                        backdrop,
                        source,
                        blend,
                        _deviceCmyk.Backdrop!.GetAlpha(x, y));
                _deviceCmyk.Backdrop!.CompositeSourceOver(x, y, blended, alpha);
            }
        }
    }

    private static bool TryInvertAffine(SKMatrix matrix, out SKMatrix inverse)
    {
        var determinant = (matrix.ScaleX * matrix.ScaleY) - (matrix.SkewX * matrix.SkewY);
        if (Math.Abs(determinant) <= 1e-6f)
        {
            inverse = SKMatrix.Identity;
            return false;
        }

        var invDet = 1f / determinant;
        inverse = new SKMatrix(
            matrix.ScaleY * invDet,
            -matrix.SkewX * invDet,
            ((matrix.SkewX * matrix.TransY) - (matrix.ScaleY * matrix.TransX)) * invDet,
            -matrix.SkewY * invDet,
            matrix.ScaleX * invDet,
            ((matrix.SkewY * matrix.TransX) - (matrix.ScaleX * matrix.TransY)) * invDet,
            0,
            0,
            1);
        return true;
    }

    private SKBitmap? DecodeSoftMaskBitmap(
        Excise.Core.Primitives.PdfObject maskObj,
        Excise.Core.Primitives.PdfStream maskStream,
        int targetWidth,
        int targetHeight,
        SKRect? maskBounds = null,
        Excise.Core.Primitives.PdfDictionary? maskDictionary = null)
    {
        if (string.Equals(maskStream.GetNameOrNull("Subtype"), "Form", StringComparison.Ordinal))
            return maskBounds.HasValue
                ? RenderFormSoftMaskBitmap(
                    maskStream, targetWidth, targetHeight, maskBounds.Value, maskDictionary)
                : null;

        var width = maskStream.GetInt("Width", 0);
        var height = maskStream.GetInt("Height", 0);
        if (width <= 0 || height <= 0)
            return null;

        var alpha = GetSoftMaskData(maskObj, maskStream, width, height, targetWidth, targetHeight);
        return alpha != null ? CreateSoftMaskLumaBitmap(alpha) : null;
    }

    /// <summary>
    /// Rasterise a soft mask's <c>/G</c> transparency group into a luminance
    /// bitmap.
    ///
    /// <para><b>§11.6.5.2: the mask group is rendered INDEPENDENTLY of the
    /// caller.</b> The caller's blend mode and constant alpha belong to the
    /// composite of the masked object, not to the production of the mask, so
    /// they are reset here (#1393). Leaving them in place applied them twice
    /// and, for <c>/BM /Multiply</c> against the mask group's black backdrop,
    /// drove the luminosity to zero — the mask erased exactly the content it
    /// was supposed to reveal.</para>
    ///
    /// <para><b>The backdrop is <c>/BC</c>, not always black.</b> Its
    /// components are in the group's own colour space; the default is black in
    /// that space, which is what a luminosity mask wants when nothing is
    /// painted (fully masked out). A <c>/BC</c> of white inverts that meaning,
    /// so ignoring the entry renders a mask as its own photographic
    /// negative.</para>
    /// </summary>
    private SKBitmap? RenderFormSoftMaskBitmap(
        Excise.Core.Primitives.PdfStream maskStream,
        int targetWidth,
        int targetHeight,
        SKRect maskBounds,
        Excise.Core.Primitives.PdfDictionary? maskDictionary = null)
    {
        if (targetWidth <= 0 || targetHeight <= 0 || maskBounds.Width <= 0 || maskBounds.Height <= 0)
            return null;

        (targetWidth, targetHeight) = ClampSoftMaskTargetSize(
            Math.Max(1, targetWidth),
            Math.Max(1, targetHeight),
            targetWidth,
            targetHeight);

        var scaleX = targetWidth / maskBounds.Width;
        var scaleY = targetHeight / maskBounds.Height;
        var matrix = new SKMatrix(
            scaleX,
            0,
            -maskBounds.Left * scaleX,
            0,
            scaleY,
            -maskBounds.Top * scaleY,
            0,
            0,
            1);

        // §11.6.5.1: the mask group is defined in the user space in force when
        // the gs ran, not when the object is painted. `matrix` maps the paint-
        // time user space to the mask bitmap, so prepend paint-time-from-gs-time:
        // bitmap <- local <- device <- gs user space. An image is always painted
        // after a `cm`, so reading the paint-time space drew its mask group in
        // the image's unit square, almost entirely outside the mask (#2172).
        if (CurrentSoftMaskSpace() is { } gsTime &&
            _canvas.TotalMatrix.TryInvert(out var localFromDevice))
        {
            matrix = matrix.PreConcat(localFromDevice).PreConcat(gsTime.DeviceMatrix);
        }

        return RenderFormSoftMaskIntoBitmap(
            maskStream,
            targetWidth,
            targetHeight,
            matrix,
            maskDictionary,
            alphaSubtype: IsAlphaSoftMask(maskDictionary));
    }

    /// <summary>
    /// §11.6.4.3: an image's own <c>/SMask</c>, its <c>/Mask</c> (explicit or
    /// colour key), or a non-zero <c>/SMaskInData</c> overrides the graphics
    /// state's soft mask for that image.
    /// </summary>
    private bool ImageOverridesGraphicsStateSoftMask(Excise.Core.Primitives.PdfStream imageStream)
    {
        if (imageStream.GetOptional("SMask") != null || imageStream.GetOptional("Mask") != null)
            return true;
        return imageStream.GetOptional("SMaskInData") is { } inDataObject &&
               TryGetResolvedNumber(_page.Document.Resolve(inDataObject), out var inData) &&
               inData != 0;
    }

    /// <summary>
    /// True for an <c>/SMask</c> dictionary whose subtype is <c>/Alpha</c>
    /// (§11.6.5.1): the mask value is the group's computed ALPHA, not its
    /// luminosity. Reading luminosity instead turned an opaque
    /// <c>0 0.4 0.6 rg</c> mask shape into a 0.33 mask (#2172).
    /// </summary>
    private static bool IsAlphaSoftMask(Excise.Core.Primitives.PdfDictionary? maskDictionary)
        => maskDictionary != null &&
           string.Equals(maskDictionary.GetNameOrNull("S"), "Alpha", StringComparison.Ordinal);

    /// <summary>
    /// The shared core of soft-mask group rasterisation: render <paramref name="maskStream"/>
    /// through <paramref name="matrix"/> into a <paramref name="width"/>x<paramref name="height"/>
    /// bitmap, in a child context that has NO root bitmap (so no DeviceCMYK
    /// direct-write path can run while a mask is built) and none of the
    /// caller's compositing parameters (§11.6.5.2, #1393).
    ///
    /// <para>A luminosity mask (<paramref name="alphaSubtype"/> false) is
    /// rendered over its opaque <c>/BC</c> backdrop, exactly as before this was
    /// factored out. An alpha mask is rendered over a transparent backdrop so
    /// the group's own alpha survives to be read (#1395's DeviceCMYK group
    /// path; the Skia layer path still treats every mask as luminosity).</para>
    /// </summary>
    private SKBitmap? RenderFormSoftMaskIntoBitmap(
        Excise.Core.Primitives.PdfStream maskStream,
        int width,
        int height,
        SKMatrix matrix,
        Excise.Core.Primitives.PdfDictionary? maskDictionary,
        bool alphaSubtype)
    {
        var bitmap = new SKBitmap(
            width,
            height,
            SKColorType.Rgba8888,
            alphaSubtype ? SKAlphaType.Premul : SKAlphaType.Opaque);
        try
        {
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(alphaSubtype
                ? SKColors.Transparent
                : ResolveSoftMaskBackdropColor(maskStream, maskDictionary));
            canvas.SetMatrix(matrix);

#pragma warning disable CA2000 // #2363: released by child.DisposeOwnedResources() in the finally below
            var child = new RenderContext(canvas, _page, _options, _resourceScope, _cancellationToken);
#pragma warning restore CA2000
            child._resourcesStack.Push(_page.Resources);
            // The mask group is walked content (#2386 step 5): it runs through the render's
            // walker in a nested frame, as any form does, and starts from the text state at
            // the paint on both sides. mutool, pdftocairo and Ghostscript all give the group
            // the text state in force at the gs; pdftocairo and Ghostscript ignore text
            // parameters set between the gs and the paint, mutool applies them (#2432).
            child.RestoreTextParameters(CaptureTextParameters());
            child._walker = _walker;
            // §11.6.5.2: the caller's compositing parameters are not part of producing the
            // mask (#1393); the walker's EnterSoftMaskGroup starts the group without them.

            try
            {
                child.RenderFormXObjectAsGroup(maskStream, WalkedFormEntry.SoftMaskGroup);
            }
            finally
            {
                child._resourcesStack.Clear();
                child.DisposeOwnedResources();
            }

            return bitmap;
        }
        catch (Exception __ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(__ex))
        {
            bitmap.Dispose();
            return null;
        }
    }

    /// <summary>
    /// The initial backdrop a luminosity soft mask's group is composited
    /// against (§11.6.5.2 <c>/BC</c>). Components are in the <c>/G</c> group's
    /// own colour space (<c>/Group /CS</c>); the default when <c>/BC</c> is
    /// absent is black in that space, which for every device space is
    /// <see cref="SKColors.Black"/> — a fully masked-out backdrop, so anything
    /// the group does not paint stays hidden.
    ///
    /// <para>Anything unparseable falls back to black, i.e. to the behaviour
    /// before <c>/BC</c> was read at all. A mask defaulting to "hide" is the
    /// safe direction: it cannot reveal content the document meant to
    /// mask.</para>
    /// </summary>
    private SKColor ResolveSoftMaskBackdropColor(
        Excise.Core.Primitives.PdfStream maskStream,
        Excise.Core.Primitives.PdfDictionary? maskDictionary)
    {
        // §11.6.5.2: "This entry shall be consulted only if the subtype S is
        // Luminosity." An /Alpha mask has no backdrop colour.
        if (maskDictionary == null ||
            !string.Equals(maskDictionary.GetNameOrNull("S"), "Luminosity", StringComparison.Ordinal))
        {
            return SKColors.Black;
        }

        var backdropObj = maskDictionary.GetOptional("BC");
        if (backdropObj == null)
            return SKColors.Black;

        if (_page.Document.Resolve(backdropObj) is not Excise.Core.Primitives.PdfArray components ||
            components.Count == 0)
        {
            return SKColors.Black;
        }

        var values = new double[components.Count];
        for (var i = 0; i < components.Count; i++)
        {
            if (!TryGetResolvedNumber(_page.Document.Resolve(components[i]), out var v))
                return SKColors.Black;
            values[i] = v;
        }

        var groupObj = maskStream.GetOptional("Group");
        var group = groupObj != null
            ? _page.Document.Resolve(groupObj) as Excise.Core.Primitives.PdfDictionary
            : null;
        var colorSpaceObj = group?.GetOptional("CS");

        try
        {
            var colorSpace = colorSpaceObj != null
                ? ResolveImageColorSpace(colorSpaceObj)
                : (values.Length >= 4 ? PdfColorSpace.DeviceCMYK
                    : values.Length >= 3 ? PdfColorSpace.DeviceRGB
                    : PdfColorSpace.DeviceGray);
            var (r, g, b) = colorSpace.ToRgb(values);
            return RgbToColor(r, g, b);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return SKColors.Black;
        }
    }

    private SKBitmap? DecodeJpxImage(Excise.Core.Primitives.PdfStream imageStream, int sourceWidth, int sourceHeight)
    {
        var estimatedTarget = EstimateImageDecodeSize(sourceWidth, sourceHeight);
        var request = CreateJpxRequest(imageStream, sourceWidth, sourceHeight, estimatedTarget.Width, estimatedTarget.Height);
        _resourceScope.WaitForJpxPrefetch(imageStream, _cancellationToken);
        return JpxImageDecoder.Decode(request);
    }

    private JpxImageDecodeRequest CreateJpxRequest(
        Excise.Core.Primitives.PdfStream imageStream, int sourceWidth, int sourceHeight, int targetWidth, int targetHeight)
    {
        var colorSpaceObject = imageStream.GetOptional("ColorSpace");
        var colorSpace = colorSpaceObject != null
            ? ResolveImageColorSpace(colorSpaceObject)
            : PdfColorSpace.DeviceRGB;
        var jpxData = GetTerminalJpxData(imageStream);
        return new JpxImageDecodeRequest(
            jpxData,
            sourceWidth,
            sourceHeight,
            targetWidth,
            targetHeight,
            colorSpace,
            imageStream.GetOptional("SMask") != null,
            MaxExpandedSoftMaskPixels,
            _cancellationToken,
            ColorSpaceFromDictionary: colorSpaceObject != null,
            HeaderColour: colorSpaceObject == null ? GetJpxHeaderColour(imageStream, jpxData) : null,
            DecodeArray: GetImageDecodeArray(imageStream),
            // Without /ColorSpace the component count is known only once the
            // decoder resolves the space, so it gets the whole key and takes
            // two entries per component.
            ColorKeyMask: TryGetColorKeyMask(
                imageStream,
                colorSpaceObject != null
                    ? colorSpace.Components
                    : (imageStream.GetOptional("Mask") as Excise.Core.Primitives.PdfArray)?.Count / 2 ?? 0),
            SMaskInData: imageStream.GetInt("SMaskInData", 0),
            CacheOwner: _options.ReleaseDecodedImageSamples ? null : imageStream,
            CacheLookup: imageStream);
    }

    /// <summary>
    /// #2355: a render that keeps samples (the viewer) starts the codec for every
    /// full-resolution JPX image the page's resources reach, at once, before it
    /// draws anything. The out-of-process codec otherwise ran one image after
    /// another on the render thread (Altona's 13: ~260 ms). Each draw waits for
    /// its own image's run and then finds the output kept (#2348), so the bytes
    /// are the codec's either way.
    /// </summary>
    private void StartJpxPrefetch()
    {
        if (_options.ReleaseDecodedImageSamples)
            return;

        try
        {
            var images = new List<Excise.Core.Primitives.PdfStream>();
            CollectPrefetchableJpxImages(_page.Resources, images,
                new HashSet<object>(ReferenceEqualityComparer.Instance), depth: 0);
            foreach (var image in images)
            {
                var width = image.GetInt("Width", 0);
                var height = image.GetInt("Height", 0);
                _resourceScope.StartJpxPrefetch(image, CreateJpxRequest(image, width, height, width, height));
            }
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            // Prefetch is only a head start; each draw decodes what it needs.
        }
    }

    private const int MaxPrefetchedJpxImages = 64;
    private const int MaxPrefetchFormDepth = 8;

    private void CollectPrefetchableJpxImages(
        Excise.Core.Primitives.PdfDictionary? resources,
        List<Excise.Core.Primitives.PdfStream> images,
        HashSet<object> seen,
        int depth)
    {
        if (resources == null || depth > MaxPrefetchFormDepth || !seen.Add(resources) ||
            resources.GetOptional("XObject") is not { } xobjectsObject ||
            _page.Document.Resolve(xobjectsObject) is not Excise.Core.Primitives.PdfDictionary xobjects)
        {
            return;
        }

        foreach (var key in xobjects.Keys)
        {
            if (images.Count >= MaxPrefetchedJpxImages)
                return;
            if (xobjects.GetOptional(key.Value) is not { } entry ||
                _page.Document.Resolve(entry) is not Excise.Core.Primitives.PdfStream stream ||
                !seen.Add(stream))
            {
                continue;
            }

            switch (stream.GetNameOrNull("Subtype"))
            {
                case "Image":
                    var filters = stream.Filters;
                    var width = stream.GetInt("Width", 0);
                    var height = stream.GetInt("Height", 0);
                    if (filters.Count > 0 && filters[^1] == "JPXDecode" &&
                        !stream.GetBool("ImageMask") &&
                        width > 0 && height > 0 &&
                        (long)width * height <= JpxImageDecoder.FullResolutionMaxPixels)
                    {
                        images.Add(stream);
                    }

                    break;
                case "Form":
                    if (stream.GetOptional("Resources") is { } formResources)
                    {
                        CollectPrefetchableJpxImages(
                            _page.Document.Resolve(formResources) as Excise.Core.Primitives.PdfDictionary,
                            images, seen, depth + 1);
                    }
                    break;
            }
        }
    }

    // #2279: one header reading per image stream, so an ICC profile from a JPX
    // header is parsed once and the conversion tables keyed by its instance are
    // reused, as #1208 does for /ICCBased streams.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<
        Excise.Core.Primitives.PdfStream, JpxHeaderColourBox> JpxHeaderColours = new();

    private sealed record JpxHeaderColourBox(JpxColourInterpretation? Value);

    private JpxColourInterpretation? GetJpxHeaderColour(Excise.Core.Primitives.PdfStream imageStream, byte[] jpxData)
    {
        var document = _page.Document;
        return JpxHeaderColours.GetValue(
            imageStream,
            _ => new JpxHeaderColourBox(JpxHeaderColourSpace.Resolve(JpxDecoder.ReadJp2Header(jpxData), document))).Value;
    }

    private (int Width, int Height) EstimateImageDecodeSize(int sourceWidth, int sourceHeight)
    {
        var (targetWidth, targetHeight) = EstimateDeviceTargetSize(sourceWidth, sourceHeight);
        return ClampImageTargetSize(sourceWidth, sourceHeight, targetWidth, targetHeight);
    }

    /// <summary>
    /// The device-space size (from the current CTM and the render DPI) that
    /// an image occupies, clamped only to the SOURCE grid — never larger
    /// (upscaling must still see full source detail) and never smaller than
    /// 1px. Deliberately NOT run through <see cref="ClampImageTargetSize"/>'s
    /// <see cref="MaxExpandedSoftMaskPixels"/> budget: that cap exists to
    /// bound how far a declared SOFT-MASK size is allowed to expand
    /// (DCT/JPX callers only, #1403 left it as-is there). Applying it here
    /// too made a plain 5100x6600 (~33.7 MP) image at its own native 600
    /// DPI get silently shrunk to fit the 32 Mi-pixel budget and then
    /// upscaled back by Skia's own bitmap draw — i.e. a "no downsampling
    /// requested" render that quietly resampled anyway. #1403's raw-sample
    /// decode path (RawSampleImageDecoder) uses this size directly instead
    /// of <see cref="EstimateImageDecodeSize"/> for exactly that reason.
    /// </summary>
    private (int Width, int Height) EstimateDeviceTargetSize(int sourceWidth, int sourceHeight)
    {
        // A Type 3 glyph's image is a glyph bitmap: small, drawn many times, and blurred by a
        // device-sized decode. Until the CTM came from the walker (#2386 step 6d) the renderer
        // measured it in glyph space, which always asked for the full source grid.
        if (_type3GlyphStack.Count > 0)
            return (sourceWidth, sourceHeight);

        var ctm = CurrentCtm;
        var userWidth = Math.Sqrt((ctm.ScaleX * ctm.ScaleX) + (ctm.SkewY * ctm.SkewY));
        var userHeight = Math.Sqrt((ctm.SkewX * ctm.SkewX) + (ctm.ScaleY * ctm.ScaleY));

        var scale = Math.Max(1, _options.Dpi) / 72.0;
        var deviceWidth = userWidth * scale;
        var deviceHeight = userHeight * scale;

        // The canvas matrix is what actually reaches the device: at decode time it maps the
        // image's unit square to pixels. CurrentTransform alone misses any scale the canvas
        // carries beyond the PDF's own CTM, notably a tiling pattern's matrix, so an image
        // inside a pattern was estimated ~2x too small. That never showed while every JPEG
        // fell back to a full-size decode; once the decode really reduces (#1821) it blurs.
        // Take the larger of the two per axis: an image can only get sharper than before.
        var canvas = _canvas.TotalMatrix;
        deviceWidth = Math.Max(deviceWidth, Math.Sqrt((canvas.ScaleX * canvas.ScaleX) + (canvas.SkewY * canvas.SkewY)));
        deviceHeight = Math.Max(deviceHeight, Math.Sqrt((canvas.SkewX * canvas.SkewX) + (canvas.ScaleY * canvas.ScaleY)));

        // #2529: the whole pixels the draw will cover, when the canvas maps the image as large
        // as the page does (a recorded pattern cell's canvas does not).
        if (TrySnapToDevicePixels(canvas, new SKRect(0, 0, 1, 1), out _, out var snappedWidth, out var snappedHeight) &&
            snappedWidth >= deviceWidth - 0.01 && snappedHeight >= deviceHeight - 0.01)
        {
            deviceWidth = snappedWidth;
            deviceHeight = snappedHeight;
        }

        var targetWidth = deviceWidth > 0
            ? Math.Clamp((int)Math.Round(deviceWidth), 1, sourceWidth)
            : sourceWidth;
        var targetHeight = deviceHeight > 0
            ? Math.Clamp((int)Math.Round(deviceHeight), 1, sourceHeight)
            : sourceHeight;

        return (targetWidth, targetHeight);
    }

    private static (int Width, int Height) ClampImageTargetSize(
        int sourceWidth,
        int sourceHeight,
        int targetWidth,
        int targetHeight)
        => ClampBudgetedImageTargetSize(sourceWidth, sourceHeight, targetWidth, targetHeight);

    private bool ApplySoftMask(SKBitmap bitmap, Excise.Core.Primitives.PdfStream imageStream)
    {
        var maskObj = imageStream.GetOptional("SMask");
        if (maskObj == null)
            return false;

        var resolved = _page.Document.Resolve(maskObj);
        if (resolved is not Excise.Core.Primitives.PdfStream maskStream)
            return false;

        var maskWidth = maskStream.GetInt("Width", 0);
        var maskHeight = maskStream.GetInt("Height", 0);
        if (maskWidth <= 0 || maskHeight <= 0)
            return false;

        var targetWidth = Math.Max(1, bitmap.Width);
        var targetHeight = Math.Max(1, bitmap.Height);
        var maskData = GetSoftMaskData(maskObj, maskStream, maskWidth, maskHeight, targetWidth, targetHeight);
        if (maskData == null || maskData.Data.Length == 0)
            return false;

        for (int y = 0; y < bitmap.Height; y++)
        {
            var maskY = Math.Clamp((int)((long)y * maskData.Height / bitmap.Height), 0, maskData.Height - 1);
            for (int x = 0; x < bitmap.Width; x++)
            {
                var maskX = Math.Clamp((int)((long)x * maskData.Width / bitmap.Width), 0, maskData.Width - 1);
                var alphaIndex = maskY * maskData.Width + maskX;
                if (alphaIndex >= maskData.Data.Length)
                    continue;

                var color = bitmap.GetPixel(x, y);
                bitmap.SetPixel(x, y, color.WithAlpha(maskData.Data[alphaIndex]));
            }
        }

        return true;
    }

    private SoftMaskAlpha? GetSoftMaskData(
        Excise.Core.Primitives.PdfObject maskObj,
        Excise.Core.Primitives.PdfStream maskStream,
        int maskWidth,
        int maskHeight,
        int targetWidth,
        int targetHeight)
    {
        if (_resourceScope.TryGetSoftMask(
                maskObj,
                maskStream,
                targetWidth,
                targetHeight,
                out var maskData))
        {
            return maskData;
        }

        _resourceScope.NoteImageSampleRead(maskStream);
        try
        {
            maskData = DecodeSoftMaskData(maskStream, maskWidth, maskHeight, targetWidth, targetHeight);
        }
        catch (Excise.Core.Parsing.PdfParseException ex) when (ex.IsResourceGuard)
        {
            // #2104: treated like any other undecodable mask, but reported.
            AddDiagnostic($"recovered malformation: {ex.Message} — soft mask not applied (#2104)");
            maskData = null;
        }

        _resourceScope.CacheSoftMask(maskObj, maskStream, targetWidth, targetHeight, maskData);
        _resourceScope.ReleaseImageSamplesEarly(maskStream);
        return maskData;
    }

    private static bool IsFullyOpaqueSoftMask(Excise.Core.Primitives.PdfStream maskStream, int width, int height)
    {
        if (width <= 0 ||
            height <= 0 ||
            maskStream.GetInt("BitsPerComponent", 8) != 8 ||
            DecodeSoftMaskSample(maskStream, 255, 8) != 255)
        {
            return false;
        }

        var filters = maskStream.Filters;
        if (filters.Count != 1 ||
            filters[0] is not ("RunLengthDecode" or "RL"))
        {
            return false;
        }

        return RunLengthDecodesToRepeatedByte(maskStream.EncodedData, (long)width * height, 0xff);
    }

    private static bool RunLengthDecodesToRepeatedByte(byte[] data, long expectedLength, byte expectedValue)
    {
        if (data.Length == 0 || expectedLength <= 0)
            return false;

        var decoded = 0L;
        var i = 0;
        while (i < data.Length)
        {
            var length = data[i++];
            if (length == 128)
                break;

            int count;
            if (length < 128)
            {
                count = length + 1;
                if (i + count > data.Length)
                    return false;

                for (var j = 0; j < count; j++)
                {
                    if (data[i + j] != expectedValue)
                        return false;
                }

                i += count;
            }
            else
            {
                count = 257 - length;
                if (i >= data.Length || data[i++] != expectedValue)
                    return false;
            }

            decoded += count;
            if (decoded > expectedLength)
                return false;
        }

        return decoded == expectedLength;
    }

    private SoftMaskAlpha? DecodeSoftMaskData(
        Excise.Core.Primitives.PdfStream maskStream,
        int width,
        int height,
        int targetWidth,
        int targetHeight)
    {
        (targetWidth, targetHeight) = ClampSoftMaskTargetSize(width, height, targetWidth, targetHeight);

        var filters = maskStream.Filters;
        if (IsTerminalDctFilter(filters))
        {
            using var maskBitmap = EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(
                GetTerminalDctData(maskStream, filters),
                GetDecodeSize(width, height, targetWidth, targetHeight),
                _cancellationToken));
            if (maskBitmap != null)
                return new SoftMaskAlpha(
                    ExtractSoftMaskAlpha(maskBitmap, targetWidth, targetHeight, maskStream),
                    targetWidth,
                    targetHeight);

            return null;
        }

        if (filters.Contains("JPXDecode"))
        {
            // #2287: a JPX soft mask takes the JPX image path (codec, resolution
            // reduction, size guard, sample step) as DeviceGray, the only space a
            // soft mask has (ISO 32000-2 §11.6.5.2); its /Decode is applied below
            // with every other soft mask's.
            using var maskBitmap = JpxImageDecoder.Decode(new JpxImageDecodeRequest(
                GetTerminalJpxData(maskStream),
                width,
                height,
                targetWidth,
                targetHeight,
                PdfColorSpace.DeviceGray,
                HasExternalSoftMask: false,
                MaxExpandedSoftMaskPixels,
                _cancellationToken));
            if (maskBitmap != null)
                return new SoftMaskAlpha(ExtractSoftMaskAlpha(maskBitmap, targetWidth, targetHeight, maskStream), targetWidth, targetHeight);

            return null;
        }

        var bitsPerComponent = maskStream.GetInt("BitsPerComponent", 8);
        if (bitsPerComponent == 8)
        {
            var data = maskStream.DecodedDataOrEmpty;
            if (data.LongLength < (long)width * height)
                return null;

            var alpha = targetWidth < width || targetHeight < height
                ? AverageEightBitSoftMask(
                    data, width, height, targetWidth, targetHeight,
                    CreateSoftMaskDecodeTable(maskStream, bitsPerComponent), _cancellationToken)
                : CreateSoftMaskAlpha<byte>(data, width, height, targetWidth, targetHeight, maskStream);
            return new SoftMaskAlpha(alpha, targetWidth, targetHeight);
        }

        if (bitsPerComponent == 1)
        {
            var data = maskStream.DecodedDataOrEmpty;
            if (data.Length == 0)
                return null;

            var decodeTable = CreateSoftMaskDecodeTable(maskStream, bitsPerComponent);
            if (targetWidth < width || targetHeight < height)
            {
                return new SoftMaskAlpha(
                    AverageOneBitSoftMask(data, width, height, targetWidth, targetHeight, decodeTable, _cancellationToken),
                    targetWidth,
                    targetHeight);
            }

            var columns = CreateTargetToSourceMap(targetWidth, width);
            var alpha = new byte[targetWidth * targetHeight];
            var dst = 0;
            for (int y = 0; y < targetHeight; y++)
            {
                var sourceY = MapTargetToSource(y, targetHeight, height);
                for (int x = 0; x < targetWidth; x++)
                {
                    alpha[dst++] = decodeTable[ReadOneBitImageSample(data, width, columns[x], sourceY)];
                }
            }
            return new SoftMaskAlpha(alpha, targetWidth, targetHeight);
        }

        return null;
    }

    private static (int Width, int Height) ClampSoftMaskTargetSize(
        int sourceWidth,
        int sourceHeight,
        int targetWidth,
        int targetHeight)
        => ClampBudgetedImageTargetSize(sourceWidth, sourceHeight, targetWidth, targetHeight);

    private static bool IsTerminalDctFilter(IReadOnlyList<string> filters)
        => filters.Count > 0 && IsDctFilter(filters[^1]);

    private static bool IsDctFilter(string filter)
        => string.Equals(filter, "DCTDecode", StringComparison.Ordinal)
           || string.Equals(filter, "DCT", StringComparison.Ordinal);

    private static byte[] GetTerminalDctData(Excise.Core.Primitives.PdfStream stream, IReadOnlyList<string> filters)
        => filters.Count == 1 ? stream.EncodedData : stream.DecodedDataOrEmpty;

    // The JPX codestream a chained image presents to the codec is the bytes
    // AFTER the generalized filters (ASCIIHex/ASCII85/LZW/Flate/RunLength) but
    // BEFORE JPXDecode, which the filter pipeline passes through untouched
    // (JpxFilterDecoder catches the deliberate NotSupportedException and returns
    // its input). For a lone /JPXDecode the raw bytes already ARE the codestream;
    // for a chain like [ASCIIHex LZW JPXDecode] the raw bytes are still
    // outer-encoded and feeding them to the codec decodes to nothing — a blank
    // image (jpx_lzw.pdf). Mirror of GetTerminalDctData; #1196.
    private static byte[] GetTerminalJpxData(Excise.Core.Primitives.PdfStream stream)
        => stream.Filters.Count == 1 ? stream.EncodedData : stream.DecodedDataOrEmpty;

    private int? GetTerminalDctDecodeParmsColorTransform(PdfStream stream, IReadOnlyList<string> filters)
    {
        try
        {
            var parmsObject = stream.GetOptional("DecodeParms") ?? stream.GetOptional("DP");
            if (parmsObject == null || filters.Count == 0)
                return null;

            PdfDictionary? parms = null;
            var resolved = _page.Document.Resolve(parmsObject);
            if (resolved is PdfDictionary dictionary && filters.Count == 1)
            {
                parms = dictionary;
            }
            else if (resolved is PdfArray array)
            {
                var filterIndex = filters.Count - 1;
                if (filterIndex >= 0 && filterIndex < array.Count)
                    parms = _page.Document.Resolve(array[filterIndex]) as PdfDictionary;
            }

            if (parms == null)
                return null;

            var colorTransformObj = parms.GetOptional("ColorTransform");
            if (!TryGetResolvedNumber(colorTransformObj, out var colorTransform))
                return null;

            var value = (int)colorTransform;
            return value is 0 or 1 ? value : null;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }

    private static int ReadOneBitImageSample(byte[] data, int width, int x, int y)
    {
        var rowStrideBits = ((width + 7) / 8) * 8;
        var bitIndex = (long)y * rowStrideBits + x;
        var byteIndex = bitIndex / 8;
        if (byteIndex < 0 || byteIndex >= data.LongLength)
            return 0;

        var bitInByte = 7 - (int)(bitIndex % 8);
        return (data[byteIndex] >> bitInByte) & 1;
    }

    private static int MapTargetToSource(int targetPosition, int targetSize, int sourceSize)
        => Math.Clamp((int)(((targetPosition + 0.5) * sourceSize) / targetSize), 0, sourceSize - 1);

    private static SKSizeI GetDecodeSize(int sourceWidth, int sourceHeight, int targetWidth, int targetHeight)
        => new(
            Math.Clamp(targetWidth, 1, sourceWidth),
            Math.Clamp(targetHeight, 1, sourceHeight));

    private static byte[] ExtractSoftMaskAlpha(SKBitmap maskBitmap, int width, int height, Excise.Core.Primitives.PdfStream maskStream)
    {
        var alpha = new byte[width * height];
        var pixels = maskBitmap.GetPixelSpan();
        if (pixels.IsEmpty)
            return alpha;

        var info = maskBitmap.Info;
        var rowBytes = maskBitmap.RowBytes;
        var decodeTable = CreateSoftMaskDecodeTable(maskStream, bitsPerComponent: 8);
        for (int y = 0; y < height; y++)
        {
            var sourceY = Math.Clamp((int)((long)y * info.Height / height), 0, info.Height - 1);
            var sourceRow = sourceY * rowBytes;
            for (int x = 0; x < width; x++)
            {
                var sourceX = Math.Clamp((int)((long)x * info.Width / width), 0, info.Width - 1);
                var pixel = ReadStraightImagePixel(maskBitmap, info, pixels, sourceRow, sourceX, sourceY);
                var luma = (byte)Math.Clamp(
                    (0.299 * pixel.Red) + (0.587 * pixel.Green) + (0.114 * pixel.Blue),
                    0,
                    255);
                alpha[y * width + x] = decodeTable[luma];
            }
        }

        return alpha;
    }

    private static byte DecodeSoftMaskSample(Excise.Core.Primitives.PdfStream maskStream, int sample, int bitsPerComponent)
    {
        var decode = maskStream.GetOptional("Decode") as Excise.Core.Primitives.PdfArray;
        var d0 = decode?.Count >= 2 ? decode.NumberAt(0, null) : 0.0;
        var d1 = decode?.Count >= 2 ? decode.NumberAt(1, null, 1) : 1.0;
        var maxSample = Math.Pow(2, bitsPerComponent) - 1;
        var decoded = maxSample > 0
            ? d0 + Math.Clamp(sample, 0, maxSample) * ((d1 - d0) / maxSample)
            : d0;
        return (byte)Math.Clamp((int)Math.Round(decoded * 255), 0, 255);
    }

    private static SKBitmap CreateSoftMaskLumaBitmap(SoftMaskAlpha mask)
    {
        var pixels = new byte[checked(mask.Width * mask.Height * 4)];
        var dst = 0;
        for (int i = 0; i < mask.Data.Length; i++)
        {
            var alpha = mask.Data[i];
            pixels[dst++] = alpha;
            pixels[dst++] = alpha;
            pixels[dst++] = alpha;
            pixels[dst++] = 255;
        }

        return CreateBitmapFromRgbaBytes(mask.Width, mask.Height, pixels)
               ?? new SKBitmap(mask.Width, mask.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
    }

    /// <summary>
    /// Name a stream's /Filter chain for diagnostics. Which filter produced a
    /// short buffer is the whole point of the message — "an image failed" is
    /// not actionable, "JBIG2Decode returned 189 of 1036800 bytes" is.
    /// </summary>
    private string DescribeFilters(Excise.Core.Primitives.PdfStream stream)
    {
        var filter = stream.GetOptional("Filter");
        var resolved = filter == null ? null : _page.Document.Resolve(filter);
        return resolved switch
        {
            Excise.Core.Primitives.PdfName n => "/" + n.Value,
            Excise.Core.Primitives.PdfArray a => a.Count == 0
                ? "no filter"
                : string.Join(" -> ", a.Select(x =>
                    _page.Document.Resolve(x) is Excise.Core.Primitives.PdfName fn ? "/" + fn.Value : "?")),
            _ => "no filter",
        };
    }

    /// <summary>F2: see the call site in <see cref="DecodeImageBitmap"/>. Null means "not handled here"; never an error.</summary>
    private SKBitmap? TryDecodeStreamedSubsampled(
        Excise.Core.Primitives.PdfStream stream, int width, int height, int bitsPerComponent, string colorSpace)
    {
        if (width <= 0 || height <= 0 || stream.GetBool("ImageMask"))
            return null;
        if (bitsPerComponent is not (1 or 2 or 4 or 8 or 16))
            return null;

        var (targetWidth, targetHeight) = EstimateDeviceTargetSize(width, height);
        if (targetWidth >= width && targetHeight >= height)
            return null; // no subsampling: the materialised path builds a bitmap of source size anyway

        PdfColorSpace pdfColorSpace;
        try { pdfColorSpace = ResolveSampleColorSpace(stream, colorSpace); }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { return null; }
        var componentsPerPixel = pdfColorSpace.Components;
        if (componentsPerPixel <= 0)
            return null;

        // #2651: Flate expands at most 1,032 to 1, so a stream this short cannot hold the stated
        // samples. The rows are not worth making room for; the materialised path decides what to draw.
        var statedBytes = (Int128)(((long)width * componentsPerPixel * bitsPerComponent + 7) / 8) * height;
        if (statedBytes > 1032L * stream.EncodedData.Length + 65536)
            return null;

        using var source = stream.TryOpenFlateDecodeStream();
        if (source == null)
            return null;

        // Null on any failure, a stream that cannot inflate included: a stream
        // cannot retry another inflate strategy; the materialised path can.
        return RawSampleImageDecoder.DecodeStreamedSubsampled(source, new RawSampleImageDecodeRequest(
            Array.Empty<byte>(), width, height, bitsPerComponent, pdfColorSpace, componentsPerPixel,
            GetImageDecodeArray(stream), TryGetColorKeyMask(stream, componentsPerPixel), _cancellationToken,
            targetWidth, targetHeight));
    }

    /// <summary>
    /// #2651: a large stencil whose data holds under half of the stated samples, the line drawn for
    /// images below (#878). A small one is still drawn: it costs little, and some real files cut a
    /// mask's blank end off.
    /// </summary>
    private static bool IsMostlyMissingStencil(byte[] data, int width, int height)
        => (long)width * height > 16L * 1024 * 1024
           && data.LongLength * 2 < ((long)width + 7) / 8 * height;

    private SKBitmap? CreateBitmapFromRawData(
        byte[] data, int width, int height, int bitsPerComponent, string colorSpace, Excise.Core.Primitives.PdfStream stream,
        SKRectI? bandWindow = null)
    {
        var isImageMask = stream.GetBool("ImageMask");
        PdfColorSpace? pdfColorSpace = null;
        int componentsPerPixel = 3;

        if (bitsPerComponent == 1 && isImageMask)
        {
            if (IsMostlyMissingStencil(data, width, height))
            {
                _options.Diagnostics?.Add(
                    $"Stencil mask decode returned {data.LongLength} bytes, under half of a {width}x{height} mask " +
                    $"({DescribeFilters(stream)}); nothing drawn.");
                return null;
            }

            return TryCreateReducedImageMaskBitmap(data, width, height, stream)
                ?? CreateImageMaskBitmapFromPackedBits(data, width, height, stream);
        }

        if (!isImageMask)
        {
            pdfColorSpace = ResolveSampleColorSpace(stream, colorSpace);
            componentsPerPixel = pdfColorSpace.Components;
        }

        if (componentsPerPixel == 0)
            componentsPerPixel = 3;

        // Refuse to paint a sample buffer that cannot possibly be this image
        // (#878).
        //
        // The per-pixel loop below substitutes 0 for any sample past the end of
        // `data`. In 1-bpc /DeviceGray a sample of 0 is BLACK, so a buffer that
        // stops early does not produce a short image — it produces a full page
        // of fabricated ink, with no error and nothing to look at that says so.
        //
        // Reachable whenever a filter cannot decode and falls back to handing
        // back its RAW ENCODED bytes. pdfium's bug_631912.pdf is the worked
        // example, and the arithmetic is exact:
        //
        //     /JBIG2Decode stream       189 bytes
        //     1152 x 720 at 1 bpc   103,680 bytes required
        //     one row                   144 bytes
        //
        // Those 189 bytes painted row 0 as noise — measured, every stray white
        // pixel sat on y=0 — and the remaining 899 rows came out solid black.
        //
        // Why this matters more here than in a viewer: excise is a redaction
        // tool. A page rendered as a solid black rectangle is indistinguishable
        // from a page that was successfully redacted, so the failure mimics
        // success for the exact operation the tool exists to perform.
        //
        // The threshold is deliberately loose. Genuinely truncated-but-usable
        // images are common and still worth drawing; what is never worth
        // drawing is a buffer supplying a small fraction of the samples, where
        // most of the output would be invented. Half is the line.
        if (!isImageMask && bitsPerComponent > 0)
        {
            long rowBytes = ((long)width * componentsPerPixel * bitsPerComponent + 7) / 8;
            var requiredBytes = (Int128)rowBytes * height;
            if (requiredBytes > 0 && data.LongLength * 2 < requiredBytes)
            {
                // Draw nothing. A missing image is honest; an invented one is not.
                //
                // But SAY SO. Refusing silently trades a visibly-wrong page for
                // an invisibly-incomplete one, and #874's body named that trap
                // before this guard existed: check the fill-black path first
                // "because the output is indistinguishable from an image that
                // really is black — the failure is invisible". This guard fixed
                // the fabrication and would otherwise inherit the invisibility.
                //
                // The shortfall is the actual diagnostic signal: a decoder that
                // returns 189 of 1,036,800 bytes is a DECODER bug, and without
                // this line nothing anywhere in excise reports it. bug_631912's
                // JBIG2 decode is exactly that, and this is how it is seen.
                _options.Diagnostics?.Add(
                    $"Image decode returned {data.LongLength} of {requiredBytes} required bytes " +
                    $"({DescribeFilters(stream)}, {width}x{height}, {bitsPerComponent} bpc); " +
                    "refusing to paint a fabricated image — nothing drawn.");
                return null;
            }
        }

        var colorKeyMask = TryGetColorKeyMask(stream, componentsPerPixel);

        // #1403: decoding every source sample costs the same whether the
        // image ends up covering a 33-megapixel page or a 96x96 thumbnail.
        // EstimateDeviceTargetSize answers "how many device pixels will this
        // image actually occupy", clamped to source size so upscaling is
        // never affected (see RawSampleImageDecodeRequest). Deliberately NOT
        // EstimateImageDecodeSize: that helper also applies the
        // MaxExpandedSoftMaskPixels budget meant for DCT/JPX soft-mask
        // expansion, which would silently downsample a plain image that is
        // merely bigger than 32 Mi pixels even when the DPI calls for full
        // source resolution (see EstimateDeviceTargetSize's doc comment).
        var (targetWidth, targetHeight) = EstimateDeviceTargetSize(width, height);
        var request = new RawSampleImageDecodeRequest(
            data,
            width,
            height,
            bitsPerComponent,
            pdfColorSpace,
            componentsPerPixel,
            GetImageDecodeArray(stream),
            colorKeyMask,
            _cancellationToken,
            targetWidth,
            targetHeight,
            bandWindow);

        // #2354: a draw at about 2:1 or smaller reads a shrunk level of the image, built
        // here and dropped; see TryDecodeThroughKeptLevels for the viewer, which keeps them.
        return RawSampleImageDecoder.DecodeForDraw(request);
    }

    /// <summary>
    /// #2354: a render that keeps samples (the viewer) draws an image at about 2:1 or
    /// smaller from levels it keeps on the stream (<see cref="ImageLevelCache"/>), and
    /// lets the full-size samples go once they exist. Each band and zoom step then
    /// reads a level a quarter the size or less, and the page holds the levels
    /// instead of the samples. False when the draw does not read a level, or anything
    /// about the samples needs the materialised path's handling (a refused decode, a
    /// short array): that path reports it, and draws by the same pixel rule.
    /// </summary>
    private bool TryDecodeThroughKeptLevels(
        Excise.Core.Primitives.PdfStream stream, int width, int height, int bitsPerComponent, string colorSpace,
        SKRectI? bandWindow, out SKBitmap? bitmap)
    {
        bitmap = null;
        if (width <= 0 || height <= 0 || stream.GetBool("ImageMask"))
            return false;

        PdfColorSpace pdfColorSpace;
        try { pdfColorSpace = ResolveSampleColorSpace(stream, colorSpace); }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { return false; }
        var componentsPerPixel = pdfColorSpace.Components;
        if (componentsPerPixel <= 0)
            return false;

        var (estimatedWidth, estimatedHeight) = EstimateDeviceTargetSize(width, height);
        var request = new RawSampleImageDecodeRequest(
            Array.Empty<byte>(), width, height, bitsPerComponent, pdfColorSpace, componentsPerPixel,
            GetImageDecodeArray(stream), TryGetColorKeyMask(stream, componentsPerPixel), _cancellationToken,
            estimatedWidth, estimatedHeight, bandWindow);
        if (!RawSampleImageDecoder.TryGetLevelTarget(request, out var level, out var targetWidth, out var targetHeight)
            || ImageLevelCache.KeyFor(stream, request, colorSpace) is not { } key)
            return false;

        // One build per stream: a band that arrives while another builds waits for
        // its levels instead of inflating the samples the build is about to release.
        var slot = ImageLevelCache.SlotFor(stream);
        ImageLevels? levels;
        lock (slot)
        {
            levels = ImageLevelCache.TryGet(stream, slot, key);
            if (levels == null)
            {
                if (!stream.TryEnsureDecoded())
                    return false;
                byte[] samples;
                try { samples = stream.DecodedData; }
                catch (InvalidOperationException) { return false; }
                levels = RawSampleImageDecoder.BuildLevels(request with { Samples = samples }, level);
                if (levels == null)
                    return false;
                ImageLevelCache.Store(stream, slot, key, samples, levels);
            }
        }

        bitmap = RawSampleImageDecoder.DecodeFromLevels(levels, request, level, targetWidth, targetHeight);

        // Every draw at about 2:1 or smaller now reads the levels. A larger draw
        // inflates the samples again; a reader holding them keeps its array.
        stream.TryReleaseDecoded();
        return true;
    }

    private PdfColorSpace? TryResolveColorantSampleColorSpace(Excise.Core.Primitives.PdfStream stream)
    {
        var colorSpaceObject = stream.GetOptional("ColorSpace");
        if (colorSpaceObject == null)
            return null;

        try
        {
            var colorSpace = ResolveImageColorSpace(colorSpaceObject);
            return DctImageDecoder.NeedsColorantSampleDecode(colorSpace) ? colorSpace : null;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// A decoded grey or RGB JPEG read through its image dictionary, as a Flate
    /// image's samples are; see <see cref="DctImageDecoder.InterpretDecodedSamples"/>.
    /// </summary>
    private SKBitmap InterpretDecodedJpegSamples(
        SKBitmap bitmap,
        Excise.Core.Primitives.PdfStream imageStream,
        PdfColorSpace colorSpace)
        => DctImageDecoder.InterpretDecodedSamples(
            bitmap,
            colorSpace,
            GetImageDecodeArray(imageStream),
            TryGetColorKeyMask(imageStream, colorSpace.Components),
            _cancellationToken);

    private PdfColorSpace ResolveSampleColorSpace(
        Excise.Core.Primitives.PdfStream stream,
        string fallbackColorSpace)
    {
        var colorSpaceObject = stream.GetOptional("ColorSpace");
        return colorSpaceObject != null
            ? ResolveImageColorSpace(colorSpaceObject)
            : PdfColorSpace.FromName(fallbackColorSpace, _page.Document);
    }

    private static SKBitmap? CreateBitmapFromRgbaBytes(
        int width,
        int height,
        byte[] pixels,
        SKAlphaType alphaType = SKAlphaType.Premul)
    {
        var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, alphaType);
        try
        {
            var destination = bitmap.GetPixels();
            if (destination == IntPtr.Zero)
            {
                bitmap.Dispose();
                return null;
            }

            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, destination, pixels.Length);
            return bitmap;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            bitmap.Dispose();
            return null;
        }
    }

    /// <summary>
    /// A stencil mask drawn smaller than its samples, averaged at decode to its
    /// device size (#2228) like every other raw image. Each device pixel's alpha
    /// is the fraction of its footprint that paints, so scanned text keeps its
    /// thin strokes. It also keeps the memory bound: the full-size RGBA bitmap a
    /// 100 Mpx scan would need, and the mip chain Skia would build to reduce it,
    /// are never made. The mask is read as 1-bit DeviceGray whose non-painting
    /// sample is colour-keyed out, then the coverage is filled with the current
    /// colour and alpha. Null when the draw is not a reduction, or when /Decode
    /// makes both or neither sample paint; the full-size path handles those.
    /// </summary>
    private SKBitmap? TryCreateReducedImageMaskBitmap(
        byte[] data,
        int width,
        int height,
        Excise.Core.Primitives.PdfStream stream)
    {
        if (width <= 0 || height <= 0)
            return null;
        var (targetWidth, targetHeight) = EstimateDeviceTargetSize(width, height);
        if (targetWidth >= width && targetHeight >= height)
            return null;
        var paintBits = ResolveImageMaskPaintBits(stream);
        if (paintBits.PaintWhenZero == paintBits.PaintWhenOne)
            return null;
        var clearBit = paintBits.PaintWhenZero ? 1 : 0;

        var coverage = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            data, width, height, 1, PdfColorSpace.DeviceGray, 1, null, [clearBit, clearBit],
            _cancellationToken, targetWidth, targetHeight));
        if (coverage == null)
            return null;

        // Premultiplied fill colour scaled by each pixel's coverage alpha.
        var fill = CurrentFillColor;
        var fillAlpha = Math.Clamp(CurrentFillAlpha, 0, 1);
        var pixels = SkiaBitmapPixelBuffer.GetWritableSpan(coverage);
        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            var a = pixels[i + 3] * fillAlpha;
            pixels[i] = (byte)Math.Round(fill.Red * a / 255.0);
            pixels[i + 1] = (byte)Math.Round(fill.Green * a / 255.0);
            pixels[i + 2] = (byte)Math.Round(fill.Blue * a / 255.0);
            pixels[i + 3] = (byte)Math.Round(a);
        }

        coverage.NotifyPixelsChanged();
        return coverage;
    }

    private SKBitmap? CreateImageMaskBitmapFromPackedBits(
        byte[] data,
        int width,
        int height,
        Excise.Core.Primitives.PdfStream stream)
    {
        if (width <= 0 || height <= 0)
            return null;

        var pixels = new byte[width * height * 4];
        var fillAlpha = (byte)Math.Clamp(CurrentFillAlpha * 255, 0, 255);
        var paintBits = ResolveImageMaskPaintBits(stream);
        var rowBytes = (width + 7) / 8;
        var dst = 0;

        for (int y = 0; y < height; y++)
        {
            var rowOffset = y * rowBytes;
            for (int x = 0; x < width; x++)
            {
                var byteIndex = rowOffset + (x >> 3);
                var bit = byteIndex < data.Length
                    ? (data[byteIndex] >> (7 - (x & 7))) & 1
                    : 0;
                var paint = paintBits.Paints(bit);

                pixels[dst++] = paint ? CurrentFillColor.Red : (byte)0;
                pixels[dst++] = paint ? CurrentFillColor.Green : (byte)0;
                pixels[dst++] = paint ? CurrentFillColor.Blue : (byte)0;
                pixels[dst++] = paint ? fillAlpha : (byte)0;
            }
        }

        return CreateBitmapFromRgbaBytes(width, height, pixels);
    }

    private SKBitmap? CreateImageMaskStencilBitmap(
        byte[] data,
        int width,
        int height,
        Excise.Core.Primitives.PdfStream stream)
    {
        if (width <= 0 || height <= 0 || IsMostlyMissingStencil(data, width, height))
            return null;

        var pixels = new byte[width * height * 4];
        var paintBits = ResolveImageMaskPaintBits(stream);
        var rowBytes = (width + 7) / 8;
        var dst = 0;

        for (int y = 0; y < height; y++)
        {
            var rowOffset = y * rowBytes;
            for (int x = 0; x < width; x++)
            {
                var byteIndex = rowOffset + (x >> 3);
                var bit = byteIndex < data.Length
                    ? (data[byteIndex] >> (7 - (x & 7))) & 1
                    : 0;
                var paint = paintBits.Paints(bit);
                var alpha = paint ? (byte)Math.Clamp(CurrentFillAlpha * 255, 0, 255) : (byte)0;

                pixels[dst++] = 255;
                pixels[dst++] = 255;
                pixels[dst++] = 255;
                pixels[dst++] = alpha;
            }
        }

        return CreateBitmapFromRgbaBytes(width, height, pixels);
    }

    private static SKBitmap? CreateExplicitImageMaskBitmap(
        Excise.Core.Primitives.PdfStream stream,
        int width,
        int height)
    {
        if (width <= 0 || height <= 0)
            return null;

        var bitsPerComponent = stream.GetInt("BitsPerComponent", 1);
        if (bitsPerComponent != 1)
            return null;

        var data = stream.DecodedDataOrEmpty;
        if (data.Length == 0 || IsMostlyMissingStencil(data, width, height))
            return null;

        var pixels = new byte[width * height * 4];
        var dst = 0;

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                var bit = ReadOneBitImageSample(data, width, x, y);
                // Explicit image /Mask streams use the same decoded stencil
                // convention to decide which source-image pixels remain
                // visible, but the result becomes alpha instead of current
                // fill color.
                var opaque = DecodeImageMaskBit(stream, bit);
                var alpha = opaque ? (byte)255 : (byte)0;

                pixels[dst++] = 255;
                pixels[dst++] = 255;
                pixels[dst++] = 255;
                pixels[dst++] = alpha;
            }
        }

        return CreateBitmapFromRgbaBytes(width, height, pixels);
    }

    /// <summary>
    /// Parse /Mask in its colour-key form: an array of 2 x n integers giving an
    /// inclusive [min max] range per colour component (PDF 32000-1 §8.9.6.4).
    /// Returns null when /Mask is absent or is the stencil (stream) form.
    /// </summary>
    /// <remarks>
    /// The component-count mismatch is handled deliberately rather than by
    /// accident. pdfium's bug_343075986.pdf carries <c>/Mask [0 0 0 0 0 0]</c>
    /// — six entries — against a 1-component /Indexed colour space, where the
    /// spec calls for two. Probing that mismatch is part of what the fixture is
    /// for. We use as many leading pairs as the image actually has components
    /// and ignore the surplus, which masks the intended index (0, "mask out
    /// black" per the fixture's own comment) instead of discarding the mask.
    ///
    /// Too FEW pairs is the dangerous direction and is rejected outright:
    /// silently masking on a subset of components would make unrelated pixels
    /// transparent, and for a redaction tool dropping ink that should be
    /// visible is worse than keeping ink that should not.
    /// </remarks>
    private static int[]? TryGetColorKeyMask(Excise.Core.Primitives.PdfStream stream, int componentsPerPixel)
    {
        if (componentsPerPixel <= 0)
            return null;
        if (stream.GetOptional("Mask") is not Excise.Core.Primitives.PdfArray maskArray)
            return null;
        if (maskArray.Count < componentsPerPixel * 2)
            return null;

        var ranges = new int[componentsPerPixel * 2];
        for (int i = 0; i < ranges.Length; i++)
        {
            try
            {
                ranges[i] = (int)maskArray.GetNumber(i);
            }
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
            {
                return null;   // a non-numeric entry means this is not a usable colour key
            }
        }

        return ranges;
    }

    private static double[]? GetImageDecodeArray(Excise.Core.Primitives.PdfStream stream)
    {
        if (stream.GetOptional("Decode") is not Excise.Core.Primitives.PdfArray decodeArray)
            return null;

        var values = new double[decodeArray.Count];
        for (var i = 0; i < values.Length; i++)
            values[i] = decodeArray.NumberAt(i, null, i % 2);
        return values;
    }

    private static bool DecodeImageMaskBit(Excise.Core.Primitives.PdfStream stream, int bit)
    {
        var decode = stream.GetOptional("Decode") as Excise.Core.Primitives.PdfArray;
        var d0 = decode?.Count >= 2 ? decode.NumberAt(0, null) : 0.0;
        var d1 = decode?.Count >= 2 ? decode.NumberAt(1, null, 1) : 1.0;
        // Image masks are stencils: decoded 0 paints with the current color,
        // decoded 1 is transparent. /Decode [1 0] reverses the source-bit
        // polarity while preserving that decoded-value convention.
        return (bit == 0 ? d0 : d1) < 0.5;
    }

    /// <summary>
    /// Which source bits of a stencil mask paint. ISO 32000-2 §8.9.6.2: the
    /// filters' output samples go through /Decode (default [0 1]) and a decoded
    /// 0 paints. Nothing else takes part: /BlackIs1 (§7.4.6) only chooses which
    /// bit the CCITT FILTER writes for a black run, and CcittFaxFilterDecoder has
    /// already applied it, so reading it again here inverted every
    /// /BlackIs1 true mask without a /Decode (#2240). JBIG2Decode output is
    /// already 0 = black at the filter boundary (Jbig2Decoder), so it needs no
    /// case either. mutool, Ghostscript and pdftocairo agree on all nine
    /// /BlackIs1 x /Decode combinations (ImageMaskPolarityTests).
    /// </summary>
    private static ImageMaskPaintBits ResolveImageMaskPaintBits(Excise.Core.Primitives.PdfStream stream)
        => new(DecodeImageMaskBit(stream, 0), DecodeImageMaskBit(stream, 1));

    private readonly record struct ImageMaskPaintBits(bool PaintWhenZero, bool PaintWhenOne)
    {
        public bool Paints(int bit) => bit == 0 ? PaintWhenZero : PaintWhenOne;
    }

    private PdfColorSpace ResolveImageColorSpace(Excise.Core.Primitives.PdfObject colorSpaceObject)
    {
        if (colorSpaceObject is Excise.Core.Primitives.PdfName name)
            return ResolveColorSpace(name.Value) ?? PdfColorSpace.Parse(colorSpaceObject, _page.Document);

        return PdfColorSpace.Parse(colorSpaceObject, _page.Document);
    }

    private string ResolveImageColorSpaceFamilyName(Excise.Core.Primitives.PdfStream stream)
    {
        var colorSpaceObject = stream.GetOptional("ColorSpace") ?? stream.GetOptional("CS");
        if (colorSpaceObject == null)
            return "DeviceRGB";

        try
        {
            var colorSpace = ResolveImageColorSpace(colorSpaceObject);
            return colorSpace.Type switch
            {
                PdfColorSpaceType.DeviceGray or PdfColorSpaceType.CalGray => "DeviceGray",
                PdfColorSpaceType.DeviceCMYK => "DeviceCMYK",
                PdfColorSpaceType.DeviceRGB or PdfColorSpaceType.CalRGB or PdfColorSpaceType.Lab => "DeviceRGB",
                PdfColorSpaceType.ICCBased when colorSpace.Components == 4 => "DeviceCMYK",
                PdfColorSpaceType.ICCBased when colorSpace.Components == 1 => "DeviceGray",
                PdfColorSpaceType.ICCBased => "DeviceRGB",
                _ => colorSpaceObject is Excise.Core.Primitives.PdfName name ? name.Value : "DeviceRGB"
            };
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return colorSpaceObject is Excise.Core.Primitives.PdfName name ? name.Value : "DeviceRGB";
        }
    }

}
