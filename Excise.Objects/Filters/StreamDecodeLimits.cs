using Excise.Objects.Parsing;

namespace Excise.Objects.Filters;

/// <summary>
/// Shared decompression-bomb guard for filter decoders (ISO 32000-2 §7.4). A
/// crafted stream a few KB in size can expand to gigabytes via FlateDecode or
/// LZWDecode, exhausting memory before any image-dimension or render-time
/// guard would ever see it -- those guards look at the DECODED stream's
/// content, and a stream that never finishes decoding never reaches them
/// (#1408).
///
/// The ceiling is deliberately generous -- far larger than any legitimate
/// single PDF stream (a content stream, an object stream, an image) needs --
/// so it exists only to turn an unbounded allocation into a typed, safely
/// recoverable failure, the same way <see cref="Excise.Objects.Filters.Jbig2.Jbig2Decoder"/> refuses
/// an absurd claimed image size before allocating rather than trying to be
/// exactly right about what "too big" means.
/// </summary>
internal static class StreamDecodeLimits
{
    /// <summary>
    /// 512 MiB. For scale: <c>RenderOptions.DefaultMaxPixelCount</c> (256M
    /// pixels) bounds a decoded BITMAP at roughly this same order of
    /// magnitude; this bounds the decoded STREAM BYTES that feed one.
    /// </summary>
    internal const long MaxDecompressedBytes = 512L * 1024L * 1024L;

    /// <summary>
    /// Throws a <see cref="PdfParseException"/> with <c>IsResourceGuard</c>
    /// set once decoded output crosses <paramref name="maxBytes"/>. Callers
    /// making this check must check this DURING decode, in small increments
    /// -- checking only the final size after fully materializing the output
    /// defeats the guard's entire purpose.
    /// </summary>
    internal static void ThrowIfExceeded(long decodedBytesSoFar, long maxBytes)
    {
        if (decodedBytesSoFar > maxBytes)
        {
            throw new PdfParseException(
                $"Decompressed stream output exceeds the {maxBytes:N0}-byte decode ceiling " +
                "(ISO 32000-2 §7.4) -- refusing to allocate further; this is the signature of " +
                "a decompression bomb, not a legitimate document.")
            {
                IsResourceGuard = true,
            };
        }
    }

    /// <summary>
    /// The image-codec form of the same ceiling (#2104): refuses, BEFORE any
    /// allocation, an image whose declared geometry would decode to more than
    /// <paramref name="maxBytes"/> bytes. Image codecs know their output size up
    /// front (a JPEG SOF, a JPX SIZ, a CCITT /Columns x /Rows, a predictor
    /// row), so they check once instead of during decode. The comparison
    /// divides rather than multiplies: a hostile 65535 x 65535 x 255 must
    /// refuse, not overflow into a small number.
    /// </summary>
    internal static void ThrowIfImageExceeds(string what, long width, long height, long bytesPerPixel, long maxBytes)
    {
        if (width <= 0 || height <= 0 || bytesPerPixel <= 0)
            return;

        var tooBig = width > maxBytes
            || height > maxBytes / width
            || bytesPerPixel > maxBytes / (width * height);
        if (tooBig)
        {
            throw new PdfParseException(
                $"{what} declares {width:N0} x {height:N0} x {bytesPerPixel:N0} bytes, past the " +
                $"{maxBytes:N0}-byte decode ceiling (ISO 32000-2 §7.4) -- refused before allocating; " +
                "this is the signature of a decompression bomb, not a legitimate document.")
            {
                IsResourceGuard = true,
            };
        }
    }

    /// <summary>
    /// True for a ceiling trip. A decoder that turns its own failures into an
    /// empty or partial result must let this one through: a refusal returned as
    /// empty bytes reads downstream as an empty page, and redaction cannot
    /// remove what extraction never saw (#2104).
    /// </summary>
    internal static bool IsResourceGuard(Exception ex)
        => ex is PdfParseException { IsResourceGuard: true };
}
