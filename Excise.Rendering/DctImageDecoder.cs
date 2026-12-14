using BitMiracle.LibJpeg.Classic;
using Excise.Core.ColorSpaces;
using Excise.Core.Filters;
using SkiaSharp;

namespace Excise.Rendering;

/// <summary>
/// Context-free DCT codec policy for PDF color transforms that Skia cannot
/// infer reliably. PDF object resolution and filter selection remain with the
/// render execution layer.
/// </summary>
internal static class DctImageDecoder
{
    internal static int? ResolveColorTransform(
        byte[] data,
        string colorSpace,
        int? decodeParametersColorTransform)
    {
        var normalizedColorSpace = NormalizeColorSpaceName(colorSpace);
        if (TryGetAdobeColorTransform(data, out var markerColorTransform))
        {
            if (normalizedColorSpace == "DeviceCMYK" || markerColorTransform == 0)
                return markerColorTransform;

            if (normalizedColorSpace == "DeviceRGB")
                return null;
        }

        if (decodeParametersColorTransform is { } declaredColorTransform)
            return declaredColorTransform;

        return normalizedColorSpace == "DeviceCMYK" ? 0 : null;
    }

    /// <summary>
    /// Why a <see cref="Decode"/> produced no bitmap — the distinction the
    /// caller needs in order to decide whether a generic Skia decode is a
    /// reasonable second attempt or a way of fabricating content (#1383).
    /// </summary>
    internal enum DctDecodeFailure
    {
        /// <summary>Decoded, or not attempted.</summary>
        None,

        /// <summary>
        /// The JPEG's own SOF component count contradicts the number of
        /// components the image dictionary's <c>/ColorSpace</c> requires. The
        /// file does not describe one image ambiguously — it describes two
        /// incompatible images, and no recovery can pick between them.
        /// </summary>
        ComponentCountContradictsColorSpace,

        /// <summary>Anything else: truncation, an unsupported process, a
        /// codec throw. These stay eligible for the generic decode.</summary>
        Other,
    }

    internal static SKBitmap? Decode(DctImageDecodeRequest request, out DctDecodeFailure failure)
    {
        failure = DctDecodeFailure.Other;
        request.CancellationToken.ThrowIfCancellationRequested();
        if (request.Bytes.Length == 0 ||
            request.SourceWidth <= 0 ||
            request.SourceHeight <= 0 ||
            !TryGetColorSpaces(
                request.ColorSpaceName,
                request.ColorTransform,
                out var inputColorSpace,
                out var outputColorSpace))
        {
            return null;
        }

        var scaleDenominator = outputColorSpace == J_COLOR_SPACE.JCS_CMYK
            ? 1
            : ChooseScaleDenominator(
                request.SourceWidth,
                request.SourceHeight,
                request.TargetWidth,
                request.TargetHeight);
        var decompressor = new jpeg_decompress_struct();
        try
        {
            using var input = new MemoryStream(request.Bytes, writable: false);
            decompressor.jpeg_stdio_src(input);
            decompressor.jpeg_read_header(true);
            ThrowIfOverDecodeCeiling(decompressor, request.MaxDecodedBytes);

            // #1383 — the memory-safety guard, promoted to a REPORTED outcome,
            // and read from the SOF BEFORE the input colour space is forced.
            //
            // pdfium's bug_603518.pdf is the regression fixture for
            // chromium:603518, where pdfium read 4 bytes per pixel out of a
            // 3-byte-per-pixel buffer while recovering from a failed decoder
            // init. Its dictionary says /DeviceCMYK (4 components) and
            // /Width 999 /Height 999; its JPEG says 3 components and
            // 640x63760. Refusing is CORRECT and must stay.
            //
            // What was wrong is what happened next. The contradiction did not
            // surface as the DecodeCmyk component guard at all — assigning
            // Jpeg_color_space = JCS_YCCK to a 3-component JPEG makes libjpeg
            // throw "Bogus JPEG colorspace" first — so the outcome reaching the
            // caller was an ordinary decode failure, and the caller fell
            // through to a generic Skia decode that ignores the dictionary's
            // CMYK claim. Skia filled the truncated scan data with 0x80:
            // 2,414,880 pixels of exactly (128,128,128) at 150 dpi, a flat grey
            // rectangle a reader cannot tell from real content. §7.4.8 defers
            // DCTDecode to ISO/IEC 10918 and prescribes no recovery, and
            // notably §7.4.9 resolves this precedence question for JPXDecode
            // (a present /ColorSpace wins) while no equivalent clause exists
            // here — so the file is non-conformant and a conforming reader may
            // reject the image, which is now what excise does.
            //
            // ⚠️ NARROWED TO THE CMYK DIRECTION ON PURPOSE. A /DeviceCMYK
            // dictionary over a JPEG with fewer than 4 components cannot be
            // reconciled: any recovery must invent a channel. The mirror case
            // — a /DeviceRGB dictionary over a 1-component GRAYSCALE JPEG — is
            // common, benign, and decoded correctly by the generic path, so it
            // deliberately still gets its second attempt. Widening this to "any
            // component-count mismatch", or to "any decode failure", would
            // start silently dropping recoverable images: the dangerous
            // direction, and the one this issue's acceptance calls out.
            if (outputColorSpace == J_COLOR_SPACE.JCS_CMYK &&
                decompressor.Num_components != 4)
            {
                failure = DctDecodeFailure.ComponentCountContradictsColorSpace;
                return null;
            }

            decompressor.Jpeg_color_space = inputColorSpace;
            decompressor.Out_color_space = outputColorSpace;
            decompressor.Scale_num = 1;
            decompressor.Scale_denom = scaleDenominator;

            request.CancellationToken.ThrowIfCancellationRequested();
            decompressor.jpeg_start_decompress();
            var width = decompressor.Output_width;
            var height = decompressor.Output_height;
            if (width <= 0 || height <= 0)
                return null;

            var bitmap = outputColorSpace == J_COLOR_SPACE.JCS_CMYK
                ? DecodeCmyk(decompressor, width, height, request)
                : DecodeRgb(decompressor, width, height, request);
            if (bitmap != null)
                failure = DctDecodeFailure.None;
            return bitmap;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !StreamDecodeLimits.IsResourceGuard(ex))
        {
            // #1679: a JPEG that cannot be decoded is refused (and stays eligible
            // for the generic decode); an out-of-memory must not be laundered
            // into that path, which would draw a different picture.
            return null;
        }
        finally
        {
            try
            {
                decompressor.jpeg_destroy();
            }
            catch
            {
                // Malformed JPEG data can also make native cleanup fail.
            }
        }
    }

