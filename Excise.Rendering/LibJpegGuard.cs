using BitMiracle.LibJpeg.Classic;
using Excise.Core.Parsing;

namespace Excise.Rendering;

/// <summary>
/// The limits excise puts around LibJpeg.NET 1.5.324, whose decoder accepts any
/// number of scans (#2579), returns a wrong picture for two kinds of valid JPEG
/// (#2580) and throws on incomplete progressive ones (#2581). #2585 decides
/// whether the library is repaired or replaced; until then every decode with it
/// goes through here.
/// </summary>
internal static class LibJpegGuard
{
    /// <summary>
    /// Ordinary progressive encoders write about ten scans. Each scan is a full
    /// pass over the image, so an unlimited count lets a small file hold a thread
    /// for minutes.
    /// </summary>
    internal const int MaxScans = 100;

    /// <summary>
    /// Why LibJpeg.NET would decode this valid JPEG to a wrong picture; null when
    /// it decodes it correctly. Call after <c>jpeg_read_header</c>.
    /// </summary>
    internal static string? UnsupportedReason(jpeg_decompress_struct decompressor, byte[] bytes)
    {
        int maxH = 1, maxV = 1;
        for (var c = 0; c < decompressor.Num_components; c++)
        {
            maxH = Math.Max(maxH, decompressor.Comp_info[c].H_samp_factor);
            maxV = Math.Max(maxV, decompressor.Comp_info[c].V_samp_factor);
        }

        for (var c = 0; c < decompressor.Num_components; c++)
        {
            // The library's int_upsample is right only for ratios 1 and 2, and 4 horizontally.
            var component = decompressor.Comp_info[c];
            if (maxH == component.H_samp_factor * 3 ||
                maxV == component.V_samp_factor * 3 || maxV == component.V_samp_factor * 4)
                return "chroma subsampled by 3, or by 4 vertically";
        }

        // The library does not reset its bit reader at a restart marker in a progressive
        // scan. A DRI may also sit between scans, past the header libjpeg has read.
        bool progressive = false, restarts = false;
        foreach (var (marker, payload, length) in DctImageDecoder.MarkerSegments(bytes, acrossScans: true))
        {
            if (marker is 0xC0 or 0xC1)
                return null;
            progressive |= marker == 0xC2;
            restarts |= marker == 0xDD && length >= 4 && (bytes[payload] | bytes[payload + 1]) != 0;
            if (progressive && restarts)
                return "progressive with restart markers";
        }

        return null;
    }

    /// <summary>
    /// Sets the decompressor up for a bounded, cancellable decode. Call right
    /// before <c>jpeg_start_decompress</c>, which runs every scan of a multi-scan
    /// JPEG before it returns.
    /// </summary>
    internal static void Prepare(jpeg_decompress_struct decompressor, CancellationToken cancellationToken)
    {
        // Smoothing applies only to a progressive JPEG with missing scans, where the
        // library's version throws. Without it the part that is there is drawn.
        decompressor.Do_block_smoothing = false;

        var progress = new jpeg_progress_mgr();
        progress.OnProgress += (_, _) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (decompressor.Input_scan_number > MaxScans)
                throw TooManyScans();
        };
        decompressor.Progress = progress;
    }

    /// <summary>
    /// The same scan limit for a JPEG that another codec (Skia) decodes, counted
    /// from the markers before the decode.
    /// </summary>
    internal static void ThrowIfTooManyScans(byte[] bytes)
    {
        var scans = 0;
        foreach (var (marker, _, _) in DctImageDecoder.MarkerSegments(bytes, acrossScans: true))
        {
            if (marker == 0xDA && ++scans > MaxScans)
                throw TooManyScans();
        }
    }

    private static PdfParseException TooManyScans()
        => new($"DCTDecode image has more than {MaxScans} scans, each a full pass over the image (#2579) -- refused.")
        {
            IsResourceGuard = true,
        };
}
