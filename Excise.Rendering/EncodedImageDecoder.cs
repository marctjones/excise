using Excise.Objects.Filters;
using SkiaSharp;

namespace Excise.Rendering;

/// <summary>
/// Context-free decoding of an encoded raster payload. PDF filter selection,
/// color policy, masks, caching, diagnostics, and canvas placement remain with
/// the render execution layer.
/// <para>Only JPEG data reaches SkiaSharp (#2711). It picks its decoder from the bytes, whatever the
/// PDF's filter says, so a file could otherwise choose any decoder the library carries.</para>
/// </summary>
internal static class EncodedImageDecoder
{
    public static SKBitmap? Decode(EncodedImageDecodeRequest request)
        => Decode(request, out _);

    /// <param name="reducedForCeiling">#2187: true when the full-size decode
    /// was past the decode ceiling and the image was decoded at a reduced
    /// scale instead, for the caller to report.</param>
    public static SKBitmap? Decode(EncodedImageDecodeRequest request, out bool reducedForCeiling)
    {
        reducedForCeiling = false;
        request.CancellationToken.ThrowIfCancellationRequested();
        var bytes = request.Bytes;
        if (bytes == null || !IsJpeg(bytes))
            return null;

        try
        {
            // #2225: a reduced-scale decode below does not shrink a multi-scan
            // JPEG's whole-image coefficient buffers; budget them first.
            DctImageDecoder.ThrowIfMultiScanCoefficientsExceed("Encoded image", bytes, 4, request.MaxDecodedBytes);

            if (request.PreferredSize is { Width: > 0, Height: > 0 } size)
            {
                // A JPEG decodes at reduced size for free, but only at the sizes the codec
                // supports (1/2, 1/4, 1/8). Asking SKBitmap.Decode for an ARBITRARY size
                // returns null for a JPEG, and the fall-through below then decodes the whole
                // image: a 2480x2630 soft-masked plate cost 3.4 s and 376 MB to draw at 36 dpi
                // (#1821). Take the deepest supported reduction that still covers the target.
                var reduced = DecodeReducedScale(bytes, size);
                if (reduced != null)
                    return ObserveCancellation(reduced, request.CancellationToken);

                var scaled = SKBitmap.Decode(
                    bytes,
                    new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
                if (scaled != null)
                    return ObserveCancellation(scaled, request.CancellationToken);
            }

            return ObserveCancellation(
                DecodeWithinCeiling(bytes, request.MaxDecodedBytes, out reducedForCeiling),
                request.CancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex) && !StreamDecodeLimits.IsResourceGuard(ex))
        {
            // Unsupported codecs and malformed/truncated image payloads are
            // refused by returning null. The caller owns the PDF-specific
            // diagnostic and no-draw policy.
            return null;
        }
    }

    /// <summary>The marker every JPEG starts with, and the test SkiaSharp itself uses to pick its JPEG decoder.</summary>
    internal static bool IsJpeg(ReadOnlySpan<byte> bytes) => bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]);

    /// <summary>
    /// Decode <paramref name="bytes"/> at the deepest reduction the codec supports whose
    /// dimensions still cover <paramref name="target"/> (so a later downscale, never an
    /// upscale, reaches the target). Null when the codec cannot reduce, or no reduction
    /// would still cover the target; the caller then decodes as before.
    /// </summary>
    internal static SKBitmap? DecodeReducedScale(byte[] bytes, SKSizeI target)
    {
        if (!IsJpeg(bytes))
            return null;
        using var stream = new SKMemoryStream(bytes);
        using var codec = SKCodec.Create(stream);
        if (codec == null)
            return null;

        var full = codec.Info;
        if (ReducedSize(codec, target) is not { } size)
            return null;

        var info = new SKImageInfo(
            size.Width,
            size.Height,
            SKImageInfo.PlatformColorType,
            full.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul);
        return SKBitmap.Decode(codec, info);
    }

    /// <summary>
    /// The size <see cref="DecodeReducedScale"/> decodes <paramref name="bytes"/> at for
    /// <paramref name="target"/>, or null when it does not reduce. Targets with the same size
    /// here have the same decode.
    /// </summary>
    internal static SKSizeI? ReducedSize(byte[] bytes, SKSizeI target)
    {
        if (!IsJpeg(bytes))
            return null;
        using var stream = new SKMemoryStream(bytes);
        using var codec = SKCodec.Create(stream);
        return codec == null ? null : ReducedSize(codec, target);
    }

    private static SKSizeI? ReducedSize(SKCodec codec, SKSizeI target)
    {
        var full = codec.Info;
        if (target.Width >= full.Width || target.Height >= full.Height)
            return null;

        foreach (var denominator in new[] { 8, 4, 2 })
        {
            var dims = codec.GetScaledDimensions(1f / denominator);
            if (dims.Width >= target.Width && dims.Height >= target.Height &&
                dims.Width < full.Width && dims.Height < full.Height)
                return dims;
        }

        return null;
    }

    /// <summary>
    /// #2307: the samples of a one-component JPEG decoded at 1/<paramref name="denominator"/>
    /// with libjpeg-turbo's scaled IDCT, one byte per pixel; 1 is the full-size decode (#2517). Null unless the codec's own
    /// geometry is <paramref name="sourceWidth"/> x <paramref name="sourceHeight"/>, its
    /// output is greyscale, and the scaled size is the libjpeg one, ceil(size / denominator).
    /// </summary>
    internal static (byte[] Samples, int Width, int Height)? DecodeGraySamplesAtScale(
        byte[] bytes, int sourceWidth, int sourceHeight, int denominator)
    {
        if (!IsJpeg(bytes))
            return null;
        using var stream = new SKMemoryStream(bytes);
        using var codec = SKCodec.Create(stream);
        if (codec == null ||
            codec.EncodedFormat != SKEncodedImageFormat.Jpeg ||
            codec.Info.ColorType != SKColorType.Gray8 ||
            codec.Info.Width != sourceWidth ||
            codec.Info.Height != sourceHeight)
        {
            return null;
        }

        var size = codec.GetScaledDimensions(1f / denominator);
        if (size.Width != (sourceWidth + denominator - 1) / denominator ||
            size.Height != (sourceHeight + denominator - 1) / denominator)
        {
            return null;
        }

        var samples = new byte[checked(size.Width * size.Height)];
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Gray8, SKAlphaType.Opaque);
        unsafe
        {
            fixed (byte* pixels = samples)
            {
                var result = codec.GetPixels(info, (IntPtr)pixels);
                return result == SKCodecResult.Success ? (samples, size.Width, size.Height) : null;
            }
        }
    }

    /// <summary>
    /// #2104: the full-size decode allocates the codec's own declared
    /// dimensions at four bytes a pixel, whatever the PDF dictionary said. The
    /// DCT and JPX paths budget their geometry; this is the fallback they and
    /// every other encoded payload reach, so it budgets the header too.
    /// <para>#2187: past the ceiling, a valid image is decoded at the largest
    /// scale the codec supports (JPEG: 1/2, 1/4, 1/8) whose output fits it,
    /// and the draw scales it up. Within the ceiling, the full-size decode as
    /// before. Refused (the typed resource guard) when no
    /// supported scale fits, for a multi-scan JPEG, whose whole-image
    /// coefficient buffers are allocated at full size whatever the scale, and
    /// for a JPEG too short to hold what its SOF declares (a bomb). An
    /// arithmetic-coded JPEG is refused too: no bits-per-block floor bounds
    /// its length. A multi-scan or arithmetic-coded refusal that would fit at
    /// 1/8 carries <see cref="DctImageDecoder.UnreducibleReason"/>, and the
    /// renderer draws a placeholder for it (#2225).</para>
    /// </summary>
    private static SKBitmap? DecodeWithinCeiling(byte[] bytes, long maxBytes, out bool reducedForCeiling)
    {
        reducedForCeiling = false;
        using var stream = new SKMemoryStream(bytes);
        using var codec = SKCodec.Create(stream);
        if (codec == null || DctImageDecoder.FitsCeiling(codec.Info.Width, codec.Info.Height, 4, maxBytes))
            return SKBitmap.Decode(bytes);

        var full = codec.Info;

        if (codec.EncodedFormat != SKEncodedImageFormat.Jpeg)
            ThrowOverCeiling(full, maxBytes);

        // #2225: multi-scan and arithmetic-coded JPEGs cannot be decoded at a
        // reduced cost; refused with the reason the renderer's placeholder needs.
        var multiScan = DctImageDecoder.HasMultipleScans(bytes);
        if (multiScan == null)
            ThrowOverCeiling(full, maxBytes);
        DctImageDecoder.ThrowIfUnreducible(
            "Encoded image", bytes, multiScan!.Value, 0, full.Width, full.Height, 4, maxBytes);

        if (!DctImageDecoder.CanHoldDeclaredImage(bytes.LongLength, full.Width, full.Height))
            ThrowOverCeiling(full, maxBytes);

        foreach (var denominator in new[] { 2, 4, 8 })
        {
            var dims = codec.GetScaledDimensions(1f / denominator);
            if (dims.Width >= full.Width || dims.Height >= full.Height ||
                !DctImageDecoder.FitsCeiling(dims.Width, dims.Height, 4, maxBytes))
            {
                continue;
            }

            var info = new SKImageInfo(
                dims.Width,
                dims.Height,
                SKImageInfo.PlatformColorType,
                full.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul);
            reducedForCeiling = true;
            return SKBitmap.Decode(codec, info);
        }

        ThrowOverCeiling(full, maxBytes);
        return null;
    }

    private static void ThrowOverCeiling(SKImageInfo full, long maxBytes)
        => StreamDecodeLimits.ThrowIfImageExceeds("Encoded image", full.Width, full.Height, 4, maxBytes);

    private static SKBitmap? ObserveCancellation(SKBitmap? bitmap, CancellationToken cancellationToken)
    {
        if (!cancellationToken.IsCancellationRequested)
            return bitmap;

        bitmap?.Dispose();
        cancellationToken.ThrowIfCancellationRequested();
        return null;
    }
}

internal readonly record struct EncodedImageDecodeRequest(
    byte[]? Bytes,
    SKSizeI? PreferredSize = null,
    CancellationToken CancellationToken = default,
    long MaxDecodedBytes = StreamDecodeLimits.MaxDecompressedBytes);