    /// <summary>
    /// #2182 — a DCTDecode image whose <c>/ColorSpace</c> is Indexed. DCTDecode
    /// is a filter (§7.4.8): its output is a byte stream, and the image
    /// dictionary interprets that stream, so each 8-bit sample of an Indexed
    /// image is an index into the lookup table (§8.6.6.3). The decoded bytes
    /// therefore go through the palette, never through Skia's generic decode,
    /// which paints the JPEG's own luminance or RGB and ignores the table.
    /// A JPEG with more components than the dictionary declares is read the
    /// same way: its interleaved output is consumed byte by byte as indices.
    /// mutool, Ghostscript and pdftocairo all do exactly that.
    /// Decoded at full scale: index values must not be filtered.
    /// </summary>
    internal static SKBitmap? DecodeIndexed(DctIndexedDecodeRequest request)
    {
        request.CancellationToken.ThrowIfCancellationRequested();
        if (request.Bytes.Length == 0 ||
            request.SourceWidth <= 0 ||
            request.SourceHeight <= 0 ||
            request.ColorSpace.Type != PdfColorSpaceType.Indexed)
        {
            return null;
        }

        // #2104: the sample buffer below is sized from the DICTIONARY's /Width
        // and /Height, which a 1x1 JPEG does not bound.
        StreamDecodeLimits.ThrowIfImageExceeds(
            "DCTDecode Indexed image", request.SourceWidth, request.SourceHeight, 1, StreamDecodeLimits.MaxDecompressedBytes);

        var decompressor = new jpeg_decompress_struct();
        try
        {
            using var input = new MemoryStream(request.Bytes, writable: false);
            decompressor.jpeg_stdio_src(input);
            decompressor.jpeg_read_header(true);
            ThrowIfOverDecodeCeiling(decompressor, StreamDecodeLimits.MaxDecompressedBytes);

            // libjpeg's defaults already follow the JFIF / Adobe markers. A
            // declared /DecodeParms /ColorTransform governs only when the
            // Adobe marker is absent, as for the other DCT paths.
            if (decompressor.Num_components == 3 &&
                !TryGetAdobeColorTransform(request.Bytes, out _) &&
                request.DecodeParametersColorTransform is { } declared)
            {
                decompressor.Jpeg_color_space = declared == 0
                    ? J_COLOR_SPACE.JCS_RGB
                    : J_COLOR_SPACE.JCS_YCbCr;
                decompressor.Out_color_space = J_COLOR_SPACE.JCS_RGB;
            }

            decompressor.Scale_num = 1;
            decompressor.Scale_denom = 1;
            request.CancellationToken.ThrowIfCancellationRequested();
            decompressor.jpeg_start_decompress();
            var rowBytes = checked(decompressor.Output_width * decompressor.Output_components);
            if (rowBytes <= 0)
                return null;

            // Only the first Width x Height bytes are samples; stop reading
            // once they are in hand.
            var needed = checked(request.SourceWidth * request.SourceHeight);
            var samples = new byte[needed];
            var scanline = new[] { new byte[rowBytes] };
            var written = 0;
            while (written < needed &&
                   decompressor.Output_scanline < decompressor.Output_height)
            {
                request.CancellationToken.ThrowIfCancellationRequested();
                decompressor.jpeg_read_scanlines(scanline, 1);
                var count = Math.Min(rowBytes, needed - written);
                Array.Copy(scanline[0], 0, samples, written, count);
                written += count;
            }

            if (written < needed)
                Array.Resize(ref samples, written);

            return RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
                samples,
                request.SourceWidth,
                request.SourceHeight,
                8,
                request.ColorSpace,
                1,
                request.DecodeArray,
                request.ColorKeyMask,
                request.CancellationToken,
                request.TargetWidth,
                request.TargetHeight));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !StreamDecodeLimits.IsResourceGuard(ex))
        {
            return null;
        }
        finally
        {
            try
            {
                decompressor.jpeg_destroy();
            }
            catch
            {
                // Malformed JPEG data can also make native cleanup fail.
            }
        }
    }

    /// <summary>
    /// #2104: the decompression-bomb ceiling for DCTDecode, applied to the
    /// JPEG's own SOF geometry (width x height x components, the filter's
    /// decoded byte count) right after the header is read and BEFORE
    /// <c>jpeg_start_decompress</c>, which allocates a progressive JPEG's
    /// whole-image coefficient buffers. The SOF is untrusted: a 200-byte JPEG
    /// can declare 65535 x 65535 x 4. Throws the typed resource guard, which
    /// the decode paths let through so the renderer can report it rather than
    /// retry the same bytes through Skia's generic decode.
    /// </summary>
    private static void ThrowIfOverDecodeCeiling(jpeg_decompress_struct decompressor, long maxBytes)
        => StreamDecodeLimits.ThrowIfImageExceeds(
            "DCTDecode image",
            decompressor.Image_width,
            decompressor.Image_height,
            decompressor.Num_components,
            maxBytes);

    private static SKBitmap? DecodeRgb(
        jpeg_decompress_struct decompressor,
        int width,
        int height,
        DctImageDecodeRequest request)
    {
        if (decompressor.Output_components != 3)
            return null;

        var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var pixels = SkiaBitmapPixelBuffer.GetWritableSpan(bitmap);
        if (pixels.IsEmpty)
        {
            bitmap.Dispose();
            return null;
        }

        try
        {
            var scanline = new[] { new byte[checked(width * decompressor.Output_components)] };
            var destination = 0;
            while (decompressor.Output_scanline < decompressor.Output_height)
            {
                request.CancellationToken.ThrowIfCancellationRequested();
                decompressor.jpeg_read_scanlines(scanline, 1);
                var row = scanline[0];
                for (var source = 0; source < width * 3;)
                {
                    pixels[destination++] = row[source++];
                    pixels[destination++] = row[source++];
                    pixels[destination++] = row[source++];
                    pixels[destination++] = 255;
                }
            }

            decompressor.jpeg_finish_decompress();
            return Resize(
                bitmap,
                Math.Clamp(request.TargetWidth, 1, request.SourceWidth),
                Math.Clamp(request.TargetHeight, 1, request.SourceHeight));
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private static SKBitmap? DecodeCmyk(
        jpeg_decompress_struct decompressor,
        int width,
        int height,
        DctImageDecodeRequest request)
    {
        if (decompressor.Output_components != 4 || request.ResolvedColorSpace == null)
            return null;

        var samples = new byte[checked(width * height * 4)];
        var scanline = new[] { new byte[checked(width * decompressor.Output_components)] };
        var destination = 0;
        while (decompressor.Output_scanline < decompressor.Output_height)
        {
            request.CancellationToken.ThrowIfCancellationRequested();
            decompressor.jpeg_read_scanlines(scanline, 1);
            var row = scanline[0];
            Array.Copy(row, 0, samples, destination, width * 4);
            destination += width * 4;
        }

        decompressor.jpeg_finish_decompress();
        var bitmap = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            samples,
            width,
            height,
            8,
            request.ResolvedColorSpace,
            request.ResolvedColorSpace.Components,
            request.DecodeArray,
            request.ColorKeyMask,
            request.CancellationToken));
        if (bitmap == null)
            return null;

        return Resize(
            bitmap,
            Math.Clamp(request.TargetWidth, 1, request.SourceWidth),
            Math.Clamp(request.TargetHeight, 1, request.SourceHeight));
    }

    private static bool TryGetColorSpaces(
        string colorSpace,
        int colorTransform,
        out J_COLOR_SPACE inputColorSpace,
        out J_COLOR_SPACE outputColorSpace)
    {
        inputColorSpace = J_COLOR_SPACE.JCS_UNKNOWN;
        outputColorSpace = J_COLOR_SPACE.JCS_UNKNOWN;
        switch (NormalizeColorSpaceName(colorSpace))
        {
            case "DeviceRGB":
                inputColorSpace = colorTransform == 0
                    ? J_COLOR_SPACE.JCS_RGB
                    : J_COLOR_SPACE.JCS_YCbCr;
                outputColorSpace = J_COLOR_SPACE.JCS_RGB;
                return true;
            case "DeviceCMYK":
                inputColorSpace = colorTransform == 0
                    ? J_COLOR_SPACE.JCS_CMYK
                    : J_COLOR_SPACE.JCS_YCCK;
                outputColorSpace = J_COLOR_SPACE.JCS_CMYK;
                return true;
            default:
                return false;
        }
    }

    private static bool TryGetAdobeColorTransform(byte[] data, out int colorTransform)
    {
        colorTransform = 0;
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
            return false;

        var offset = 2;
        while (offset + 3 < data.Length)
        {
            if (data[offset] != 0xFF)
            {
                offset++;
                continue;
            }

            while (offset < data.Length && data[offset] == 0xFF)
                offset++;
            if (offset >= data.Length)
                return false;

            var marker = data[offset++];
            if (marker == 0xDA || marker == 0xD9)
                return false;
            if (marker == 0x01 || marker is >= 0xD0 and <= 0xD7)
                continue;
            if (offset + 1 >= data.Length)
                return false;

            var segmentLength = (data[offset] << 8) | data[offset + 1];
            if (segmentLength < 2)
                return false;
            var payloadOffset = offset + 2;
            var nextOffset = offset + segmentLength;
            if (nextOffset > data.Length)
                return false;

            if (marker == 0xEE &&
                segmentLength >= 14 &&
                data[payloadOffset] == (byte)'A' &&
                data[payloadOffset + 1] == (byte)'d' &&
                data[payloadOffset + 2] == (byte)'o' &&
                data[payloadOffset + 3] == (byte)'b' &&
                data[payloadOffset + 4] == (byte)'e')
            {
                colorTransform = data[payloadOffset + 11] switch
                {
                    0 => 0,
                    1 => 1,
                    2 => 1,
                    _ => -1
                };
                return colorTransform >= 0;
            }

            offset = nextOffset;
        }

        return false;
    }

    private static string NormalizeColorSpaceName(string colorSpace)
        => colorSpace switch
        {
            "RGB" => "DeviceRGB",
            "CMYK" => "DeviceCMYK",
            _ => colorSpace
        };

    private static int ChooseScaleDenominator(
        int sourceWidth,
        int sourceHeight,
        int targetWidth,
        int targetHeight)
    {
        foreach (var denominator in new[] { 8, 4, 2 })
        {
            if ((sourceWidth + denominator - 1) / denominator >= targetWidth &&
                (sourceHeight + denominator - 1) / denominator >= targetHeight)
            {
                return denominator;
            }
        }

        return 1;
    }

    private static SKBitmap? Resize(SKBitmap bitmap, int targetWidth, int targetHeight)
    {
        if (bitmap.Width == targetWidth && bitmap.Height == targetHeight)
            return bitmap;

        try
        {
            return bitmap.Resize(
                new SKImageInfo(
                    targetWidth,
                    targetHeight,
                    SKColorType.Rgba8888,
                    SKAlphaType.Premul),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        finally
        {
            bitmap.Dispose();
        }
    }
}

internal readonly record struct DctImageDecodeRequest(
    byte[] Bytes,
    int SourceWidth,
    int SourceHeight,
    int TargetWidth,
    int TargetHeight,
    string ColorSpaceName,
    int ColorTransform,
    PdfColorSpace? ResolvedColorSpace,
    double[]? DecodeArray,
    int[]? ColorKeyMask,
    CancellationToken CancellationToken,
    long MaxDecodedBytes = StreamDecodeLimits.MaxDecompressedBytes);

internal readonly record struct DctIndexedDecodeRequest(
    byte[] Bytes,
    int SourceWidth,
    int SourceHeight,
    int TargetWidth,
    int TargetHeight,
    PdfColorSpace ColorSpace,
    int? DecodeParametersColorTransform,
    double[]? DecodeArray,
    int[]? ColorKeyMask,
    CancellationToken CancellationToken);
