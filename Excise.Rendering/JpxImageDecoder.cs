using Excise.Core.ColorSpaces;
using Excise.Core.Filters;
using Excise.Core.Filters.Jpx;
using SkiaSharp;

namespace Excise.Rendering;

/// <summary>
/// Context-free JPX codec selection and conversion to a Skia bitmap. PDF
/// resource resolution, filter-chain selection, placement, caching, and
/// diagnostics remain with the render execution layer.
/// </summary>
internal static class JpxImageDecoder
{
    public static SKBitmap? Decode(JpxImageDecodeRequest request)
    {
        request.CancellationToken.ThrowIfCancellationRequested();
        if (request.Bytes.Length == 0 ||
            request.SourceWidth <= 0 ||
            request.SourceHeight <= 0 ||
            request.MaximumPixels <= 0)
        {
            return null;
        }

        try
        {
            // #2279: the codec delivers samples; one interpretation step
            // (RawSampleImageDecoder, as for every Flate image) applies /Decode, the
            // colour key and the colour space, and excise applies the opacity
            // channel. Handed the JP2 file, opj_decompress (built with lcms2) would
            // apply the header's colour itself (sRGB, CIELab and ICC to sRGB, naive
            // CMYK to RGB, #2270), so it gets the bare codestream, and the header
            // facts excise needs (colr, cdef) are read from the bytes as stored.
            // ISO 32000-2 §7.4.9: a dictionary /ColorSpace "shall determine how the
            // image samples are interpreted"; without one, the JPEG 2000 colour
            // information is used (JpxHeaderColourSpace, resolved by the caller).
            // The codec keeps the header in two cases, where it does work excise
            // would otherwise duplicate:
            // - sYCC preferred: YCC to RGB with chroma upsampling; mutool,
            //   Ghostscript and PDFium then apply the dictionary space (decision D1).
            // - a pclr palette outside /Indexed: palette expansion (none in the
            //   corpus). /Indexed always gets the bare codestream: its samples are
            //   the indices (#2236).
            var plan = PlanCodecCall(request);
            var header = plan.Header;
            var bare = plan.Bare;
            var headerColour = plan.HeaderColour;
            var knownSpace = plan.KnownSpace;
            var wantsAlpha = plan.WantsAlpha;
            var dictionarySpace = request.ColorSpaceFromDictionary ? request.ColorSpace : null;
            var image = RunCodec(request, plan);

            request.CancellationToken.ThrowIfCancellationRequested();
            if (image == null || image.Components <= 0 || image.ComponentData.Length == 0)
                return null;

            // The codec read no header from a bare codestream; its channel
            // definitions come from the bytes as stored. Handed the JP2, both
            // codecs have already put the colour channels in cdef order
            // (opj_jp2_apply_cdef; CSJ2K likewise, measured with sYCC); applying
            // the colour entries again would undo it. The opacity entries still
            // name the alpha channel.
            image.ComponentDefinitions = bare
                ? header.ComponentDefinitions
                : image.ComponentDefinitions.Where(d => d.Type != 0).ToArray();

            var colourChannels = CountColourChannels(header, image);
            var colorSpace = knownSpace is { } space && (dictionarySpace != null || space.Components <= colourChannels)
                ? space
                : SpaceForChannelCount(colourChannels);
            var decodeArray = dictionarySpace != null
                ? request.DecodeArray
                : headerColour != null && ReferenceEquals(colorSpace, headerColour.ColorSpace)
                    ? headerColour.SampleDecode
                    : null;
            return ConvertToBitmap(image, request, colorSpace, decodeArray, wantsAlpha);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex) && !StreamDecodeLimits.IsResourceGuard(ex))
        {
            // #1679: refuse a stream that cannot be decoded; let an
            // out-of-memory reach the caller instead of drawing nothing.
            return null;
        }
    }

    /// <summary>
    /// Runs the codec for <paramref name="request"/> ahead of its draw and keeps
    /// the output for the draw to find (#2355): the render starts every JPX image
    /// of the page at once instead of one opj_decompress process after another.
    /// Only for an image the decoder will ask for at full resolution, whose codec
    /// call does not depend on the draw's target size, and only with a
    /// <see cref="JpxImageDecodeRequest.CacheOwner"/> to keep it.
    /// </summary>
    internal static void Prefetch(JpxImageDecodeRequest request)
    {
        if (request.CacheOwner == null || request.Bytes.Length == 0 ||
            request.SourceWidth <= 0 || request.SourceHeight <= 0 ||
            (long)request.SourceWidth * request.SourceHeight > FullResolutionMaxPixels)
        {
            return;
        }

        try
        {
            RunCodec(request, PlanCodecCall(request));
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            // The draw decodes it again and reports what it reports.
        }
    }

    private sealed record CodecCall(
        Jp2Header Header,
        bool Bare,
        byte[] Bytes,
        JpxColourInterpretation? HeaderColour,
        PdfColorSpace? KnownSpace,
        bool WantsAlpha,
        int? DesiredComponents,
        int ReduceFactor,
        bool Gray,
        JpxCodecOutputCache.Key Key);

    private static CodecCall PlanCodecCall(JpxImageDecodeRequest request)
    {
        var dictionarySpace = request.ColorSpaceFromDictionary ? request.ColorSpace : null;
        var indexed = dictionarySpace?.Type == PdfColorSpaceType.Indexed;
        var header = JpxDecoder.ReadJp2Header(request.Bytes);
        var bare = indexed || !(header.PrefersSycc || header.HasPalette);
        var bytes = bare
            ? JpxDecoder.CodestreamWithoutJp2Header(request.Bytes)
            : request.Bytes;
        var headerColour = bare && dictionarySpace == null ? request.HeaderColour : null;
        var knownSpace = dictionarySpace ?? headerColour?.ColorSpace;

        // ISO 32000-2 Table 89: /SMaskInData 0 (the default) ignores opacity
        // packaged with the samples; an /SMask, when present, replaces it.
        var wantsAlpha = !request.HasExternalSoftMask && request.SMaskInData != 0;
        int? desiredComponents = knownSpace == null
            ? null
            : Math.Max(1, knownSpace.Components) + (wantsAlpha ? 1 : 0);
        var reduceFactor = indexed
            ? 0
            : ChooseOpenJpegReduceFactor(
                request.SourceWidth,
                request.SourceHeight,
                request.TargetWidth,
                request.TargetHeight,
                request.MaximumPixels);
        var gray = desiredComponents == 1 && request.HasExternalSoftMask;
        // Keyed on the stream's own bytes: the bare codestream is a fresh copy each time.
        var codecKey = new JpxCodecOutputCache.Key(bare, gray, gray ? 0 : reduceFactor, desiredComponents);
        return new CodecCall(header, bare, bytes, headerColour, knownSpace, wantsAlpha, desiredComponents,
            reduceFactor, gray, codecKey);
    }

    private static JpxImage? RunCodec(JpxImageDecodeRequest request, CodecCall plan)
    {
        // A render that keeps nothing still reads what the viewer kept: the same
        // bytes array and codec call give the same output (#2355).
        var image = JpxCodecOutputCache.TryGet(request.CacheOwner ?? request.CacheLookup, request.Bytes, plan.Key);
        if (image != null)
            return image;

        image = plan.Gray
            ? JpxDecoder.TryDecodeOpenJpegGray(plan.Bytes)
            : JpxDecoder.TryDecodeOpenJpeg(plan.Bytes, plan.ReduceFactor);

        request.CancellationToken.ThrowIfCancellationRequested();
        if (image == null &&
            (long)request.SourceWidth * request.SourceHeight <= request.MaximumPixels)
        {
            image = JpxDecoder.TryDecodeManaged(plan.Bytes, plan.DesiredComponents, request.MaxDecodedBytes);
        }

        if (image != null)
            JpxCodecOutputCache.Store(request.CacheOwner, request.Bytes, plan.Key, image);
        return image;
    }

    /// <summary>
    /// The number of colour (not opacity) channels: the header's cdef colour
    /// entries when it names them, else every channel but a second one of two
    /// (grey plus opacity).
    /// </summary>
    private static int CountColourChannels(Jp2Header header, JpxImage image)
    {
        var colour = header.ComponentDefinitions.Count(d => d.Type == 0);
        if (colour > 0)
            return Math.Min(colour, image.ComponentData.Length);
        return image.ComponentData.Length == 2 ? 1 : image.ComponentData.Length;
    }

    /// <summary>§7.4.9: no supported colour space in the data means DeviceGray, DeviceRGB or DeviceCMYK by colour channel count.</summary>
    private static PdfColorSpace SpaceForChannelCount(int colourChannels) => colourChannels switch
    {
        <= 2 => PdfColorSpace.DeviceGray,
        4 => PdfColorSpace.DeviceCMYK,
        _ => PdfColorSpace.DeviceRGB,
    };

    private static SKBitmap? ConvertToBitmap(
        JpxImage image,
        JpxImageDecodeRequest request,
        PdfColorSpace colorSpace,
        double[]? decodeArray,
        bool wantsAlpha)
    {
        var components = image.ComponentData;
        var decodedWidth = image.Width > 0 ? image.Width : request.SourceWidth;
        var decodedHeight = image.Height > 0 ? image.Height : request.SourceHeight;
        var target = image.BitsPerComponent > 8
            ? ClampTargetSize(
                request.SourceWidth,
                request.SourceHeight,
                request.SourceWidth,
                request.SourceHeight,
                request.MaximumPixels)
            : ClampTargetSize(
                decodedWidth,
                decodedHeight,
                request.TargetWidth,
                request.TargetHeight,
                request.MaximumPixels);

        var indexed = colorSpace.Type == PdfColorSpaceType.Indexed;
        var colourCount = Math.Max(1, colorSpace.Components);
        var channelIndex = new int[colourCount];
        for (var c = 0; c < colourCount; c++)
            channelIndex[c] = GetColorComponentIndex(image, c, components.Length);

        var (alphaIndex, premultiplied) = wantsAlpha
            ? GetAlphaComponent(image, colourCount, components.Length, request.SMaskInData)
            : (-1, false);

        var pixelCount = checked(target.Width * target.Height);
        var samples = new byte[checked(pixelCount * colourCount)];
        var alpha = alphaIndex >= 0 ? new byte[pixelCount] : null;
        var sourcePixelCount = (long)decodedWidth * decodedHeight;
        var destination = 0;
        for (var y = 0; y < target.Height; y++)
        {
            request.CancellationToken.ThrowIfCancellationRequested();
            var sourceRow = (long)MapTargetToSource(y, target.Height, decodedHeight) * decodedWidth;
            for (var x = 0; x < target.Width; x++)
            {
                var pixel = (y * target.Width) + x;
                var sourceIndex = sourceRow + MapTargetToSource(x, target.Width, decodedWidth);
                if (sourceIndex >= sourcePixelCount)
                {
                    destination += colourCount;
                    continue;
                }

                var a = alpha == null ? 255 : Sample(components, alphaIndex, sourceIndex, image.BitsPerComponent);
                if (alpha != null)
                    alpha[pixel] = (byte)a;

                for (var c = 0; c < colourCount; c++)
                {
                    byte value;
                    if (indexed)
                    {
                        // Palette indices are numbers, not intensities.
                        var raw = channelIndex[c] < components.Length && sourceIndex < components[channelIndex[c]].LongLength
                            ? components[channelIndex[c]][(int)sourceIndex]
                            : 0;
                        value = (byte)Math.Clamp(raw, 0, 255);
                    }
                    else
                    {
                        value = (byte)Sample(components, channelIndex[c], sourceIndex, image.BitsPerComponent);
                        if (premultiplied)
                            value = a == 0 ? (byte)0 : (byte)Math.Min(255, ((value * 255) + (a / 2)) / a);
                    }

                    samples[destination++] = value;
                }
            }
        }

        // /Mask colour-key ranges are in the image's own sample values, which are
        // these bytes only at 8 bits; two entries per component of the space.
        var colorKeyMask = image.BitsPerComponent <= 8 && request.ColorKeyMask is { } key && key.Length == colourCount * 2
            ? key
            : null;
        var bitmap = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            samples,
            target.Width,
            target.Height,
            8,
            colorSpace,
            colourCount,
            decodeArray,
            colorKeyMask,
            request.CancellationToken));
        if (bitmap == null || alpha == null)
            return bitmap;

        ApplyOpacity(bitmap, alpha);
        return bitmap;
    }

    private static int Sample(int[][] components, int index, long sourceIndex, int bitsPerComponent)
        => index >= 0 && index < components.Length && sourceIndex < components[index].LongLength
            ? NormalizeSampleToByte(components[index][(int)sourceIndex], bitsPerComponent)
            : 0;

    /// <summary>Multiplies the opacity channel into a premultiplied RGBA bitmap.</summary>
    private static void ApplyOpacity(SKBitmap bitmap, byte[] alpha)
    {
        var pixels = SkiaBitmapPixelBuffer.GetWritableSpan(bitmap);
        var count = Math.Min(alpha.Length, pixels.Length / 4);
        for (var i = 0; i < count; i++)
        {
            var a = alpha[i];
            if (a == 255)
                continue;
            var p = i * 4;
            pixels[p] = (byte)((pixels[p] * a + 127) / 255);
            pixels[p + 1] = (byte)((pixels[p + 1] * a + 127) / 255);
            pixels[p + 2] = (byte)((pixels[p + 2] * a + 127) / 255);
            pixels[p + 3] = (byte)((pixels[p + 3] * a + 127) / 255);
        }

        bitmap.NotifyPixelsChanged();
    }

    /// <summary>
    /// A JPX image of at most this many pixels is decoded at full resolution
    /// whatever its target size, and reduced afterwards by the area average
    /// every raw-sample image gets (issue #2355). Its codec output is then the
    /// same at every zoom, so the viewer's kept copy (#2348) serves every zoom
    /// level instead of re-running opj_decompress (~20 ms a process) for each
    /// image whenever the zoom crosses an octave. The codec's own reduction
    /// stays for larger images, where it bounds the decode's time and memory.
    /// </summary>
    internal const long FullResolutionMaxPixels = 4L * 1024 * 1024;

    internal static int ChooseOpenJpegReduceFactor(
        int sourceWidth,
        int sourceHeight,
        int targetWidth,
        int targetHeight,
        long maximumPixels)
    {
        if ((long)sourceWidth * sourceHeight <= FullResolutionMaxPixels)
            return 0;

        const int maxOpenJpegReduction = 5;
        var reduce = 0;
        while (reduce < maxOpenJpegReduction)
        {
            var next = reduce + 1;
            var nextWidth = Math.Max(1, sourceWidth >> next);
            var nextHeight = Math.Max(1, sourceHeight >> next);
            if (nextWidth < targetWidth || nextHeight < targetHeight)
            {
                var currentWidth = Math.Max(1, sourceWidth >> reduce);
                var currentHeight = Math.Max(1, sourceHeight >> reduce);
                if ((long)currentWidth * currentHeight > maximumPixels)
                {
                    reduce = next;
                    continue;
                }

                break;
            }

            reduce = next;
        }

        return reduce;
    }

    private static int GetColorComponentIndex(
        JpxImage image,
        int requestedComponent,
        int decodedComponentCount)
    {
        if (image.ComponentDefinitions.Count > 0)
        {
            var association = requestedComponent + 1;
            foreach (var component in image.ComponentDefinitions)
            {
                if (component.Type == 0 &&
                    component.Association == association &&
                    component.ComponentIndex >= 0 &&
                    component.ComponentIndex < decodedComponentCount)
                {
                    return component.ComponentIndex;
                }
            }
        }

        return requestedComponent;
    }

    /// <summary>
    /// The opacity channel: the cdef opacity (1) or premultiplied opacity (2) entry,
    /// else the first channel after the colour ones; -1 when there is none.
    /// Premultiplied when cdef says so or <c>/SMaskInData</c> is 2 (Table 89).
    /// </summary>
    private static (int Index, bool Premultiplied) GetAlphaComponent(
        JpxImage image,
        int colourCount,
        int decodedComponentCount,
        int smaskInData)
    {
        foreach (var component in image.ComponentDefinitions)
        {
            if (component.Type is 1 or 2 &&
                component.ComponentIndex >= 0 &&
                component.ComponentIndex < decodedComponentCount)
            {
                return (component.ComponentIndex, component.Type == 2 || smaskInData == 2);
            }
        }

        return decodedComponentCount > colourCount
            ? (colourCount, smaskInData == 2)
            : (-1, false);
    }

    private static (int Width, int Height) ClampTargetSize(
        int sourceWidth,
        int sourceHeight,
        int targetWidth,
        int targetHeight,
        long maximumPixels)
    {
        var width = Math.Clamp(targetWidth, 1, Math.Max(1, sourceWidth));
        var height = Math.Clamp(targetHeight, 1, Math.Max(1, sourceHeight));
        var pixels = (long)width * height;
        if (pixels <= maximumPixels)
            return (width, height);

        var scale = Math.Sqrt(maximumPixels / (double)pixels);
        return (
            Math.Max(1, (int)Math.Floor(width * scale)),
            Math.Max(1, (int)Math.Floor(height * scale)));
    }

    private static int MapTargetToSource(int targetPosition, int targetSize, int sourceSize)
        => Math.Clamp(
            (int)(((targetPosition + 0.5) * sourceSize) / targetSize),
            0,
            sourceSize - 1);

    private static byte NormalizeSampleToByte(int sample, int bitsPerComponent)
    {
        if (bitsPerComponent <= 8)
            return (byte)Math.Clamp(sample, 0, 255);

        var maxSample = bitsPerComponent >= 31
            ? int.MaxValue
            : (1 << bitsPerComponent) - 1;
        if (maxSample <= 255)
            return (byte)Math.Clamp(sample, 0, 255);

        var normalized = (long)Math.Clamp(sample, 0, maxSample) * 255 + (maxSample / 2);
        return (byte)(normalized / maxSample);
    }
}

