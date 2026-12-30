namespace Excise.Objects.Filters.Jpx;

using CoreJ2K;
using CoreJ2K.Configuration;
using CoreJ2K.j2k.util;
using Excise.Objects.Parsing;

/// <summary>
/// The one JPEG 2000 pixel decoder (#2360, #2366): CoreJ2K, the maintained
/// successor of CSJ2K, in process and managed. It replaced the external
/// <c>opj_decompress</c> and CSJ2K 3.0.0, which corrupted multi-tile images
/// and refused some Altona tiles; on the JPX corpus CoreJ2K's samples match
/// OpenJPEG's within 2 levels.
/// </summary>
internal static class Jpeg2000Codec
{
    static Jpeg2000Codec()
    {
        // CoreJ2K reports warnings ("tile-part beyond the announced count") through
        // one process-wide logger that writes to the console (#1701).
        FacilityManager.DefaultMsgLogger = NullMsgLogger.Instance;
    }

    /// <summary>
    /// Decodes <paramref name="data"/>, a JP2 file or a raw codestream, to one
    /// sample plane per component in codestream order. A JP2 file's header is
    /// applied (channel definitions, palette, colour); a raw codestream has none.
    /// <paramref name="decompositionLevels"/> and <paramref name="reduceFactor"/>
    /// drop that many wavelet levels, halving each dimension per level. Planes
    /// whose bit depth differs from the first component's are rescaled to it.
    /// </summary>
    /// <param name="maxDecodedBytes">The #2104 decode ceiling, in decoded sample
    /// bytes. The codec's own estimate (an int per sample plus a working buffer
    /// per tile sample, so about eight bytes) is held to the same ceiling; a
    /// codestream past it is refused as a resource guard, before allocating.</param>
    public static Planes Decode(
        byte[] data,
        int decompositionLevels,
        int reduceFactor,
        int? maxComponents,
        long maxDecodedBytes,
        CancellationToken cancellationToken)
    {
        // Falls through to the whole codestream when the shorter one doesn't decode.
        if (reduceFactor > 0 && ReducedCodestream.TryCreate(data, reduceFactor) is { } reduced)
        {
            try
            {
                return Decode(reduced, 0, 0, maxComponents, maxDecodedBytes, cancellationToken);
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && !StreamDecodeLimits.IsResourceGuard(ex))
            {
            }
        }

        var configuration = new J2KDecoderConfiguration()
            .WithColorSpace(IsJp2(data))
            .WithVerbose(false)
            .WithLimits(DecoderLimits.Default
                .WithMaxPixels(long.MaxValue)
                .WithMaxMemoryBytes(maxDecodedBytes > long.MaxValue / 8 ? long.MaxValue : Math.Max(1, maxDecodedBytes * 8)))
            .WithCancellationToken(cancellationToken);
        if (reduceFactor > 0 && decompositionLevels > 0)
            configuration = configuration.WithResolutionLevel(Math.Max(0, decompositionLevels - reduceFactor));

        CoreJ2K.Util.InterleavedImage decoded;
        try
        {
            decoded = configuration.Decode(data).Image;
        }
        catch (DecoderLimitException ex)
        {
            throw new PdfParseException(
                $"JPXDecode image needs {ex.Requested:N0} ({ex.Limit}), past the decode ceiling " +
                $"of {ex.Allowed:N0} (#2104) -- refused before allocating.", ex)
            {
                IsResourceGuard = true,
            };
        }

        // The image rents its sample buffer; disposing returns it.
        using var image = decoded;
        var total = image.NumberOfComponents;
        var count = maxComponents is > 0 ? Math.Min(total, maxComponents.Value) : total;
        var outputBits = total > 0 ? image.GetBitDepth(0) : 8;
        var planes = new int[count][];
        for (var c = 0; c < count; c++)
        {
            var plane = image.GetComponent(c);
            var bits = image.GetBitDepth(c);
            if (bits != outputBits && bits is > 0 and < 31 && outputBits is > 0 and < 31)
            {
                long max = (1L << bits) - 1;
                long outputMax = (1L << outputBits) - 1;
                for (var i = 0; i < plane.Length; i++)
                    plane[i] = (int)(((long)plane[i] * outputMax + (max / 2)) / max);
            }

            planes[c] = plane;
        }

        return new Planes(image.Width, image.Height, total, outputBits, planes);
    }

    /// <summary>A JP2 file starts with the signature box, or (some producers) with <c>ftyp</c>.</summary>
    internal static bool IsJp2(byte[] data)
        => data.Length >= 12 &&
           ((data[4] == (byte)'j' && data[5] == (byte)'P' && data[6] == (byte)' ' && data[7] == (byte)' ') ||
            (data[4] == (byte)'f' && data[5] == (byte)'t' && data[6] == (byte)'y' && data[7] == (byte)'p'));

    internal sealed record Planes(int Width, int Height, int Components, int BitsPerComponent, int[][] Data);

    private sealed class NullMsgLogger : IMsgLogger
    {
        public static readonly NullMsgLogger Instance = new();

        public void printmsg(int sev, string msg)
        {
        }

        public void println(string str, int flind, int ind)
        {
        }

        public void flush()
        {
        }
    }
}
