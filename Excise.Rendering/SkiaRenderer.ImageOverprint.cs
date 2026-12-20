using Excise.Core.Primitives;
using Excise.Rendering.Transparency;
using SkiaSharp;

namespace Excise.Rendering;

/// <summary>
/// Overprint for images in a Separation or DeviceN space that names only process
/// colorants, inside a <c>/CS /DeviceCMYK</c> transparency group (#2226), and on a
/// page that is itself a DeviceCMYK group (#2253).
///
/// <para>ISO 32000-2 §8.6.7: with nonstroking overprint on, painting in a
/// Separation or DeviceN space changes only the colorants the space names and
/// leaves the others as they were, whatever /OPM says. A <c>/DeviceN [/Black]</c>
/// image over an orange fill therefore keeps the orange's C, M and Y and only sets
/// K: brown. Drawn through its alternate space it replaced every colorant: grey
/// (Altona one-patch-per-page p9 strip 4).</para>
///
/// <para>Such a group normally renders into a Skia layer, whose pixels cannot be
/// read, so the merge had no backdrop to work against. A group that may paint such
/// an image therefore renders into its own bitmap in a child context
/// (<see cref="TryRenderOverprintGroupIntoChildBitmap"/>), and an image painted
/// directly by that group's content stream merges with that bitmap
/// (<see cref="TryDrawProcessColorantImageWithOverprint"/>).</para>
///
/// <para>On a DeviceCMYK page group the destination already has its colorants:
/// the retained CMYK backdrop (<c>CanWriteDeviceCmykDirectly</c>). There the same
/// merge reads the backdrop instead of inverting RGB, and writes the merged
/// colorants back into it as well as drawing them through the canvas (#2253).
/// Everything else keeps the paths it had.</para>
/// </summary>
internal partial class RenderContext
{
    /// <summary>
    /// True in the child context <see cref="TryRenderOverprintGroupIntoChildBitmap"/>
    /// creates: there <c>_rootBitmap</c> is the group's own bitmap, the one its
    /// content stream paints into.
    /// </summary>
    private bool _imageOverprintReadsRootBitmap;

    /// <summary>
    /// The form-nesting depth at which that group's own content stream runs; an
    /// image painted deeper lands in whatever a nested form opened.
    /// </summary>
    private int _imageOverprintGroupDepth;

