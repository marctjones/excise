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

        /// <summary>
        /// #2580: a valid JPEG that LibJpeg.NET decodes to a wrong picture
        /// (<see cref="LibJpegGuard.UnsupportedReason"/>), so it was not asked to.
        /// </summary>
        UnsupportedByLibrary,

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
                decompressor, request.Bytes, scaleDenominator, targetDenominator, request.MaxDecodedBytes);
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

            if (LibJpegGuard.UnsupportedReason(decompressor, request.Bytes) != null)
            {
                failure = DctDecodeFailure.UnsupportedByLibrary;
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
            LibJpegGuard.Prepare(decompressor, request.CancellationToken);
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
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex) && !StreamDecodeLimits.IsResourceGuard(ex))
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
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
            {
                // Malformed JPEG data can also make native cleanup fail.
            }
        }
    }

    /// <summary>
    /// Whether a DCTDecode image in <paramref name="colorSpace"/> must be read
    /// as raw component samples and interpreted by the colour space
    /// (<see cref="DecodeColorantSamples"/>) rather than drawn as the JPEG's
    /// own RGB, grey or CMYK.
    /// </summary>
    internal static bool NeedsColorantSampleDecode(PdfColorSpace colorSpace)
        => colorSpace.Type is PdfColorSpaceType.Indexed or PdfColorSpaceType.Separation or PdfColorSpaceType.DeviceN;

    /// <summary>
    /// A grey or RGB JPEG decoded to a bitmap (by Skia or by excise's libjpeg RGB
    /// path) still holds component samples: DCTDecode is a filter (§7.4.8). They are
    /// read through the image dictionary as a Flate image's are, by the same code:
    /// <c>/Decode</c> (§8.9.5.2, #2283), the <c>/Mask</c> colour key (§8.9.6.4) and
    /// the <c>/ColorSpace</c> (ICCBased, CalGray, CalRGB, Lab: #2269, #2281). Only a
    /// DeviceGray or DeviceRGB image with the default <c>/Decode</c> and no colour
    /// key is already the colour drawn, and is returned as it is. CMYK and the
    /// colorant spaces are interpreted on their own decode paths; any other
    /// component count is returned unchanged. The caller owns whichever bitmap
    /// comes back; <paramref name="decoded"/> is disposed when it is replaced.
    /// </summary>
    internal static SKBitmap InterpretDecodedSamples(
        SKBitmap decoded,
        PdfColorSpace colorSpace,
        double[]? decodeArray,
        int[]? colorKeyMask,
        CancellationToken cancellationToken)
    {
        var components = colorSpace.Components;
        if (components is not (1 or 3) || NeedsColorantSampleDecode(colorSpace))
            return decoded;

        if (colorSpace.Type is PdfColorSpaceType.DeviceGray or PdfColorSpaceType.DeviceRGB &&
            colorKeyMask == null &&
            IsDefaultDecode(decodeArray, components))
        {
            return decoded;
        }

        // #2310: an opaque decode converts in place, byte-identically, instead
        // of copying the samples out into a second full-size bitmap.
        if (decodeArray == null && colorKeyMask == null &&
            RawSampleImageDecoder.TryInterpretOpaqueInPlace(decoded, colorSpace, components, cancellationToken))
        {
            return decoded;
        }

        var samples = ReadSamples(decoded, components);
        if (samples == null)
            return decoded;

        var interpreted = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            samples,
            decoded.Width,
            decoded.Height,
            8,
            colorSpace,
            components,
            decodeArray,
            colorKeyMask,
            cancellationToken));
        if (interpreted == null)
            return decoded;

        decoded.Dispose();
        return interpreted;
    }

    private static bool IsDefaultDecode(double[]? decodeArray, int components)
    {
        if (decodeArray == null)
            return true;
        if (decodeArray.Length < components * 2)
            return false;
        for (var i = 0; i < components; i++)
        {
            if (decodeArray[2 * i] != 0 || decodeArray[(2 * i) + 1] != 1)
                return false;
        }

        return true;
    }

    /// <summary>
    /// The decoded bitmap's samples, one byte per component: grey from the red
    /// channel, RGB in order. A decoded JPEG is opaque; a partly transparent pixel
    /// is unpremultiplied all the same.
    /// </summary>
    private static byte[]? ReadSamples(SKBitmap decoded, int components)
    {
        SKBitmap? copy = null;
        var source = decoded;
        if (source.ColorType is not (SKColorType.Rgba8888 or SKColorType.Bgra8888))
        {
            copy = source.Copy(SKColorType.Rgba8888);
            if (copy == null)
                return null;
            source = copy;
        }

        try
        {
            var pixels = SkiaBitmapPixelBuffer.GetWritableSpan(source);
            if (pixels.IsEmpty)
                return null;

            var redOffset = source.ColorType == SKColorType.Rgba8888 ? 0 : 2;
            var premultiplied = source.AlphaType == SKAlphaType.Premul;
            var width = source.Width;
            var height = source.Height;
            var rowBytes = source.RowBytes;
            var samples = new byte[checked(width * height * components)];
            var destination = 0;
            for (var y = 0; y < height; y++)
            {
                var row = pixels.Slice(y * rowBytes, width * 4);
                for (var x = 0; x < width; x++)
                {
                    var pixel = row.Slice(x * 4, 4);
                    var alpha = pixel[3];
                    byte red = pixel[redOffset], green = pixel[1], blue = pixel[2 - redOffset];
                    if (premultiplied && alpha is not (0 or 255))
                    {
                        red = (byte)Math.Min(255, ((red * 255) + (alpha / 2)) / alpha);
                        green = (byte)Math.Min(255, ((green * 255) + (alpha / 2)) / alpha);
                        blue = (byte)Math.Min(255, ((blue * 255) + (alpha / 2)) / alpha);
                    }

                    samples[destination++] = red;
                    if (components == 3)
                    {
                        samples[destination++] = green;
                        samples[destination++] = blue;
                    }
                }
            }

            return samples;
        }
        finally
        {
            copy?.Dispose();
        }
    }

    /// <summary>
    /// A DCTDecode image whose <c>/ColorSpace</c> is Indexed (#2182),
    /// Separation or DeviceN (#2223). DCTDecode is a filter (§7.4.8): its
    /// output is a byte stream of component samples, and the image dictionary
    /// interprets that stream like any other image's: an Indexed sample is an
    /// index into the lookup table (§8.6.6.3), a Separation or DeviceN sample
    /// is a colorant tint that goes through the tint transform to the
    /// alternate space (§8.6.6.4, §8.6.6.5). The decoded bytes therefore go
    /// through <see cref="RawSampleImageDecoder"/>, never through Skia's
    /// generic decode, which paints the JPEG's own components as RGB or grey.
    /// <para>The colour transform is the filter's (§7.4.8 Table 13): the
    /// Adobe APP14 marker, else a declared <c>/ColorTransform</c>, else
    /// libjpeg's default (YCbCr for three components). <c>/Decode</c> and
    /// colour-key <c>/Mask</c> apply to the samples as for a Flate image.</para>
    /// <para>A JPEG with MORE components than the colour space is read as a
    /// byte stream: its interleaved output is consumed byte by byte as
    /// samples (visible as stripes). mutool, Ghostscript and pdftocairo all do
    /// that for Indexed; Ghostscript and pdftocairo for Separation. A JPEG
    /// with FEWER components cannot fill the image: Ghostscript and
    /// pdftocairo draw nothing, and so does excise, reporting it (#1383).</para>
    /// <para>Past the decode ceiling (#2225), a JPEG whose own geometry and
    /// component count match the dictionary decodes at a reduced scale as
    /// <see cref="Decode"/> does: point-sampled for Indexed (indices must not
    /// be averaged), box-averaged otherwise.</para>
    /// </summary>
    internal static SKBitmap? DecodeColorantSamples(
        DctColorantDecodeRequest request, out DctDecodeFailure failure, out bool reducedForCeiling)
    {
        failure = DctDecodeFailure.Other;
        reducedForCeiling = false;
        request.CancellationToken.ThrowIfCancellationRequested();
        var colorSpace = request.ColorSpace;
        var components = colorSpace.Components;
        if (request.Bytes.Length == 0 ||
            request.SourceWidth <= 0 ||
            request.SourceHeight <= 0 ||
            components <= 0 ||
            !NeedsColorantSampleDecode(colorSpace))
        {
            return null;
        }

        var maxBytes = request.MaxDecodedBytes;
        var decompressor = new jpeg_decompress_struct();
        try
        {
            using var input = new MemoryStream(request.Bytes, writable: false);
            decompressor.jpeg_stdio_src(input);
            decompressor.jpeg_read_header(true);

            if (decompressor.Num_components < components)
            {
                failure = DctDecodeFailure.ComponentCountContradictsColorSpace;
                return null;
            }

            // #2104: the full-scale sample buffer below is sized from the
            // DICTIONARY's /Width and /Height, which a 1x1 JPEG does not
            // bound, and the decode allocates the SOF's geometry.
            var denominator = 1;
            if (!FitsCeiling(request.SourceWidth, request.SourceHeight, components, maxBytes) ||
                !FitsCeiling(decompressor.Image_width, decompressor.Image_height, decompressor.Num_components, maxBytes) ||
                (decompressor.jpeg_has_multiple_scans() && CoefficientBufferBytes(decompressor) > maxBytes))
            {
                var aligned = decompressor.Image_width == request.SourceWidth &&
                              decompressor.Image_height == request.SourceHeight &&
                              decompressor.Num_components == components;
                if (!aligned)
                {
                    StreamDecodeLimits.ThrowIfImageExceeds(
                        "DCTDecode image", request.SourceWidth, request.SourceHeight, components, maxBytes);
                    ThrowIfOverDecodeCeiling(decompressor, maxBytes);
                }

                var targetDenominator = ChooseScaleDenominator(
                    request.SourceWidth, request.SourceHeight, request.TargetWidth, request.TargetHeight);
                denominator = FitScaleDenominatorToCeiling(
                    decompressor, request.Bytes, 1, targetDenominator, maxBytes);
                reducedForCeiling = denominator > 1;
            }
            else if (colorSpace.Type != PdfColorSpaceType.Indexed &&
                     request.ColorKeyMask == null &&
                     decompressor.Image_width == request.SourceWidth &&
                     decompressor.Image_height == request.SourceHeight &&
                     decompressor.Num_components == components)
            {
                // #2307: a Separation or DeviceN JPEG drawn smaller than its
                // pixel size is box-averaged to the deepest 1/2, 1/4 or 1/8 that
                // still covers the draw while the scanlines stream past, instead
                // of buffering every full-size sample and reducing after. The
                // tints are averaged before the tint transform, as the reduction
                // below averages raw samples (#2306). Indexed stays full-size:
                // an index cannot be averaged. So does a colour-keyed image: the
                // /Mask ranges test each source sample, and an average of keyed
                // and unkeyed tints could land on either side.
                denominator = ChooseScaleDenominator(
                    request.SourceWidth, request.SourceHeight, request.TargetWidth, request.TargetHeight);
            }

            // libjpeg's defaults already follow the JFIF / Adobe markers. A
            // declared /DecodeParms /ColorTransform governs only when the
            // Adobe marker is absent, as for the other DCT paths.
            if (!TryGetAdobeColorTransform(request.Bytes, out _) &&
                request.DecodeParametersColorTransform is { } declared)
            {
                if (decompressor.Num_components == 3)
                {
                    decompressor.Jpeg_color_space = declared == 0 ? J_COLOR_SPACE.JCS_RGB : J_COLOR_SPACE.JCS_YCbCr;
                    decompressor.Out_color_space = J_COLOR_SPACE.JCS_RGB;
                }
                else if (decompressor.Num_components == 4)
                {
                    decompressor.Jpeg_color_space = declared == 0 ? J_COLOR_SPACE.JCS_CMYK : J_COLOR_SPACE.JCS_YCCK;
                    decompressor.Out_color_space = J_COLOR_SPACE.JCS_CMYK;
                }
            }

            if (decompressor.jpeg_has_multiple_scans())
                LibJpegGuard.ThrowIfTooManyScans(request.Bytes);

            // #2307: a one-component JPEG's samples need no colour transform,
            // so libjpeg-turbo (through Skia) decodes them natively instead of
            // LibJpeg.NET running the IDCT in managed code: at 1/d with its
            // scaled IDCT (LibJpeg.NET's own returns zeros, #2222), and at full
            // size too (#2517), where both run the same integer IDCT and give
            // the same bytes, about four times faster. The tints are still
            // averaged before the tint transform. An Indexed image is only ever
            // read at full size here: an index cannot be averaged. Anything
            // Skia cannot decode to grey takes the libjpeg path below.
            var gray = !reducedForCeiling && components == 1 &&
                       decompressor.Num_components == 1 &&
                       (denominator == 1 || colorSpace.Type != PdfColorSpaceType.Indexed)
                ? EncodedImageDecoder.DecodeGraySamplesAtScale(
                    request.Bytes, request.SourceWidth, request.SourceHeight, denominator)
                : null;

            var rowBytes = 0;
            if (gray == null)
            {
                if (LibJpegGuard.UnsupportedReason(decompressor, request.Bytes) != null)
                {
                    failure = DctDecodeFailure.UnsupportedByLibrary;
                    return null;
                }

                decompressor.Scale_num = 1;
                decompressor.Scale_denom = 1;
                request.CancellationToken.ThrowIfCancellationRequested();
                LibJpegGuard.Prepare(decompressor, request.CancellationToken);
                decompressor.jpeg_start_decompress();
                rowBytes = checked(decompressor.Output_width * decompressor.Output_components);
                if (rowBytes <= 0)
                    return null;
            }

            byte[] samples;
            int width;
            int height;
            if (gray is { } reduced)
            {
                (samples, width, height) = reduced;
            }
            else if (denominator == 1)
            {
                (width, height) = (request.SourceWidth, request.SourceHeight);
                samples = ReadSampleStream(decompressor, rowBytes, checked(width * height * components), request.CancellationToken);
            }
            else
            {
                var reader = new ReducingScanlineReader(
                    decompressor, denominator, request.CancellationToken,
                    pointSample: colorSpace.Type == PdfColorSpaceType.Indexed);
                (width, height) = (reader.OutputWidth, reader.OutputHeight);
                samples = new byte[checked(width * height * components)];
                var row = new byte[checked(width * components)];
                var destination = 0;
                while (reader.ReadRow(row))
                {
                    Array.Copy(row, 0, samples, destination, row.Length);
                    destination += row.Length;
                }

                reader.Finish();
            }

            var bitmap = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
                samples,
                width,
                height,
                8,
                colorSpace,
                components,
                request.DecodeArray,
                request.ColorKeyMask,
                request.CancellationToken,
                reducedForCeiling ? Math.Min(width, request.TargetWidth) : request.TargetWidth,
                reducedForCeiling ? Math.Min(height, request.TargetHeight) : request.TargetHeight,
                reducedForCeiling ? null : request.TargetWindow));
            if (bitmap != null)
                failure = DctDecodeFailure.None;
            return bitmap;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex) && !StreamDecodeLimits.IsResourceGuard(ex))
        {
            return null;
        }
        finally
        {
            try
            {
                decompressor.jpeg_destroy();
            }
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
            {
                // Malformed JPEG data can also make native cleanup fail.
            }
        }
    }

    /// <summary>
    /// The decoded byte stream, read sequentially: only the first
    /// <paramref name="needed"/> bytes are samples, and reading stops once
    /// they are in hand. A short stream returns what it held.
    /// </summary>
    private static byte[] ReadSampleStream(
        jpeg_decompress_struct decompressor, int rowBytes, int needed, CancellationToken cancellationToken)
    {
        var samples = new byte[needed];
        var scanline = new[] { new byte[rowBytes] };
        var written = 0;
        while (written < needed &&
               decompressor.Output_scanline < decompressor.Output_height)
        {
            cancellationToken.ThrowIfCancellationRequested();
            decompressor.jpeg_read_scanlines(scanline, 1);
            var count = Math.Min(rowBytes, needed - written);
            Array.Copy(scanline[0], 0, samples, written, count);
            written += count;
        }

        if (written < needed)
            Array.Resize(ref samples, written);
        return samples;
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
    /// <para>#2225: a multi-scan or arithmetic-coded JPEG that would otherwise
    /// fit at 1/8 is refused with <see cref="UnreducibleReason"/> set, so the
    /// renderer can draw a placeholder instead of nothing.</para>
    /// </summary>
    private static int FitScaleDenominatorToCeiling(
        jpeg_decompress_struct decompressor, byte[] bytes, int preferredDenominator, int targetDenominator, long maxBytes)
    {
        var multiScan = decompressor.jpeg_has_multiple_scans();
        var coefficientBytes = multiScan ? CoefficientBufferBytes(decompressor) : 0;
        if (FitsCeiling(decompressor.Image_width, decompressor.Image_height, decompressor.Num_components, maxBytes))
        {
            ThrowIfImplausibleCoefficientBuffers(
                "DCTDecode image", bytes, coefficientBytes, decompressor.Image_width, decompressor.Image_height,
                decompressor.Num_components, maxBytes);
            return preferredDenominator;
        }

        ThrowIfUnreducible(
            "DCTDecode image",
            bytes,
            multiScan,
            coefficientBytes,
            decompressor.Image_width,
            decompressor.Image_height,
            decompressor.Num_components,
            maxBytes);

        if (!CanHoldDeclaredImage(bytes.LongLength, decompressor.Image_width, decompressor.Image_height))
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
    internal static bool CanHoldDeclaredImage(long encodedLength, long width, long height, int minimumBitsPerBlock = 2)
    {
        var blocks = ((width + 7) / 8) * ((height + 7) / 8);
        return encodedLength >= blocks * minimumBitsPerBlock / 8;
    }

    private const string UnreducibleKey = "Excise.Rendering.DctImageDecoder.Unreducible";

    /// <summary>
    /// #2225: past the decode ceiling, the two kinds of JPEG neither codec can
    /// decode at a reduced cost are refused here, and the refusal (the typed
    /// resource guard, as before) carries the reason so the renderer draws a
    /// placeholder in the image's place instead of nothing:
    /// <list type="bullet">
    /// <item><b>multi-scan</b> (progressive or non-interleaved): the decoder
    /// holds whole-image coefficient buffers, two bytes per sample at full
    /// resolution whatever the output scale. For 4:2:0 YCbCr that is the full
    /// output's own byte count, so an image past the ceiling at full size is
    /// past it in coefficients too; a DC-only decoder would be needed.</item>
    /// <item><b>arithmetic-coded</b>: no bits-per-block floor bounds the
    /// encoded length (<see cref="CanHoldDeclaredImage"/> holds only for
    /// Huffman coding), so a tiny stream can declare 65535 x 65535 and a
    /// reduced decode would spend minutes inventing it.</item>
    /// </list>
    /// Only when the image would fit at 1/8 and, for Huffman multi-scan, the
    /// stream is long enough to hold one bit per block (a progressive DC scan
    /// codes each block with at least one bit). Anything else past the
    /// ceiling stays a plain refusal: a bomb draws nothing.
    /// Returns when neither applies.
    /// </summary>
    internal static void ThrowIfUnreducible(
        string what, byte[] bytes, bool multiScan, long coefficientBytes, long width, long height, long bytesPerPixel, long maxBytes)
    {
        var arithmetic = IsArithmeticCoded(bytes);
        if (!multiScan && !arithmetic)
            return;

        var refusal = CeilingRefusal(what, width, height, bytesPerPixel, coefficientBytes, maxBytes);
        var plausible = arithmetic || CanHoldDeclaredImage(bytes.LongLength, width, height, minimumBitsPerBlock: 1);
        if (plausible && FitScaleDenominator(width, height, bytesPerPixel, 8, maxBytes) != null)
            refusal.Data[UnreducibleKey] = arithmetic ? "arithmetic-coded" : "progressive or multi-scan";
        throw refusal;
    }

    /// <summary>
    /// The typed resource guard for an image past the ceiling either in its
    /// decoded output or, for a multi-scan JPEG, in its coefficient buffers.
    /// </summary>
    private static Excise.Core.Parsing.PdfParseException CeilingRefusal(
        string what, long width, long height, long bytesPerPixel, long coefficientBytes, long maxBytes)
    {
        try
        {
            StreamDecodeLimits.ThrowIfImageExceeds(what, width, height, bytesPerPixel, maxBytes);
        }
        catch (Excise.Core.Parsing.PdfParseException ex) when (ex.IsResourceGuard)
        {
            return ex;
        }

        return new Excise.Core.Parsing.PdfParseException(
            $"{what} declares {width:N0} x {height:N0}, whose multi-scan decode needs {coefficientBytes:N0} bytes " +
            $"of whole-image coefficient buffers, past the {maxBytes:N0}-byte decode ceiling (ISO 32000-2 §7.4) " +
            "-- refused before allocating.")
        {
            IsResourceGuard = true,
        };
    }

    /// <summary>Bytes per 8 x 8 coefficient block in LibJpeg.NET and in Skia's libjpeg-turbo.</summary>
    internal const int LibJpegBytesPerBlock = 192, SkiaBytesPerBlock = 128;

    /// <summary>
    /// The whole-image coefficient buffers a multi-scan decode allocates in
    /// <c>jpeg_start_decompress</c>, whatever the output scale: for each
    /// component, its blocks (rounded up to whole MCUs) x 64 coefficients x
    /// 2 bytes. Measured: a 14000 x 14000 4:2:0 progressive JPEG (588 MB by
    /// this count) peaks at 690 MB RSS through Skia's 1/8 decode.
    /// <para>LibJpeg.NET holds each block as its own object with its own array,
    /// about half as much again (#2582: 196 MB allocated where 2 bytes a
    /// coefficient gives 128 MB), so its decodes count
    /// <see cref="LibJpegBytesPerBlock"/>.</para>
    /// </summary>
    internal static long CoefficientBufferBytes(
        jpeg_decompress_struct decompressor, int bytesPerBlock = LibJpegBytesPerBlock)
    {
        var components = decompressor.Comp_info;
        if (components == null || components.Length == 0)
            return 0;

        int maxH = 1, maxV = 1;
        for (var c = 0; c < decompressor.Num_components; c++)
        {
            maxH = Math.Max(maxH, components[c].H_samp_factor);
            maxV = Math.Max(maxV, components[c].V_samp_factor);
        }

        long total = 0;
        for (var c = 0; c < decompressor.Num_components; c++)
        {
            var h = Math.Max(1, components[c].H_samp_factor);
            var v = Math.Max(1, components[c].V_samp_factor);
            var blocksWide = CeilDiv(CeilDiv((long)decompressor.Image_width * h, maxH), 8);
            var blocksHigh = CeilDiv(CeilDiv((long)decompressor.Image_height * v, maxV), 8);
            total += CeilDiv(blocksWide, h) * h * CeilDiv(blocksHigh, v) * v * bytesPerBlock;
        }

        return total;

        static long CeilDiv(long a, long b) => (a + b - 1) / b;
    }

    /// <summary>
    /// For a codec that decodes the JPEG itself at a reduced scale (Skia),
    /// before any decode, since a reduced output does not shrink a multi-scan
    /// JPEG's coefficient buffers (a 545-byte progressive JPEG declaring
    /// 16000 x 16000 took 814 MB through Skia's 1/8 decode): one whose
    /// buffers AND full-size output are past the ceiling is refused, with
    /// <see cref="UnreducibleReason"/> when it is a plausible image; one whose
    /// output fits is refused only as an implausible stream
    /// (<see cref="ThrowIfImplausibleCoefficientBuffers"/>). One with more than
    /// <see cref="LibJpegGuard.MaxScans"/> scans is refused whatever its size.
    /// </summary>
    internal static void ThrowIfMultiScanCoefficientsExceed(string what, byte[] bytes, long bytesPerPixel, long maxBytes)
    {
        if (bytes.Length < 4 || bytes[0] != 0xFF || bytes[1] != 0xD8)
            return;

        long width, height, coefficientBytes;
        var decompressor = new jpeg_decompress_struct();
        try
        {
            using var input = new MemoryStream(bytes, writable: false);
            decompressor.jpeg_stdio_src(input);
            decompressor.jpeg_read_header(true);
            if (!decompressor.jpeg_has_multiple_scans())
                return;

            (width, height) = (decompressor.Image_width, decompressor.Image_height);
            coefficientBytes = CoefficientBufferBytes(decompressor, SkiaBytesPerBlock);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return;
        }
        finally
        {
            try
            {
                decompressor.jpeg_destroy();
            }
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
            {
                // Malformed JPEG data can also make native cleanup fail.
            }
        }

        LibJpegGuard.ThrowIfTooManyScans(bytes);

        if (coefficientBytes <= maxBytes)
            return;

        if (FitsCeiling(width, height, bytesPerPixel, maxBytes))
        {
            ThrowIfImplausibleCoefficientBuffers(what, bytes, coefficientBytes, width, height, bytesPerPixel, maxBytes);
            return;
        }

        ThrowIfUnreducible(what, bytes, multiScan: true, coefficientBytes, width, height, bytesPerPixel, maxBytes);
    }

    /// <summary>
    /// A multi-scan JPEG whose decoded output fits the ceiling decodes as
    /// before #2225 even when its coefficient buffers do not (they are at
    /// most twice the output: 2 bytes per sample against 1, and the reader
    /// already refused worse), so a valid 100 Mpx 4:4:4 progressive scan still
    /// draws. Refused, as a bomb, when the stream is too short to hold one bit
    /// per block of what its SOF declares: those buffers would be allocated
    /// and zeroed for an image that is not there.
    /// </summary>
    private static void ThrowIfImplausibleCoefficientBuffers(
        string what, byte[] bytes, long coefficientBytes, long width, long height, long bytesPerPixel, long maxBytes)
    {
        if (coefficientBytes > maxBytes &&
            !CanHoldDeclaredImage(bytes.LongLength, width, height, minimumBitsPerBlock: 1))
        {
            throw CeilingRefusal(what, width, height, bytesPerPixel, coefficientBytes, maxBytes);
        }
    }

    /// <summary>
    /// #2225: why a decode-ceiling refusal could not be decoded at a reduced
    /// scale (see <see cref="ThrowIfUnreducible"/>); null for any other
    /// exception, including a plain ceiling refusal.
    /// </summary>
    internal static string? UnreducibleReason(Exception ex)
        => StreamDecodeLimits.IsResourceGuard(ex) ? ex.Data[UnreducibleKey] as string : null;

    /// <summary>
    /// True when the JPEG's frame header is an arithmetic-coding SOF
    /// (SOF9-SOF11, SOF13-SOF15; ISO/IEC 10918-1 Table B.1).
    /// </summary>
    internal static bool IsArithmeticCoded(byte[] data)
    {
        foreach (var (marker, _, _) in MarkerSegments(data))
        {
            if (marker is 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF)
                return true;
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                return false;
        }

        return false;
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
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
        finally
        {
            try
            {
                decompressor.jpeg_destroy();
            }
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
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
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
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
    /// scanline unchanged. With <c>pointSample</c> each output sample is the
    /// block's top-left sample instead: palette indices (#2225) cannot be
    /// averaged.
    /// </summary>
    private sealed class ReducingScanlineReader
    {
        private readonly jpeg_decompress_struct _decompressor;
        private readonly int _denominator;
        private readonly CancellationToken _cancellationToken;
        private readonly byte[][] _scanline;
        private readonly int[] _sums;
        private readonly bool _pointSample;

        internal ReducingScanlineReader(
            jpeg_decompress_struct decompressor, int denominator, CancellationToken cancellationToken, bool pointSample = false)
        {
            _decompressor = decompressor;
            _pointSample = pointSample;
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

            var fullWidth = _decompressor.Output_width;
            if (_pointSample)
            {
                var rowsRead = 0;
                while (rowsRead < _denominator && _decompressor.Output_scanline < _decompressor.Output_height)
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    _decompressor.jpeg_read_scanlines(_scanline, 1);
                    if (rowsRead++ == 0)
                    {
                        for (var outX = 0; outX < OutputWidth; outX++)
                            Array.Copy(_scanline[0], outX * _denominator * Components, row, outX * Components, Components);
                    }
                }

                return true;
            }

            Array.Clear(_sums);
            var rows = 0;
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
        foreach (var (marker, payloadOffset, segmentLength) in MarkerSegments(data))
        {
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
        }

        return false;
    }

    /// <summary>
    /// The JPEG's marker segments before the first scan: (marker, payload
    /// offset, segment length including the length field). Stops at SOS, EOI
    /// or the first malformed segment. With <paramref name="acrossScans"/> it
    /// returns the SOS segments too and goes on past each scan's entropy-coded
    /// data to EOI.
    /// </summary>
    internal static IEnumerable<(byte Marker, int PayloadOffset, int SegmentLength)> MarkerSegments(
        byte[] data, bool acrossScans = false)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
            yield break;

        var offset = 2;
        while (offset + 3 < data.Length)
        {
            if (data[offset] != 0xFF)
            {
                var next = data.AsSpan(offset).IndexOf((byte)0xFF);
                if (next < 0)
                    yield break;
                offset += next;
                continue;
            }

            while (offset < data.Length && data[offset] == 0xFF)
                offset++;
            if (offset >= data.Length)
                yield break;

            var marker = data[offset++];
            if ((marker == 0xDA && !acrossScans) || marker == 0xD9)
                yield break;
            if (marker == 0x00 && acrossScans)
                continue; // a stuffed 0xFF inside a scan
            if (marker == 0x01 || marker is >= 0xD0 and <= 0xD7)
                continue;
            if (offset + 1 >= data.Length)
                yield break;

            var segmentLength = (data[offset] << 8) | data[offset + 1];
            if (segmentLength < 2)
                yield break;
            var nextOffset = offset + segmentLength;
            if (nextOffset > data.Length)
                yield break;

            yield return (marker, offset + 2, segmentLength);
            offset = nextOffset;
        }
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

internal readonly record struct DctColorantDecodeRequest(
    byte[] Bytes,
    int SourceWidth,
    int SourceHeight,
    int TargetWidth,
    int TargetHeight,
    PdfColorSpace ColorSpace,
    int? DecodeParametersColorTransform,
    double[]? DecodeArray,
    int[]? ColorKeyMask,
    CancellationToken CancellationToken,
    long MaxDecodedBytes = StreamDecodeLimits.MaxDecompressedBytes,
    // #2517: as RawSampleImageDecodeRequest.TargetWindow, in the Target grid: a band
    // render fills only the pixels its clip can show. Dropped when the ceiling reduces
    // the decode, whose grid is another one.
    SKRectI? TargetWindow = null);
