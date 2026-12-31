using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Primitives;
using Excise.Rendering.Canvas;
using Excise.Rendering.Images.Decoding;
using Excise.Rendering.Resources;
using SkiaSharp;
using static Excise.Rendering.Images.DeviceMapping;
using static Excise.Rendering.Images.ImageDictionary;
using static Excise.Rendering.Images.ImageSizes;

namespace Excise.Rendering.Images;

/// <summary>
/// Draws pictures onto the canvas: where their pixels land, how they are sampled, and their own masks.
/// The renderer decides whether a picture is drawn, and under which soft mask and blend mode.
/// </summary>
internal sealed class ImagePainter
{
    private readonly PageCanvas _canvas;
    private readonly PdfDocument _document;
    private readonly RenderOptions _options;
    private readonly RenderResourceScope _resourceScope;
    private readonly ImageColorSpaces _colorSpaces;
    private readonly ImageDecoder _decoder;
    private readonly SoftMaskDecoder _softMasks;
    private readonly SoftMaskReuse _softMaskReuse;
    private readonly IDeviceCmykImageTarget _cmyk;

    internal ImagePainter(
        PageCanvas canvas, PdfDocument document, RenderOptions options, RenderResourceScope resourceScope,
        ImageColorSpaces colorSpaces, ImageDecoder decoder, SoftMaskDecoder softMasks, SoftMaskReuse softMaskReuse,
        IDeviceCmykImageTarget cmyk)
    {
        _canvas = canvas;
        _document = document;
        _options = options;
        _resourceScope = resourceScope;
        _colorSpaces = colorSpaces;
        _decoder = decoder;
        _softMasks = softMasks;
        _softMaskReuse = softMaskReuse;
        _cmyk = cmyk;
    }

    /// <summary>The picture's pixels for a draw at the canvas's present matrix, or null when it has none.</summary>
    internal SKBitmap? Decode(PdfImage image, ImagePaintState state)
    {
        var (stream, width, height) = (image.Stream, image.Width, image.Height);
        var (deviceWidth, deviceHeight) = state.NeedsEverySample
            ? (width, height)
            : EstimateDeviceTargetSize(width, height, state);
        SKRectI? window = null;
        if (MayDecodeOnlyBandPixels(stream, state))
        {
            var size = ImageDecoder.DecodeSize(stream, width, height, deviceWidth, deviceHeight);
            window = BandDecodeWindow(size.Width, size.Height);
        }

        return _decoder.GetOrDecode(
            image, new ImageDecodeTarget(deviceWidth, deviceHeight, window, state.FillColor, state.FillAlpha));
    }