    /// <summary>
    /// True when <paramref name="formStream"/> is a <c>/CS /DeviceCMYK</c>,
    /// non-knockout group whose own resources hold an ExtGState that turns
    /// nonstroking overprint on and an image whose colour space names only process
    /// colorants. Only the group's own resources are read: the image merge engages
    /// only for images its own content stream paints.
    /// </summary>
    private bool FormMayPaintOverprintedProcessColorantImage(PdfStream formStream, PdfDictionary? group)
    {
        if (_rootBitmap == null ||
            _deviceCmyk.IsInTransparencyGroup ||
            group == null ||
            IsKnockoutTransparencyGroup(group) ||
            !SkiaRenderer.IsDeviceCmykTransparencyGroup(group, _page.Document) ||
            ResolveOrNull(formStream.GetOptional("Resources")) is not PdfDictionary resources)
        {
            return false;
        }

        var turnsOverprintOn = false;
        if (ResolveOrNull(resources.GetOptional("ExtGState")) is PdfDictionary extGStates)
        {
            foreach (var key in extGStates.Keys)
            {
                if (ResolveOrNull(extGStates.GetOptional(key.Value)) is not PdfDictionary gs)
                    continue;
                // /op absent takes /OP's value (Table 57).
                var op = gs.ContainsKey("op") ? gs.GetBool("op") : gs.GetBool("OP");
                if (op)
                {
                    turnsOverprintOn = true;
                    break;
                }
            }
        }

        if (!turnsOverprintOn ||
            ResolveOrNull(resources.GetOptional("XObject")) is not PdfDictionary xObjects)
        {
            return false;
        }

        foreach (var key in xObjects.Keys)
        {
            if (ResolveOrNull(xObjects.GetOptional(key.Value)) is PdfStream image &&
                string.Equals(image.GetNameOrNull("Subtype"), "Image", StringComparison.Ordinal) &&
                TryGetProcessColorantChannels(ResolveOrNull(image.GetOptional("ColorSpace")), out _))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Renders the group into a bitmap of its own in a child context and composites
    /// it with <paramref name="paint"/>: the same isolated result the plain
    /// <c>SaveLayer(bounds, paint)</c> gives, but with pixels the image merge can
    /// read. The composite is drawn through this canvas, so its clip applies.
    /// </summary>
    private bool TryRenderOverprintGroupIntoChildBitmap(
        PdfStream formStream,
        GraphicsState invocationState,
        SKRect localBounds,
        SKPaint paint)
    {
        var deviceBounds = _canvas.TotalMatrix.MapRect(localBounds);
        var clip = _canvas.DeviceClipBounds;
        var left = Math.Max((int)Math.Floor(deviceBounds.Left) - 1, Math.Max(clip.Left, 0));
        var top = Math.Max((int)Math.Floor(deviceBounds.Top) - 1, Math.Max(clip.Top, 0));
        var right = Math.Min((int)Math.Ceiling(deviceBounds.Right) + 1, Math.Min(clip.Right, _rootBitmap!.Width));
        var bottom = Math.Min((int)Math.Ceiling(deviceBounds.Bottom) + 1, Math.Min(clip.Bottom, _rootBitmap.Height));
        var width = right - left;
        var height = bottom - top;
        if (width <= 0 || height <= 0)
            return true;
        if ((long)width * height > _options.MaxPixelCount)
            return false;

        using var groupBitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var groupCanvas = new SKCanvas(groupBitmap))
        {
            groupCanvas.Clear(SKColors.Transparent);
            var groupMatrix = _canvas.TotalMatrix;
            groupMatrix.TransX -= left;
            groupMatrix.TransY -= top;
            groupCanvas.SetMatrix(groupMatrix);

            #pragma warning disable CA2000 // #2363: released by child.DisposeOwnedResources() in the finally below
            var child = new RenderContext(
            #pragma warning restore CA2000
                groupCanvas,
                _page,
                _options,
                _resourceScope,
                _cancellationToken,
                groupBitmap,
                rootBitmapIsTransparencyGroupBitmap: true);
            foreach (var resources in _resourcesStack.Reverse())
                child._resourcesStack.Push(resources);
            child._state = invocationState.Clone();
            // §11.6.6, as DrawFormContent does: the contents start at Normal, alpha
            // 1 and no soft mask; the invocation's /BM and /ca are on the composite.
            child._state.BlendMode = SKBlendMode.SrcOver;
            child._state.FillAlpha = 1;
            child._state.StrokeAlpha = 1;
            child._state.ClearSoftMask();
            child._imageOverprintReadsRootBitmap = true;
            // The cycle guard and depth limit carry over (§8.10.1 forms may not
            // invoke themselves; a fresh context would recurse without bound).
            child._formXObjectStack.UnionWith(_formXObjectStack);
            child._formXObjectDepth = _formXObjectDepth;
            child._imageOverprintGroupDepth = _formXObjectDepth + 1;
            try
            {
                RenderFormInGroupChild(child, formStream);
            }
            finally
            {
                child._resourcesStack.Clear();
                child.DisposeOwnedResources();
            }
        }

        _canvas.Save();
        try
        {
            _canvas.ResetMatrix();
            DrawBitmapShared(groupBitmap, SKRect.Create(left, top, width, height), paint);
        }
        finally
        {
            _canvas.Restore();
        }

        return true;
    }

    /// <summary>
    /// Paints a process-colorant Separation/DeviceN image under nonstroking
    /// overprint by merging its tints into the destination's colorants: each
    /// named colorant takes the image's tint (zero included), the others keep the
    /// value read back from the destination pixel. Engages only where the
    /// destination is known: in the child context of
    /// <see cref="TryRenderOverprintGroupIntoChildBitmap"/>, for an image its own
    /// content stream paints (<c>_rootBitmap</c>), or where DeviceCMYK paint writes
    /// the retained CMYK backdrop directly, outside a knockout group (#2253). Always
    /// with no soft mask, Normal blend and no image mask.
    /// </summary>
    private bool TryDrawProcessColorantImageWithOverprint(PdfStream imageStream, int width, int height, int bitsPerComponent)
    {
        var intoCmykBackdrop = CanWriteDeviceCmykDirectly && !_deviceCmyk.IsInKnockoutGroup;
        var intoGroupBitmap = _imageOverprintReadsRootBitmap && _formXObjectDepth == _imageOverprintGroupDepth;
        if (!(intoCmykBackdrop || intoGroupBitmap) ||
            _rootBitmap == null ||
            !_state.FillOverprint ||
            _state.BlendMode != SKBlendMode.SrcOver ||
            _state.SoftMask != null ||
            imageStream.GetBool("ImageMask") ||
            imageStream.GetOptional("SMask") != null ||
            imageStream.GetOptional("Mask") != null ||
            imageStream.GetInt("SMaskInData", 0) != 0 ||
            bitsPerComponent is not (1 or 2 or 4 or 8 or 16) ||
            !TryGetProcessColorantChannels(ResolveImageColorSpaceObject(imageStream), out var channels))
        {
            return false;
        }

        using var tints = DecodeProcessColorantTints(imageStream, width, height, bitsPerComponent, channels.Length);
        if (tints == null)
            return false;

        // The device pixels the image can touch, through the same unit-square
        // transform the ordinary image draw uses.
        var imageToDevice = _canvas.TotalMatrix
            .PreConcat(SKMatrix.CreateScale(1.0f / width, -1.0f / height))
            .PreConcat(SKMatrix.CreateTranslation(0, -height));
        var deviceBounds = imageToDevice.MapRect(new SKRect(0, 0, width, height));
        var clip = _canvas.DeviceClipBounds;
        var left = Math.Max((int)Math.Floor(deviceBounds.Left), Math.Max(clip.Left, 0));
        var top = Math.Max((int)Math.Floor(deviceBounds.Top), Math.Max(clip.Top, 0));
        var right = Math.Min((int)Math.Ceiling(deviceBounds.Right), Math.Min(clip.Right, _rootBitmap.Width));
        var bottom = Math.Min((int)Math.Ceiling(deviceBounds.Bottom), Math.Min(clip.Bottom, _rootBitmap.Height));
        if (right <= left || bottom <= top)
            return true;

        // The tints resampled to those device pixels, sampled as the ordinary draw
        // samples (ImageSampling); alpha carries the image's coverage.
        using var resampled = new SKBitmap(right - left, bottom - top, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var resampleCanvas = new SKCanvas(resampled))
        using (var tintImage = ShareAsImage(tints))
        using (var resamplePaint = new SKPaint { IsAntialias = _options.AntiAlias })
        {
            resampleCanvas.Clear(SKColors.Transparent);
            resampleCanvas.SetMatrix(SKMatrix.CreateTranslation(-left, -top).PreConcat(imageToDevice));
            var dest = new SKRect(0, 0, width, height);
            resampleCanvas.DrawImage(
                tintImage,
                dest,
                ImageSampling(imageToDevice, width, height, dest, imageStream.GetBool("Interpolate")),
                resamplePaint);
        }

        if (intoCmykBackdrop)
            SyncPageDeviceCmykBackdropBeforeRead(left, top, right, bottom); // #2250
        _canvas.Flush();
        var rootPixels = GetRootPixelSpan();
        var rootRowBytes = _rootBitmap.RowBytes;
        var outPixels = WritablePixels(resampled);
        var outRowBytes = resampled.RowBytes;
        var fillAlpha = Math.Clamp(_state.FillAlpha, 0f, 1f);
        Span<double> components = stackalloc double[4];
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                var outOffset = ((y - top) * outRowBytes) + ((x - left) * 4);
                var coverageByte = outPixels[outOffset + 3];
                if (coverageByte == 0)
                    continue;

                DeviceCmykColor backdrop;
                if (intoCmykBackdrop)
                {
                    backdrop = _deviceCmyk.Backdrop!.Get(x, y);
                }
                else
                {
                    var rootOffset = (y * rootRowBytes) + (x * 4);
                    var dstAlpha = rootPixels[rootOffset + 3];
                    backdrop = dstAlpha == 0
                        ? new DeviceCmykColor(0, 0, 0, 0)
                        : RgbToDeviceCmyk(
                            rootPixels[rootOffset] / (double)dstAlpha,
                            rootPixels[rootOffset + 1] / (double)dstAlpha,
                            rootPixels[rootOffset + 2] / (double)dstAlpha);
                }
                components[0] = backdrop.C;
                components[1] = backdrop.M;
                components[2] = backdrop.Y;
                components[3] = backdrop.K;
                for (var i = 0; i < channels.Length; i++)
                    components[channels[i]] = outPixels[outOffset + i] / (double)coverageByte;

                var merged = new DeviceCmykColor(components[0], components[1], components[2], components[3]);
                var (r, g, b) = DeviceCmykToRgb(merged);
                var coverage = coverageByte / 255.0 * fillAlpha;
                // The loop's bounds already lie inside the device clip bounds, the
                // limit CompositeImageIntoDeviceCmykBackdrop also keeps to.
                if (intoCmykBackdrop)
                    _deviceCmyk.Backdrop!.CompositeSourceOver(x, y, merged, coverage);
                WritePremulRgba(outPixels, outOffset, ToByte(r), ToByte(g), ToByte(b), ToByte(coverage));
            }
        }