internal readonly record struct JpxImageDecodeRequest(
    byte[] Bytes,
    int SourceWidth,
    int SourceHeight,
    int TargetWidth,
    int TargetHeight,
    PdfColorSpace ColorSpace,
    bool HasExternalSoftMask,
    long MaximumPixels,
    CancellationToken CancellationToken,
    long MaxDecodedBytes = StreamDecodeLimits.MaxDecompressedBytes,
    bool ColorSpaceFromDictionary = true,
    JpxColourInterpretation? HeaderColour = null,
    double[]? DecodeArray = null,
    int[]? ColorKeyMask = null,
    int SMaskInData = 0,
    Excise.Core.Primitives.PdfStream? CacheOwner = null,
    Excise.Core.Primitives.PdfStream? CacheLookup = null);

/// <summary>
/// The codec output of a JPX image, kept with its stream between renders that
/// keep samples (the viewer) so a band or zoom re-render does not run the codec
/// again: the out-of-process opj_decompress costs ~60 ms per image (issue #2348).
/// One entry per stream, valid only for the same bytes array and the same
/// codec request, so a stream whose bytes are replaced (a redaction) misses. The
/// entry lives as long as the stream object, and the viewer drops it with the
/// stream's samples when the page leaves the retained set
/// (<c>DecodedImageSampleRetention</c>). A render that releases samples (CLI,
/// thumbnails, print) passes no owner and neither reads nor fills it.
/// </summary>
internal static class JpxCodecOutputCache
{
    /// <summary>An image whose samples exceed this is decoded every time.</summary>
    internal const long MaxEntryBytes = 64L * 1024 * 1024;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<
        Excise.Core.Primitives.PdfStream, Entry> Entries = new();