    /// <summary>Draws the picture into the unit square, with its own mask if it has one.</summary>
    internal void Draw(SKBitmap bitmap, PdfImage image, SKPaint paint)
    {
        var (imageStream, width, height) = (image.Stream, image.Width, image.Height);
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
                using var masked = TryCopyWithSoftMask(bitmap, imageStream);
                var bitmapToDraw = masked ?? bitmap;
                DrawBitmapShared(bitmapToDraw, new SKRect(0, 0, width, height), paint, imageStream.ResolveBool(_document, "Interpolate"));
                _cmyk.CompositeImage(bitmapToDraw, width, height, paint);
            }
        }
        finally
        {
            _canvas.Restore();
        }
    }

    // A copy even when the mask can't be used: the copy is what was always drawn then.
    private SKBitmap? TryCopyWithSoftMask(SKBitmap bitmap, PdfStream imageStream)
    {
        if (imageStream.GetOptional("SMask") is not { } maskObj)
            return null;

        var copy = bitmap.Copy(SKColorType.Rgba8888);
        if (copy != null && _document.Resolve(maskObj) is PdfStream maskStream)
        {
            var maskWidth = maskStream.ResolveInt(_document, "Width", 0);
            var maskHeight = maskStream.ResolveInt(_document, "Height", 0);
            if (maskWidth > 0 && maskHeight > 0 &&
                _softMasks.GetSoftMaskData(
                    maskObj, maskStream, maskWidth, maskHeight,
                    Math.Max(1, copy.Width), Math.Max(1, copy.Height)) is { Data.Length: > 0 } mask)
            {
                SoftMaskedImage.ApplySoftMask(copy, mask);
            }
        }

        return copy;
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
    internal static SKImage ShareAsImage(SKBitmap bitmap)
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
    internal void DrawBitmapShared(SKBitmap bitmap, SKRect dest, SKPaint? paint = null, bool interpolate = false)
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
    /// (<see cref="IDeviceCmykImageTarget.CompositeImage"/>) uses the unsnapped matrix.
    /// </summary>
    private bool TrySnapToDevicePixels(SKMatrix matrix, SKRect dest, out SKMatrix snapped, out int width, out int height)
    {
        snapped = matrix;
        width = height = 0;
        var upright = matrix.SkewX == 0 && matrix.SkewY == 0;
        var quarterTurn = matrix.ScaleX == 0 && matrix.ScaleY == 0;
        if ((!upright && !quarterTurn) || _cmyk.WritesDirectly)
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

    /// <summary>
    /// Paints a stencil with a pattern: <paramref name="fillPattern"/> fills a path with it, at the current
    /// alpha. The result is one object, which meets the page once, with <paramref name="blendMode"/>.
    /// </summary>
    internal bool TryDrawImageMaskWithPattern(
        PdfStream imageStream,
        int width,
        int height,
        SKBlendMode blendMode,
        Func<SKPath, bool> fillPattern)
    {
        SKBitmap? stencil = null;
        try
        {
            stencil = StencilMask.CreateImageMaskStencilBitmap(
                imageStream.DecodedDataOrEmpty, width, height, _document, imageStream);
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

                using var layer = new SKPaint { BlendMode = blendMode };
                _canvas.SaveLayer(layer);
                try
                {
                    if (!fillPattern(clipPath))
                        return false;

                    using var maskPaint = new SKPaint
                    {
                        BlendMode = SKBlendMode.DstIn,
                        IsAntialias = _options.AntiAlias
                    };
                    DrawImageMaskStencil(stencil, dest, imageStream.ResolveBool(_document, "Interpolate"), maskPaint);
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
        catch (Exception __ex) when (ExceptionPolicy.IsRecoverable(__ex))
        {
            return false;
        }
        finally
        {
            stencil?.Dispose();
        }
    }

    private void DrawImageMaskStencil(SKBitmap stencil, SKRect dest, bool interpolate, SKPaint maskPaint)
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
        var sampling = ImageSampling(_canvas.TotalMatrix, stencil.Width, stencil.Height, dest, interpolate);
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

        coverage = StencilMask.CreateDeviceSpaceAreaResampledStencil(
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

    /// <summary>
    /// True when this is a band render (<see cref="RenderOptions.DrawsPartOfPage"/>) and
    /// the image's unit square, mapped to device space and padded for
    /// antialiasing and filtering, lies wholly outside the canvas's device clip.
    /// Nothing the image draws can then reach the canvas, so skipping it is
    /// pixel-identical, and it saves decoding and reducing the whole image at
    /// the band's dpi: the viewer draws a zoomed page as several bands, and each
    /// paid for every image on the page (see issue #2343).
    /// Full-page renders are left alone, so what they report about an image
    /// they cannot decode is unchanged.
    /// </summary>
    internal bool ImageMissesBandClip()
    {
        if (!_options.DrawsPartOfPage)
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
    /// How far a band's pixels sit from the whole page's, within half a pixel: the viewer's bands
    /// start between pixels at most zooms. Images snap to the page's pixels (#2529), so every
    /// band gives an image the same size.
    /// </summary>
    internal SKPoint PageGridPhase { get; set; }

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
    internal bool MayDecodeOnlyBandPixels(PdfStream imageStream, ImagePaintState state)
        => _options.DrawsPartOfPage
            && (!IsTerminalDctFilter(imageStream.Filters) || _colorSpaces.TryResolveColorants(imageStream) != null)
            && !imageStream.Filters.Contains("JPXDecode")
            && state.GoesStraightToPage
            && !imageStream.ResolveBool(_document, "ImageMask")
            && !ImageOverridesGraphicsStateSoftMask(imageStream, _document);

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

    private bool TryDrawImageWithSoftMask(
        SKBitmap bitmap,
        PdfStream imageStream,
        int width,
        int height,
        SKPaint imagePaint)
    {
        var maskObj = imageStream.GetOptional("SMask");
        if (maskObj == null)
            return false;

        var resolved = _document.Resolve(maskObj);
        if (resolved is not PdfStream maskStream)
            return false;

        if (string.Equals(maskStream.ResolveName(_document, "Subtype"), "Form", StringComparison.Ordinal))
            return false;

        var maskWidth = maskStream.ResolveInt(_document, "Width", 0);
        var maskHeight = maskStream.ResolveInt(_document, "Height", 0);
        if (maskWidth <= 0 || maskHeight <= 0)
            return false;

        if (SoftMaskSamples.IsFullyOpaqueSoftMask(_document, maskStream, maskWidth, maskHeight))
        {
            var directDest = new SKRect(0, 0, width, height);
            DrawBitmapShared(bitmap, directDest, imagePaint, imageStream.ResolveBool(_document, "Interpolate"));
            _cmyk.CompositeImage(bitmap, width, height, imagePaint);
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
        var maskData = _softMasks.GetSoftMaskData(maskObj, maskStream, maskWidth, maskHeight, targetWidth, targetHeight);
        if (maskData == null || maskData.Data.Length == 0)
            return false;

        var maskedBitmap = _softMaskReuse.AcquireSoftMaskedImageBitmap(
            bitmap, maskData, _colorSpaces.ResolveMatte(imageStream, maskStream), out var ownsMaskedBitmap);
        if (maskedBitmap == null)
            return false;

        using var ownedMaskedBitmap = ownsMaskedBitmap ? maskedBitmap : null;

        var dest = new SKRect(0, 0, width, height);
        if ((maskedBitmap.Width != bitmap.Width || maskedBitmap.Height != bitmap.Height) &&
            TryDrawSoftMaskedImageInDeviceSpace(maskedBitmap, dest, imagePaint, imageStream.ResolveBool(_document, "Interpolate")))
        {
            _cmyk.CompositeImage(maskedBitmap, width, height, imagePaint);
            return true;
        }

        DrawBitmapShared(maskedBitmap, dest, imagePaint, imageStream.ResolveBool(_document, "Interpolate"));
        _cmyk.CompositeImage(maskedBitmap, width, height, imagePaint);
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
        return ClampBudgetedImageTargetSize(maskWidth, maskHeight, targetWidth, targetHeight);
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

    private bool TryDrawImageWithExplicitMask(
        SKBitmap bitmap,
        PdfStream imageStream,
        int width,
        int height,
        SKPaint imagePaint)
    {
        var maskObj = imageStream.GetOptional("Mask");
        if (maskObj == null)
            return false;

        var resolved = _document.Resolve(maskObj) ?? maskObj;
        if (resolved is not PdfStream maskStream)
            return false;

        var maskWidth = maskStream.ResolveInt(_document, "Width", 0);
        var maskHeight = maskStream.ResolveInt(_document, "Height", 0);
        if (maskWidth <= 0 || maskHeight <= 0)
            return false;

        // Uncached, so released when the render ends rather than early (#1468).
        _resourceScope.NoteImageSampleRead(maskStream);
        using var maskBitmap = StencilMask.CreateExplicitImageMaskBitmap(_document, maskStream, maskWidth, maskHeight);
        if (maskBitmap == null)
            return false;

        var dest = new SKRect(0, 0, width, height);
        if (_canvas.IsCollecting)
        {
            // Picture and mask as one: the picture's own pixels, each with its mask.
            using var masked = SoftMaskedImage.CreateImageBitmapWithAlphaMask(bitmap, maskBitmap);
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
        DrawBitmapShared(bitmap, dest, interpolate: imageStream.ResolveBool(_document, "Interpolate"));

        using var maskPaint = new SKPaint
        {
            BlendMode = SKBlendMode.DstIn,
            IsAntialias = _options.AntiAlias
        };
        DrawBitmapShared(maskBitmap, dest, maskPaint, maskStream.ResolveBool(_document, "Interpolate"));
        _canvas.Restore();

        using var maskedForBackdrop = SoftMaskedImage.CreateImageBitmapWithAlphaMask(bitmap, maskBitmap);
        _cmyk.CompositeImage(maskedForBackdrop ?? bitmap, width, height, imagePaint);
        return true;
    }

    /// <summary>
    /// The device-space size (from the current CTM and the render DPI) that
    /// an image occupies, clamped only to the SOURCE grid — never larger
    /// (upscaling must still see full source detail) and never smaller than
    /// 1px. Deliberately NOT run through <see cref="ImageSizes.ClampBudgetedImageTargetSize"/>'s
    /// <see cref="ImageSizes.MaxExpandedSoftMaskPixels"/> budget: that cap exists to
    /// bound how far a declared SOFT-MASK size is allowed to expand
    /// (DCT/JPX callers only, #1403 left it as-is there). Applying it here
    /// too made a plain 5100x6600 (~33.7 MP) image at its own native 600
    /// DPI get silently shrunk to fit the 32 Mi-pixel budget and then
    /// upscaled back by Skia's own bitmap draw — i.e. a "no downsampling
    /// requested" render that quietly resampled anyway. #1403's raw-sample
    /// decode path (RawSampleImageDecoder) uses this size directly instead
    /// of <see cref="ImageDecoder.DecodeSize"/> for exactly that reason.
    /// </summary>
    private (int Width, int Height) EstimateDeviceTargetSize(
        int sourceWidth, int sourceHeight, ImagePaintState state)
    {
        // A Type 3 glyph's image is a glyph bitmap: small, drawn many times, and blurred by a
        // device-sized decode. Until the CTM came from the walker (#2386 step 6d) the renderer
        // measured it in glyph space, which always asked for the full source grid.
        if (state.InType3Glyph)
            return (sourceWidth, sourceHeight);

        var ctm = state.Ctm;
        var userWidth = Math.Sqrt((ctm.ScaleX * ctm.ScaleX) + (ctm.SkewY * ctm.SkewY));
        var userHeight = Math.Sqrt((ctm.SkewX * ctm.SkewX) + (ctm.ScaleY * ctm.ScaleY));

        var scale = _options.PixelsPerUnit;
        var deviceWidth = userWidth * scale;
        var deviceHeight = userHeight * scale;

        // The canvas matrix is what actually reaches the device: at decode time it maps the
        // image's unit square to pixels. The CTM alone misses any scale the canvas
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
}