        // Drawn through the canvas so the clip in force (`re W n`) applies.
        resampled.NotifyPixelsChanged();
        _canvas.Save();
        try
        {
            _canvas.ResetMatrix();
            DrawBitmapShared(resampled, SKRect.Create(left, top, resampled.Width, resampled.Height));
        }
        finally
        {
            _canvas.Restore();
        }

        return true;
    }

    private PdfObject? ResolveImageColorSpaceObject(PdfStream imageStream)
    {
        var colorSpace = ResolveOrNull(imageStream.GetOptional("ColorSpace"));
        return colorSpace is PdfName name && ResolveColorSpaceObject(name.Value) is { } named
            ? ResolveOrNull(named)
            : colorSpace;
    }

    /// <summary>
    /// The DeviceCMYK channel (0 C, 1 M, 2 Y, 3 K) of each colorant of a
    /// Separation or DeviceN space, when every colorant is a distinct process
    /// colorant and there are at most three (they travel in a bitmap's colour
    /// channels). Anything else, spot colorants included, returns false.
    /// </summary>
    private bool TryGetProcessColorantChannels(PdfObject? colorSpace, out int[] channels)
    {
        channels = [];
        if (colorSpace is not PdfArray array || array.Count < 4 || ResolveOrNull(array[0]) is not PdfName family)
            return false;

        List<PdfObject> names;
        if (family.Value == "Separation")
            names = [array[1]];
        else if (family.Value == "DeviceN" && ResolveOrNull(array[1]) is PdfArray colorants)
            names = [.. colorants];
        else
            return false;

        if (names.Count is 0 or > 3)
            return false;

        var result = new int[names.Count];
        for (var i = 0; i < names.Count; i++)
        {
            var channel = (ResolveOrNull(names[i]) as PdfName)?.Value switch
            {
                "Cyan" => 0,
                "Magenta" => 1,
                "Yellow" => 2,
                "Black" => 3,
                _ => -1,
            };
            if (channel < 0 || Array.IndexOf(result, channel, 0, i) >= 0)
                return false;
            result[i] = channel;
        }

        channels = result;
        return true;
    }

    /// <summary>
    /// The image's colorant tints, after /Decode, one per colour channel of an
    /// opaque bitmap (unused channels zero). Null when the sample data is short.
    /// </summary>
    private static SKBitmap? DecodeProcessColorantTints(
        PdfStream imageStream, int width, int height, int bitsPerComponent, int colorants)
    {
        var data = imageStream.DecodedData;
        var rowBits = (long)width * colorants * bitsPerComponent;
        var rowBytes = (int)((rowBits + 7) / 8);
        if (data.Length < (long)rowBytes * height)
            return null;

        var maxSample = (1 << bitsPerComponent) - 1;
        var decode = new double[colorants * 2];
        var decodeArray = imageStream.GetOptional("Decode") as PdfArray;
        for (var i = 0; i < colorants; i++)
        {
            decode[2 * i] = decodeArray is { } d && d.Count >= 2 * colorants ? d[2 * i].GetNumber() : 0;
            decode[(2 * i) + 1] = decodeArray is { } e && e.Count >= 2 * colorants ? e[(2 * i) + 1].GetNumber() : 1;
        }

        var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var pixels = WritablePixels(bitmap);
        for (var y = 0; y < height; y++)
        {
            var bit = (long)y * rowBytes * 8;
            for (var x = 0; x < width; x++)
            {
                var offset = (y * bitmap.RowBytes) + (x * 4);
                for (var c = 0; c < colorants; c++, bit += bitsPerComponent)
                {
                    var sample = ReadSample(data, bit, bitsPerComponent);
                    var tint = decode[2 * c] + (sample * (decode[(2 * c) + 1] - decode[2 * c]) / maxSample);
                    pixels[offset + c] = (byte)Math.Round(Math.Clamp(tint, 0, 1) * 255);
                }

                pixels[offset + 3] = 255;
            }
        }

        bitmap.NotifyPixelsChanged();
        return bitmap;
    }

    private static unsafe Span<byte> WritablePixels(SKBitmap bitmap)
        => new((void*)bitmap.GetPixels(), bitmap.RowBytes * bitmap.Height);

    private static int ReadSample(ReadOnlySpan<byte> data, long bit, int bitsPerComponent)
    {
        var index = (int)(bit >> 3);
        return bitsPerComponent switch
        {
            8 => data[index],
            16 => (data[index] << 8) | data[index + 1],
            _ => (data[index] >> (8 - (int)(bit & 7) - bitsPerComponent)) & ((1 << bitsPerComponent) - 1),
        };
    }
}