    internal readonly record struct Key(bool Bare, bool Gray, int ReduceFactor, int? DesiredComponents);

    private sealed record Entry(WeakReference<byte[]> Bytes, Key Key, JpxImage Image);

    public static JpxImage? TryGet(Excise.Core.Primitives.PdfStream? owner, byte[] bytes, Key key)
    {
        if (owner == null ||
            !Entries.TryGetValue(owner, out var entry) ||
            entry.Key != key ||
            !entry.Bytes.TryGetTarget(out var cachedBytes) ||
            !ReferenceEquals(cachedBytes, bytes))
        {
            return null;
        }

        return Copy(entry.Image);
    }

    public static void Store(Excise.Core.Primitives.PdfStream? owner, byte[] bytes, Key key, JpxImage image)
    {
        if (owner == null)
            return;

        long sampleBytes = image.Pixels.LongLength;
        foreach (var component in image.ComponentData)
            sampleBytes += (long)component.Length * sizeof(int);
        if (sampleBytes > MaxEntryBytes)
        {
            Entries.Remove(owner);
            return;
        }

        Entries.AddOrUpdate(owner, new Entry(new WeakReference<byte[]>(bytes), key, Copy(image)));
    }

    public static void Forget(Excise.Core.Primitives.PdfStream stream) => Entries.Remove(stream);

    internal static bool Contains(Excise.Core.Primitives.PdfStream stream) => Entries.TryGetValue(stream, out _);

    // The decoder reassigns ComponentDefinitions on the image it is handed; the
    // sample arrays are only read. A shallow copy keeps the cached image intact.
    private static JpxImage Copy(JpxImage image) => new()
    {
        Width = image.Width,
        Height = image.Height,
        Components = image.Components,
        BitsPerComponent = image.BitsPerComponent,
        Pixels = image.Pixels,
        ComponentData = image.ComponentData,
        ComponentDefinitions = image.ComponentDefinitions,
    };
}
