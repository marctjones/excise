using Excise.Objects.Filters;
using Excise.Rendering.Images.Decoding;

namespace Excise.Rendering;

/// <summary>
/// Image codecs Excise.Core cannot carry itself because it has no JPEG
/// implementation (#1550).
/// </summary>
public static class PdfImageCodecs
{
    /// <summary>
    /// The JPEG codec Reduce File Size uses to decode and re-encode
    /// <c>/DCTDecode</c> images. Managed (Excise.LibJpeg), so it does not touch
    /// SkiaSharp's process-wide native state.
    /// </summary>
    public static IPdfJpegCodec CreateJpegCodec() => LibJpegCodec.Instance;
}
