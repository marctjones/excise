using Excise.Objects;
using SkiaSharp;

namespace Excise.Rendering.Images.Decoding;

/// <summary>
/// Context-free decoding of an encoded raster payload. PDF filter selection,
/// color policy, masks, caching, diagnostics, and canvas placement remain with
/// the render execution layer.
/// <para>Only JPEG data is decoded (#2711), whatever the PDF's filter says, by
/// <see cref="JpegPictureDecoder"/>. The size and the limits are chosen here.</para>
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
        if (request.Bytes is not { } bytes || JpegPictureDecoder.ReadHeader(bytes) is not { } header)
            return null;

        // #2225: a reduced-scale decode does not shrink a multi-scan
        // JPEG's whole-image coefficient buffers; budget them first.
        DctImageDecoder.ThrowIfMultiScanCoefficientsExceed("Encoded image", bytes, header, 4, request.MaxDecodedBytes);

        var denominator = request.PreferredSize is { Width: > 0, Height: > 0 } target ? Reduction(header, target) : 1;
        if (denominator == 1)
        {
            denominator = ReductionForCeiling(bytes, header, request.MaxDecodedBytes);
            reducedForCeiling = denominator > 1;
        }

        return JpegPictureDecoder.Decode(bytes, denominator, request.CancellationToken);
    }

    /// <summary>
    /// The size <see cref="Decode(EncodedImageDecodeRequest)"/> decodes <paramref name="bytes"/> at for
    /// <paramref name="target"/>, or null when it does not reduce. Targets with the same size
    /// here have the same decode.
    /// </summary>
    internal static SKSizeI? ReducedSize(byte[] bytes, SKSizeI target)
        => JpegPictureDecoder.ReadHeader(bytes) is { } header && Reduction(header, target) is > 1 and var denominator
            ? header.At(denominator)
            : null;

    /// <summary>
    /// The deepest reduction whose size still covers <paramref name="target"/>, so that a later downscale and
    /// never an upscale reaches the target. A 2480x2630 plate decoded whole cost 3.4 s and 376 MB to draw
    /// at 36 dpi (#1821).
    /// </summary>
    private static int Reduction(JpegPictureDecoder.Header header, SKSizeI target)
    {
        foreach (var denominator in new[] { 8, 4, 2 })
        {
            var size = header.At(denominator);
            if (size.Width >= target.Width && size.Height >= target.Height &&
                size.Width < header.Width && size.Height < header.Height)
                return denominator;
        }

        return 1;
    }

    /// <summary>
    /// #2307: the samples of a one-component JPEG decoded at 1/<paramref name="denominator"/>,
    /// one byte per pixel; 1 is the full-size decode (#2517). Null unless the JPEG's own
    /// geometry is <paramref name="sourceWidth"/> x <paramref name="sourceHeight"/>.
    /// </summary>
    internal static (byte[] Samples, int Width, int Height)? DecodeGraySamplesAtScale(
        byte[] bytes, int sourceWidth, int sourceHeight, int denominator, CancellationToken cancellationToken)
        => JpegPictureDecoder.ReadHeader(bytes) is { Components: 1 } header &&
           header.Width == sourceWidth && header.Height == sourceHeight
            ? JpegPictureDecoder.DecodeGray(bytes, denominator, cancellationToken)
            : null;

    /// <summary>
    /// #2104: the full-size decode allocates the JPEG's own declared
    /// dimensions at four bytes a pixel, whatever the PDF dictionary said, so
    /// this budgets the header.
    /// <para>#2187: past the ceiling, a valid image is decoded at the largest
    /// scale (1/2, 1/4, 1/8) whose output fits it, and the draw scales it up.
    /// Refused (the typed resource guard) when no
    /// scale fits, for a multi-scan JPEG, whose whole-image
    /// coefficient buffers are allocated at full size whatever the scale, and
    /// for a JPEG too short to hold what its SOF declares (a bomb). An
    /// arithmetic-coded JPEG is refused too: no bits-per-block floor bounds
    /// its length. A multi-scan or arithmetic-coded refusal that would fit at
    /// 1/8 carries <see cref="DctImageDecoder.UnreducibleReason"/>, and the
    /// renderer draws a placeholder for it (#2225).</para>
    /// </summary>
    private static int ReductionForCeiling(byte[] bytes, JpegPictureDecoder.Header header, long maxBytes)
    {
        if (DctImageDecoder.FitsCeiling(header.Width, header.Height, 4, maxBytes))
            return 1;

        DctImageDecoder.ThrowIfUnreducible(
            "Encoded image", bytes, header.HasSeveralScans, header.CoefficientBytes, header.Width, header.Height, 4, maxBytes);

        if (DctImageDecoder.CanHoldDeclaredImage(bytes.LongLength, header.Width, header.Height) &&
            DctImageDecoder.FitScaleDenominator(header.Width, header.Height, 4, 2, maxBytes) is { } denominator)
            return denominator;

        StreamDecodeLimits.ThrowIfImageExceeds("Encoded image", header.Width, header.Height, 4, maxBytes);
        return 1;
    }
}

internal readonly record struct EncodedImageDecodeRequest(
    byte[]? Bytes,
    SKSizeI? PreferredSize = null,
    CancellationToken CancellationToken = default,
    long MaxDecodedBytes = StreamDecodeLimits.MaxDecompressedBytes);
