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
        => Decode(request, out failure, out _);

    /// <param name="reducedForCeiling">#2187: true when the full-size decode
    /// was past the decode ceiling and the image was decoded at a reduced
    /// scale instead, for the caller to report.</param>
    internal static SKBitmap? Decode(
        DctImageDecodeRequest request, out DctDecodeFailure failure, out bool reducedForCeiling)
    {
        failure = DctDecodeFailure.Other;
        reducedForCeiling = false;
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

        var targetDenominator = ChooseScaleDenominator(
            request.SourceWidth,
            request.SourceHeight,
            request.TargetWidth,
            request.TargetHeight);
        var scaleDenominator = outputColorSpace == J_COLOR_SPACE.JCS_CMYK ? 1 : targetDenominator;
        var decompressor = new jpeg_decompress_struct();
        try
        {
            using var input = new MemoryStream(request.Bytes, writable: false);
            decompressor.jpeg_stdio_src(input);
            decompressor.jpeg_read_header(true);
            var fittedDenominator = FitScaleDenominatorToCeiling(
                decompressor, request.Bytes.LongLength, scaleDenominator, targetDenominator, request.MaxDecodedBytes);
            reducedForCeiling = fittedDenominator > scaleDenominator;
            scaleDenominator = fittedDenominator;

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
            // LibJpeg.NET's scaled IDCT (Scale_denom 2/4/8) returns all-zero
            // samples (black RGB, white CMYK; #2222), so the codec always
            // decodes at full scale and the reduction is a box average taken
            // while the scanlines stream past (ReducingScanlineReader): the
            // memory is the reduced output's, never the full image's.
            decompressor.Scale_num = 1;
            decompressor.Scale_denom = 1;

            request.CancellationToken.ThrowIfCancellationRequested();
            decompressor.jpeg_start_decompress();
            if (decompressor.Output_width <= 0 || decompressor.Output_height <= 0)
                return null;

            var reader = new ReducingScanlineReader(decompressor, scaleDenominator, request.CancellationToken);
            var bitmap = outputColorSpace == J_COLOR_SPACE.JCS_CMYK
                ? DecodeCmyk(reader, request, reducedForCeiling)
                : DecodeRgb(reader, request, reducedForCeiling);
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

    /// <summary>
    /// #2187: a valid JPEG past the decode ceiling at full size is decoded at
    /// the largest libjpeg scale (1/2, 1/4, 1/8) whose output fits the same
    /// ceiling, instead of being refused. A denominator that already fits is
    /// returned unchanged, so an image under the ceiling decodes exactly as
    /// before. Still refused at full size, as before #2187:
    /// <list type="bullet">
    /// <item>a multi-scan JPEG (progressive, or non-interleaved):
    /// <c>jpeg_start_decompress</c> allocates its whole-image coefficient
    /// buffers at the SOF's full geometry whatever the output scale;</item>
    /// <item>a JPEG too short to hold the image its SOF declares
    /// (<see cref="CanHoldDeclaredImage"/>): the decompression bomb the ceiling
    /// exists for, which a reduced scale would otherwise decode into a large
    /// fill of invented pixels.</item>
    /// </list>
    /// Throws the typed resource guard when no scale fits. A reduced decode is
    /// never larger than the draw needs (<paramref name="targetDenominator"/>),
    /// which CMYK, otherwise always decoded at full size, honours here too.
    /// </summary>
    private static int FitScaleDenominatorToCeiling(
        jpeg_decompress_struct decompressor, long encodedLength, int preferredDenominator, int targetDenominator, long maxBytes)
    {
        if (FitsCeiling(decompressor.Image_width, decompressor.Image_height, decompressor.Num_components, maxBytes))
            return preferredDenominator;

        if (decompressor.jpeg_has_multiple_scans() ||
            !CanHoldDeclaredImage(encodedLength, decompressor.Image_width, decompressor.Image_height))
        {
            ThrowIfOverDecodeCeiling(decompressor, maxBytes);
            return preferredDenominator;
        }

        int? fitting = FitScaleDenominator(
            decompressor.Image_width, decompressor.Image_height, decompressor.Num_components,
            Math.Max(preferredDenominator, targetDenominator), maxBytes);
        if (fitting is { } denominator)
            return denominator;

        // Even 1/8 is past the ceiling: refuse, naming the full geometry.
        ThrowIfOverDecodeCeiling(decompressor, maxBytes);
        return preferredDenominator;
    }

    /// <summary>
    /// The smallest libjpeg scale denominator, no smaller than
    /// <paramref name="preferredDenominator"/>, whose output
    /// (<c>ceil(width / d) x ceil(height / d) x bytesPerPixel</c>, libjpeg's
    /// own rounding) fits <paramref name="maxBytes"/>; null when none does.
    /// </summary>
    internal static int? FitScaleDenominator(
        long width, long height, long bytesPerPixel, int preferredDenominator, long maxBytes)
    {
        foreach (var denominator in new[] { 1, 2, 4, 8 })
        {
            if (denominator < preferredDenominator)
                continue;

            var scaledWidth = (width + denominator - 1) / denominator;
            var scaledHeight = (height + denominator - 1) / denominator;
            if (FitsCeiling(scaledWidth, scaledHeight, bytesPerPixel, maxBytes))
                return denominator;
        }

        return null;
    }

    /// <summary>
    /// The test <see cref="StreamDecodeLimits.ThrowIfImageExceeds"/> applies,
    /// as a question: divides rather than multiplies, so it cannot overflow.
    /// </summary>
    internal static bool FitsCeiling(long width, long height, long bytesPerPixel, long maxBytes)
    {
        if (width <= 0 || height <= 0 || bytesPerPixel <= 0)
            return true;

        return width <= maxBytes
            && height <= maxBytes / width
            && bytesPerPixel <= maxBytes / (width * height);
    }

    /// <summary>
    /// #2187: whether <paramref name="encodedLength"/> bytes can carry a
    /// Huffman-coded image of the declared geometry at all. Every 8x8 block of
    /// the full-resolution component is coded with at least a DC code and an
    /// end-of-block code, each at least one bit (ISO/IEC 10918-1 F.1.2; a
    /// Huffman code is never shorter), so the stream holds at least
    /// <c>ceil(w/8) x ceil(h/8) / 4</c> bytes. A shorter stream is truncated or
    /// hostile: a decode would invent every pixel it lacks.
    /// </summary>
    internal static bool CanHoldDeclaredImage(long encodedLength, long width, long height)
    {
        var blocks = ((width + 7) / 8) * ((height + 7) / 8);
        return encodedLength >= blocks / 4;
    }

    /// <summary>
    /// True for a JPEG whose decode needs whole-image coefficient buffers
    /// (progressive, or non-interleaved sequential); null when the header
    /// cannot be read as a JPEG. Reads the header only.
    /// </summary>
    internal static bool? HasMultipleScans(byte[] bytes)
    {
        var decompressor = new jpeg_decompress_struct();
        try
        {
            using var input = new MemoryStream(bytes, writable: false);
            decompressor.jpeg_stdio_src(input);
            decompressor.jpeg_read_header(true);
            return decompressor.jpeg_has_multiple_scans();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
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

    private static SKBitmap? DecodeRgb(
        ReducingScanlineReader reader,
        DctImageDecodeRequest request,
        bool reducedForCeiling)
    {
        if (reader.Components != 3)
            return null;

        var width = reader.OutputWidth;
        var bitmap = new SKBitmap(width, reader.OutputHeight, SKColorType.Rgba8888, SKAlphaType.Premul);
        var pixels = SkiaBitmapPixelBuffer.GetWritableSpan(bitmap);
        if (pixels.IsEmpty)
        {
            bitmap.Dispose();
            return null;
        }

        try
        {
            var row = new byte[checked(width * 3)];
            var destination = 0;
            while (reader.ReadRow(row))
            {
                for (var source = 0; source < width * 3;)
                {
                    pixels[destination++] = row[source++];
                    pixels[destination++] = row[source++];
                    pixels[destination++] = row[source++];
                    pixels[destination++] = 255;
                }
            }

            reader.Finish();
            return ResizeToTarget(bitmap, request, reducedForCeiling);
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private static SKBitmap? DecodeCmyk(
        ReducingScanlineReader reader,
        DctImageDecodeRequest request,
        bool reducedForCeiling)
    {
        if (reader.Components != 4 || request.ResolvedColorSpace == null)
            return null;

        var width = reader.OutputWidth;
        var height = reader.OutputHeight;
        var samples = new byte[checked(width * height * 4)];
        var row = new byte[checked(width * 4)];
        var destination = 0;
        while (reader.ReadRow(row))
        {
            Array.Copy(row, 0, samples, destination, row.Length);
            destination += row.Length;
        }

        reader.Finish();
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

        return ResizeToTarget(bitmap, request, reducedForCeiling);
    }

    /// <summary>
    /// Reads a full-scale libjpeg decode one output row at a time, each the
    /// rounded box average of a <c>d x d</c> block of decoded samples (the
    /// last row and column average what remains), so a 1/d decode costs one
    /// full-width scanline and one reduced row of sums. At d = 1 it copies the
    /// scanline unchanged.
    /// </summary>
    private sealed class ReducingScanlineReader
    {
        private readonly jpeg_decompress_struct _decompressor;
        private readonly int _denominator;
        private readonly CancellationToken _cancellationToken;
        private readonly byte[][] _scanline;
        private readonly int[] _sums;

        internal ReducingScanlineReader(jpeg_decompress_struct decompressor, int denominator, CancellationToken cancellationToken)
        {
            _decompressor = decompressor;
            _denominator = Math.Max(1, denominator);
            _cancellationToken = cancellationToken;
            Components = decompressor.Output_components;
            OutputWidth = (decompressor.Output_width + _denominator - 1) / _denominator;
            OutputHeight = (decompressor.Output_height + _denominator - 1) / _denominator;
            _scanline = new[] { new byte[checked(decompressor.Output_width * Components)] };
            _sums = _denominator == 1 ? Array.Empty<int>() : new int[checked(OutputWidth * Components)];
        }

        internal int Components { get; }

        internal int OutputWidth { get; }

        internal int OutputHeight { get; }

        /// <summary>Fills <paramref name="row"/> (OutputWidth x Components); false at the end.</summary>
        internal bool ReadRow(byte[] row)
        {
            if (_decompressor.Output_scanline >= _decompressor.Output_height)
                return false;

            if (_denominator == 1)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                _decompressor.jpeg_read_scanlines(_scanline, 1);
                Array.Copy(_scanline[0], 0, row, 0, row.Length);
                return true;
            }

            Array.Clear(_sums);
            var rows = 0;
            var fullWidth = _decompressor.Output_width;
            while (rows < _denominator && _decompressor.Output_scanline < _decompressor.Output_height)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                _decompressor.jpeg_read_scanlines(_scanline, 1);
                var line = _scanline[0];
                for (var x = 0; x < fullWidth; x++)
                {
                    var sum = (x / _denominator) * Components;
                    var sample = x * Components;
                    for (var c = 0; c < Components; c++)
                        _sums[sum + c] += line[sample + c];
                }
                rows++;
            }

            for (var outX = 0; outX < OutputWidth; outX++)
            {
                var columns = Math.Min(_denominator, fullWidth - outX * _denominator);
                var count = columns * rows;
                for (var c = 0; c < Components; c++)
                {
                    var index = outX * Components + c;
                    row[index] = (byte)((_sums[index] + count / 2) / count);
                }
            }

            return true;
        }

        internal void Finish() => _decompressor.jpeg_finish_decompress();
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

    /// <summary>
    /// Resize to the request's target. A decode the ceiling reduced (#2187) is
    /// never enlarged here into the allocation the ceiling refused: it is kept
    /// at the decoded size and the draw scales it.
    /// </summary>
    private static SKBitmap? ResizeToTarget(SKBitmap bitmap, DctImageDecodeRequest request, bool reducedForCeiling)
    {
        var width = Math.Clamp(request.TargetWidth, 1, request.SourceWidth);
        var height = Math.Clamp(request.TargetHeight, 1, request.SourceHeight);
        return reducedForCeiling
            ? Resize(bitmap, Math.Min(bitmap.Width, width), Math.Min(bitmap.Height, height))
            : Resize(bitmap, width, height);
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
