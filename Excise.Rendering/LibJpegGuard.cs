using BitMiracle.LibJpeg.Classic;
using Excise.Objects.Parsing;
using Excise.Objects.Pictures;

namespace Excise.Rendering;

/// <summary>
/// The limits excise puts around Excise.LibJpeg, whose decoder accepts any number
/// of scans and has no way to cancel (#2579). Every decode with it goes through here.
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
    /// Sets the decompressor up for a bounded, cancellable decode. Call right
    /// before <c>jpeg_start_decompress</c>, which runs every scan of a multi-scan
    /// JPEG before it returns.
    /// </summary>
    internal static void Prepare(jpeg_decompress_struct decompressor, CancellationToken cancellationToken)
    {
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
        var reader = new JpegSegmentReader(bytes);
        while (reader.Read())
        {
            if (reader.Marker == JpegSegmentReader.Sos && ++scans > MaxScans)
                throw TooManyScans();
        }
    }

    private static PdfParseException TooManyScans()
        => new($"DCTDecode image has more than {MaxScans} scans, each a full pass over the image (#2579) -- refused.")
        {
            IsResourceGuard = true,
        };
}
