using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Parsing;
using Excise.Objects.Primitives;
using SkiaSharp;
using static Excise.Rendering.Images.ImageDictionary;
using static Excise.Rendering.Images.ImageSizes;

namespace Excise.Rendering.Images;

/// <summary>
/// Turns a picture's data into the pixels a draw needs, and keeps them for the render. It knows the size,
/// the part and the fill colour from <see cref="ImageDecodeTarget"/>, and nothing else about the page.
/// </summary>
internal sealed class ImageDecoder
{
    // Decoded-image cache observability (#599). A hit means a repeated image
    // XObject (logo, background, tiled-pattern cell, form-invoked art) reused an
    // already-decoded SKBitmap instead of re-running the SKCodec decode + color
    // conversion. Counted across the whole page render, including child
    // transparency-group / pattern contexts, which share the root cache.
    // Thread-static so parallel test collections cannot interfere with each other's counts.
    [ThreadStatic]
    internal static long ImageBitmapCacheHits;
    [ThreadStatic]
    internal static long ImageBitmapCacheMisses;

    private readonly PdfDocument _document;
    private readonly RenderOptions _options;
    private readonly RenderResourceScope _resourceScope;
    private readonly ImageColorSpaces _colorSpaces;
    private readonly JpxImages _jpxImages;
    private readonly CancellationToken _cancellationToken;

    internal ImageDecoder(
        PdfDocument document, RenderOptions options, RenderResourceScope resourceScope, ImageColorSpaces colorSpaces,
        JpxImages jpxImages, CancellationToken cancellationToken)
    {
        _document = document;
        _options = options;
        _resourceScope = resourceScope;
        _colorSpaces = colorSpaces;
        _jpxImages = jpxImages;
        _cancellationToken = cancellationToken;
    }

    /// <summary>
    /// The size a picture is decoded for. JPEG and JPEG 2000 stay within the soft-mask budget; samples
    /// read directly take the device size as it is (#1403).
    /// </summary>
    internal static (int Width, int Height) DecodeSize(
        PdfStream imageStream, int width, int height, int deviceWidth, int deviceHeight, bool isImageMask = false)
    {
        var filters = imageStream.Filters;
        return !isImageMask && (IsTerminalDctFilter(filters) || filters.Contains("JPXDecode"))
            ? ClampBudgetedImageTargetSize(width, height, deviceWidth, deviceHeight)
            : (deviceWidth, deviceHeight);
    }

    /// <summary>The picture's pixels for this draw, kept for the render; null when it has none to draw.</summary>
    internal SKBitmap? GetOrDecode(PdfImage image, ImageDecodeTarget target)
    {
        var imageStream = image.Stream;
        var key = CreateImageBitmapCacheKey(image, target);
        if (_resourceScope.TryGetDecodedImage(imageStream, key, out var bitmap))
        {
            ImageBitmapCacheHits++;
            return bitmap;
        }

        // A picture drawn in several places can round to sizes a pixel apart (#2529), which
        // the codec decodes alike.
        var sharedKey = SharedJpegKey(imageStream, key);
        if (sharedKey is { } shared && _resourceScope.TryGetDecodedImage(imageStream, shared, out bitmap))
        {
            _resourceScope.CacheDecodedImage(imageStream, key, bitmap);
            ImageBitmapCacheHits++;
            return bitmap;
        }

        ImageBitmapCacheMisses++;
        bitmap = DecodeImageBitmap(image, target);
        _resourceScope.CacheDecodedImage(imageStream, key, bitmap);
        if (sharedKey is { } reduced && bitmap?.Width == reduced.TargetWidth && bitmap.Height == reduced.TargetHeight)
            _resourceScope.CacheDecodedImage(imageStream, reduced, bitmap);
        // The bitmap is all the rest of this draw needs from the samples.
        var released = _resourceScope.ReleaseImageSamplesEarly(imageStream);

        // F3 (#1207): and nothing else needs the ENCODED bytes either. The store
        // pins every resolved object for the document's lifetime; for a one-shot
        // render that held ~110 MB of compressed image data at the x4 peak after
        // F2. Forget the object: the bitmap cache is keyed by object number, so a
        // second draw of the same image still hits it, and if anything does
        // resolve the object again the store re-parses it from the file. Only
        // when this render releases samples (the viewer opts out and keeps its
        // pages warm) and only if the release actually happened — a stream still
        // holding decoded bytes refused it, which means someone else wrote them,
        // and that stream is not ours to forget. The store refuses anything
        // that is not byte-for-byte the file's object (edited, replaced, added):
        // the cache is where an edit lives until the save. Nor while another
        // render reads the stream (#2344): the viewer would keep drawing from
        // the instance the store forgot, and its next render would inflate a
        // fresh copy of every image on the page.
        if (released && !imageStream.IsDecoded)
            _document.TryEvictFromCache(imageStream);
        return bitmap;
    }

    private SKBitmap? DecodeImageBitmap(PdfImage image, ImageDecodeTarget target)
    {
        var (imageStream, width, height, bitsPerComponent, colorSpace) = image;
        try
        {
            var filters = imageStream.Filters;
            if (IsTerminalDctFilter(filters))
            {
                var (targetWidth, targetHeight) = DecodeSize(imageStream, width, height, target.DeviceWidth, target.DeviceHeight);
                var dctData = GetTerminalDctData(imageStream, filters);
                var decodeParametersColorTransform = GetTerminalDctDecodeParmsColorTransform(imageStream, filters, _document);

                // #2182 / #2223 — an Indexed, Separation or DeviceN DCT image:
                // the decoded bytes are palette indices or colorant tints
                // (§8.6.6.3-5). The generic decode below would paint the JPEG's
                // own components as RGB and skip the lookup table or tint
                // transform.
                if (_colorSpaces.TryResolveColorants(imageStream) is { } colorantColorSpace)
                {
#pragma warning disable CA2000 // #2363: returned to the caller, which owns it
                    var colorants = DctImageDecoder.DecodeColorantSamples(new DctColorantDecodeRequest(
#pragma warning restore CA2000
                        dctData,
                        width,
                        height,
                        targetWidth,
                        targetHeight,
                        colorantColorSpace,
                        decodeParametersColorTransform,
                        GetImageDecodeArray(_document, imageStream),
                        TryGetColorKeyMask(_document, imageStream, colorantColorSpace.Components),
                        _cancellationToken,
                        TargetWindow: target.Window),
                        out var colorantFailure,
                        out var colorantReducedForCeiling);
                    if (colorantFailure == DctImageDecoder.DctDecodeFailure.ComponentCountContradictsColorSpace)
                    {
                        AddDiagnostic(
                            "recovered malformation: DCTDecode image refused — its SOF has fewer " +
                            $"components than the dictionary's /ColorSpace ({colorantColorSpace.Type}, " +
                            $"{colorantColorSpace.Components}) needs; no image drawn (#2223)");
                        return null;
                    }

                    return NoteCeilingReducedDecode(colorants, colorantReducedForCeiling, width, height);
                }

                if (DctImageDecoder.ResolveColorTransform(
                        dctData,
                        colorSpace,
                        decodeParametersColorTransform) is { } colorTransform)
                {
                    var resolvedColorSpace = _colorSpaces.ResolveForSamples(imageStream, colorSpace);
                    var decoded = DctImageDecoder.Decode(new DctImageDecodeRequest(
                        dctData,
                        width,
                        height,
                        targetWidth,
                        targetHeight,
                        colorSpace,
                        colorTransform,
                        resolvedColorSpace,
                        GetImageDecodeArray(_document, imageStream),
                        TryGetColorKeyMask(_document, imageStream, resolvedColorSpace.Components),
                        _cancellationToken),
                        out var dctFailure,
                        out var dctReducedForCeiling);
                    if (decoded != null)
                    {
                        return NoteCeilingReducedDecode(
                            InterpretDecodedJpegSamples(decoded, imageStream, resolvedColorSpace),
                            dctReducedForCeiling, width, height);
                    }

                    // #1383 — a JPEG whose component count contradicts the
                    // dictionary's /ColorSpace describes two incompatible
                    // images, not one ambiguous one. Draw NOTHING rather than
                    // handing it to a generic decode that ignores the
                    // dictionary and paints the codec's 0x80 fill as a flat grey
                    // rectangle the reader cannot distinguish from content.
                    if (dctFailure == DctImageDecoder.DctDecodeFailure
                            .ComponentCountContradictsColorSpace)
                    {
                        AddDiagnostic(
                            "recovered malformation: DCTDecode image refused — its SOF " +
                            "component count contradicts the dictionary's /ColorSpace " +
                            $"({colorSpace}); no image drawn (#1383)");
                        return null;
                    }
                }

                var encoded = EncodedImageDecoder.Decode(
                    new EncodedImageDecodeRequest(
                        dctData,
                        GetDecodeSize(width, height, targetWidth, targetHeight),
                        _cancellationToken),
                    out var encodedReducedForCeiling);
                if (encoded != null)
                    encoded = InterpretDecodedJpegSamples(encoded, imageStream, _colorSpaces.ResolveForSamples(imageStream, colorSpace));
                return NoteCeilingReducedDecode(encoded, encodedReducedForCeiling, width, height);
            }

            if (filters.Contains("JPXDecode"))
            {
                var size = DecodeSize(imageStream, width, height, target.DeviceWidth, target.DeviceHeight);
                var bitmap = _jpxImages.Decode(imageStream, width, height, new SKSizeI(size.Width, size.Height));
                bitmap ??= EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(
                    imageStream.EncodedData,
                    CancellationToken: _cancellationToken));
                return bitmap;
            }

            // #1396 — a filter that attempted this stream and refused says why,
            // and that reason must reach the user. Without it the refusal
            // arrives as a bare "not decoded", indistinguishable from a stream
            // nothing has got to yet, and an unimplemented JBIG2 feature (our
            // gap) reads the same as a corrupt codestream (the file's).
            //
            // #1468: image decodes are deferred to first read, so the reason
            // does not exist until something attempts the decode. Attempt it
            // HERE — after the DCT/JPX branches, which read EncodedData and
            // must not inflate — so a refusal is recorded before it is checked
            // instead of vanishing into the catch below.
            // F2 (#1207/#1677): when this render releases samples anyway (the CLI,
            // thumbnails, print — the viewer opts out) and the draw is smaller than
            // the source, read the Flate stream row by row straight into the target
            // grid. The 88 MiB source array for a 6784x3392 CMYK image is never
            // allocated; the previous image's copy therefore never lingers as garbage
            // either. Falls through to the materialised path for anything it does not
            // handle, so pixels and refusals are unchanged there. Not while another
            // render of this page keeps its samples (#2349): that render needs the
            // decoded samples anyway, and a streamed read inflates the image a second
            // time, beside it, instead of once for both.
            if (_options.ReleaseDecodedImageSamples && !imageStream.IsDecoded
                && !_resourceScope.AnotherRenderKeepsPage()
#pragma warning disable CA2000 // #2363: returned to the caller, which owns it
                && TryDecodeStreamedSubsampled(image, target) is { } streamed)
#pragma warning restore CA2000
                return streamed;

#pragma warning disable CA2000 // #2363: returned to the caller, which owns it
            if (!_options.ReleaseDecodedImageSamples
                && TryDecodeThroughKeptLevels(image, target, out var leveled))
                return leveled;
#pragma warning restore CA2000

            imageStream.TryEnsureDecoded();
            if (imageStream.DecodeFailureReason is { } reason)
            {
                AddDiagnostic(
                    $"recovered malformation: {reason} — no image drawn " +
                    $"({width}x{height}, {bitsPerComponent} bpc, {colorSpace}) (#1396)");
                return null;
            }

            return CreateBitmapFromRawData(PaddedReadableData(image) ?? imageStream.DecodedData, image, target);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (PdfParseException ex) when (ex.IsResourceGuard)
        {
            // #2225: a valid JPEG past the ceiling that no codec can decode at
            // a reduced cost (progressive, arithmetic-coded). Nothing was
            // decoded; draw a placeholder so the image's place is not silently
            // empty, and say so.
            if (DctImageDecoder.UnreducibleReason(ex) is { } unreducible)
            {
                AddDiagnostic(
                    $"DCTDecode image {width}x{height} is past the decode ceiling and, being " +
                    $"{unreducible}, cannot be decoded at a reduced scale; drawn as a placeholder (#2225)");
                _options.PictureMissing?.Invoke();
                return CreateUndecodedImagePlaceholder();
            }

            // #2104: an image codec refused a geometry past the decode ceiling.
            // Draw nothing (retrying the same bytes through another codec would
            // allocate what was just refused) and say so.
            AddDiagnostic(
                $"recovered malformation: {ex.Message} — no image drawn " +
                $"({width}x{height}, {bitsPerComponent} bpc, {colorSpace}) (#2104)");
            return null;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// #2225: what stands in for an image that is valid but was not decoded.
    /// A small light-grey tile with a darker border and diagonal cross, the
    /// usual "image not shown" mark, stretched over the image's place by the
    /// draw. Deliberately neither black (indistinguishable from a redaction
    /// box, #874/#878) nor a flat mid-grey (reads as image content, #1383).
    /// </summary>
    internal static SKBitmap CreateUndecodedImagePlaceholder()
    {
        const int size = 32;
        var bitmap = new SKBitmap(size, size, SKColorType.Rgba8888, SKAlphaType.Premul);
        bitmap.Erase(new SKColor(0xE6, 0xE6, 0xE6));
        var mark = new SKColor(0xA0, 0xA0, 0xA0);
        for (var i = 0; i < size; i++)
        {
            bitmap.SetPixel(i, i, mark);
            bitmap.SetPixel(size - 1 - i, i, mark);
            bitmap.SetPixel(i, 0, mark);
            bitmap.SetPixel(i, size - 1, mark);
            bitmap.SetPixel(0, i, mark);
            bitmap.SetPixel(size - 1, i, mark);
        }

        return bitmap;
    }

    /// <summary>
    /// #2187: a JPEG past the decode ceiling at full size is decoded at a
    /// reduced scale instead of refused. Say so: the image is drawn, but from
    /// fewer samples than the file holds.
    /// </summary>
    private SKBitmap? NoteCeilingReducedDecode(SKBitmap? bitmap, bool reducedForCeiling, int width, int height)
    {
        if (bitmap != null && reducedForCeiling)
        {
            AddDiagnostic(
                $"DCTDecode image {width}x{height} is past the decode ceiling at full size; " +
                $"drawn from a reduced-scale decode ({bitmap.Width}x{bitmap.Height}) (#2187)");
        }

        return bitmap;
    }

    /// <summary>
    /// <paramref name="key"/> with the size the codec reduces this JPEG to in place of the size
    /// asked for, or null when <see cref="DecodeImageBitmap"/> does not decode it that way.
    /// </summary>
    private ImageBitmapCacheKey? SharedJpegKey(PdfStream imageStream, ImageBitmapCacheKey key)
    {
        var filters = imageStream.Filters;
        if (key.ImageMask || key.DctColorTransform != null || !IsTerminalDctFilter(filters))
            return null;

        try
        {
            return _colorSpaces.TryResolveColorants(imageStream) == null &&
                EncodedImageDecoder.ReducedSize(
                    GetTerminalDctData(imageStream, filters),
                    GetDecodeSize(key.Width, key.Height, key.TargetWidth, key.TargetHeight)) is { } size
                ? key with { TargetWidth = size.Width, TargetHeight = size.Height }
                : null;
        }
        // DecodeImageBitmap meets the same fault, and reports it.
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return null; }
    }

    private ImageBitmapCacheKey CreateImageBitmapCacheKey(PdfImage image, ImageDecodeTarget target)
    {
        var (imageStream, width, height, bitsPerComponent, colorSpace) = image;
        var filters = imageStream.Filters;
        var isImageMask = imageStream.ResolveBool(_document, "ImageMask");
        // #1403: the raw-sample path is now target-size-aware too (not just
        // DCT/JPX), so its cache key must vary with target size the same
        // way — otherwise a bitmap decoded small for a thumbnail draw would
        // be wrongly reused for a later full-resolution draw of the same
        // XObject. ImageMask stencils included: a reduced stencil is averaged
        // at decode too (TryCreateReducedImageMaskBitmap, #2228). The DCT/JPX
        // branch keeps using the budget-capped EstimateImageDecodeSize
        // (matches DecodeImageBitmap's routing exactly); the raw-sample branch
        // uses the uncapped EstimateDeviceTargetSize, matching what
        // CreateBitmapFromRawData actually asks RawSampleImageDecoder to decode.
        var (targetWidth, targetHeight) = DecodeSize(
            imageStream, width, height, target.DeviceWidth, target.DeviceHeight, isImageMask);
        var fillAlpha = isImageMask
            ? (byte)Math.Clamp(target.FillAlpha * 255, 0, 255)
            : (byte)0;
        var dctColorTransform = IsTerminalDctFilter(filters)
            ? DctImageDecoder.ResolveColorTransform(
                GetTerminalDctData(imageStream, filters),
                colorSpace,
                GetTerminalDctDecodeParmsColorTransform(imageStream, filters, _document))
            : null;

        return new ImageBitmapCacheKey(
            width,
            height,
            bitsPerComponent,
            colorSpace,
            targetWidth,
            targetHeight,
            isImageMask,
            isImageMask ? target.FillColor.Red : (byte)0,
            isImageMask ? target.FillColor.Green : (byte)0,
            isImageMask ? target.FillColor.Blue : (byte)0,
            fillAlpha,
            dctColorTransform,
            target.Window);
    }

    /// <summary>F2: see the call site in <see cref="DecodeImageBitmap"/>. Null means "not handled here"; never an error.</summary>
    private SKBitmap? TryDecodeStreamedSubsampled(PdfImage image, ImageDecodeTarget target)
    {
        var (stream, width, height, bitsPerComponent, colorSpace) = image;
        if (width <= 0 || height <= 0 || stream.ResolveBool(_document, "ImageMask"))
            return null;
        if (bitsPerComponent is not (1 or 2 or 4 or 8 or 16))
            return null;

        var (targetWidth, targetHeight) = (target.DeviceWidth, target.DeviceHeight);
        if (targetWidth >= width && targetHeight >= height)
            return null; // no subsampling: the materialised path builds a bitmap of source size anyway

        PdfColorSpace pdfColorSpace;
        try { pdfColorSpace = _colorSpaces.ResolveForSamples(stream, colorSpace); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return null; }
        var componentsPerPixel = pdfColorSpace.Components;
        if (componentsPerPixel <= 0)
            return null;

        // #2651: Flate expands at most 1,032 to 1, so a stream this short cannot hold the stated
        // samples. The rows are not worth making room for; the materialised path decides what to draw.
        var statedBytes = (Int128)(((long)width * componentsPerPixel * bitsPerComponent + 7) / 8) * height;
        if (statedBytes > 1032L * stream.EncodedData.Length + 65536)
            return null;

        using var source = stream.TryOpenFlateDecodeStream();
        if (source == null)
            return null;

        // Null on any failure, a stream that cannot inflate included: a stream
        // cannot retry another inflate strategy; the materialised path can.
        return RawSampleImageDecoder.DecodeStreamedSubsampled(source, new RawSampleImageDecodeRequest(
            Array.Empty<byte>(), width, height, bitsPerComponent, pdfColorSpace, componentsPerPixel,
            GetImageDecodeArray(_document, stream), TryGetColorKeyMask(_document, stream, componentsPerPixel), _cancellationToken,
            targetWidth, targetHeight));
    }

    /// <summary>
    /// The samples before the damage in an image's data, with the rest left as empty paper rather than the black
    /// that missing samples would give. Null when the data isn't damaged, or nothing of it can be read.
    /// </summary>
    private byte[]? PaddedReadableData(PdfImage image)
    {
        var (stream, width, height, bitsPerComponent, colorSpace) = image;
        if (stream.ReadableData is not { } readable || stream.ResolveBool(_document, "ImageMask"))
            return null;
        var colors = _colorSpaces.ResolveForSamples(stream, colorSpace);
        var rowBytes = ((long)width * Math.Max(1, colors.Components) * bitsPerComponent + 7) / 8;
        var required = rowBytes * height;
        if (readable.LongLength >= required || required > MaxPaddedImageBytes)
            return readable;

        var samples = new byte[required];
        readable.CopyTo(samples, 0);
        // The highest value is white in these; in inks the lowest is.
        if (colors.Type is PdfColorSpaceType.DeviceGray or PdfColorSpaceType.DeviceRGB or PdfColorSpaceType.CalGray or PdfColorSpaceType.CalRGB
            || (colors.Type == PdfColorSpaceType.ICCBased && colors.Components != 4))
            samples.AsSpan(readable.Length).Fill(0xFF);
        AddDiagnostic(
            $"recovered malformation: the data of an image is damaged; {readable.LongLength / Math.Max(1, rowBytes)} of its {height} rows are drawn");
        _options.PictureMissing?.Invoke();
        return samples;
    }

    private const long MaxPaddedImageBytes = 64L * 1024 * 1024;

    private SKBitmap? CreateBitmapFromRawData(byte[] data, PdfImage image, ImageDecodeTarget target)
    {
        var (stream, width, height, bitsPerComponent, colorSpace) = image;
        var isImageMask = stream.ResolveBool(_document, "ImageMask");
        PdfColorSpace? pdfColorSpace = null;
        int componentsPerPixel = 3;

        if (bitsPerComponent == 1 && isImageMask)
        {
            if (StencilMask.IsMostlyMissingStencil(data, width, height))
            {
                _options.Diagnostics?.Add(
                    $"Stencil mask decode returned {data.LongLength} bytes, under half of a {width}x{height} mask " +
                    $"({DescribeFilters(stream, _document)}); nothing drawn.");
                return null;
            }

            return StencilMask.TryCreateReducedImageMaskBitmap(data, width, height, _document, stream, target, _cancellationToken)
                ?? StencilMask.CreateImageMaskBitmapFromPackedBits(data, width, height, _document, stream, target);
        }

        if (!isImageMask)
        {
            pdfColorSpace = _colorSpaces.ResolveForSamples(stream, colorSpace);
            componentsPerPixel = pdfColorSpace.Components;
        }

        if (componentsPerPixel == 0)
            componentsPerPixel = 3;

        // Refuse to paint a sample buffer that cannot possibly be this image
        // (#878).
        //
        // The per-pixel loop below substitutes 0 for any sample past the end of
        // `data`. In 1-bpc /DeviceGray a sample of 0 is BLACK, so a buffer that
        // stops early does not produce a short image — it produces a full page
        // of fabricated ink, with no error and nothing to look at that says so.
        //
        // Reachable whenever a filter cannot decode and falls back to handing
        // back its RAW ENCODED bytes. pdfium's bug_631912.pdf is the worked
        // example, and the arithmetic is exact:
        //
        //     /JBIG2Decode stream       189 bytes
        //     1152 x 720 at 1 bpc   103,680 bytes required
        //     one row                   144 bytes
        //
        // Those 189 bytes painted row 0 as noise — measured, every stray white
        // pixel sat on y=0 — and the remaining 899 rows came out solid black.
        //
        // Why this matters more here than in a viewer: excise is a redaction
        // tool. A page rendered as a solid black rectangle is indistinguishable
        // from a page that was successfully redacted, so the failure mimics
        // success for the exact operation the tool exists to perform.
        //
        // The threshold is deliberately loose. Genuinely truncated-but-usable
        // images are common and still worth drawing; what is never worth
        // drawing is a buffer supplying a small fraction of the samples, where
        // most of the output would be invented. Half is the line.
        if (!isImageMask && bitsPerComponent > 0)
        {
            long rowBytes = ((long)width * componentsPerPixel * bitsPerComponent + 7) / 8;
            var requiredBytes = (Int128)rowBytes * height;
            if (requiredBytes > 0 && data.LongLength * 2 < requiredBytes)
            {
                // Draw nothing. A missing image is honest; an invented one is not.
                //
                // But SAY SO. Refusing silently trades a visibly-wrong page for
                // an invisibly-incomplete one, and #874's body named that trap
                // before this guard existed: check the fill-black path first
                // "because the output is indistinguishable from an image that
                // really is black — the failure is invisible". This guard fixed
                // the fabrication and would otherwise inherit the invisibility.
                //
                // The shortfall is the actual diagnostic signal: a decoder that
                // returns 189 of 1,036,800 bytes is a DECODER bug, and without
                // this line nothing anywhere in excise reports it. bug_631912's
                // JBIG2 decode is exactly that, and this is how it is seen.
                _options.Diagnostics?.Add(
                    $"Image decode returned {data.LongLength} of {requiredBytes} required bytes " +
                    $"({DescribeFilters(stream, _document)}, {width}x{height}, {bitsPerComponent} bpc); " +
                    "refusing to paint a fabricated image — nothing drawn.");
                return null;
            }
        }

        var colorKeyMask = TryGetColorKeyMask(_document, stream, componentsPerPixel);

        // #1403: decoding every source sample costs the same whether the
        // image ends up covering a 33-megapixel page or a 96x96 thumbnail.
        // EstimateDeviceTargetSize answers "how many device pixels will this
        // image actually occupy", clamped to source size so upscaling is
        // never affected (see RawSampleImageDecodeRequest). Deliberately NOT
        // EstimateImageDecodeSize: that helper also applies the
        // MaxExpandedSoftMaskPixels budget meant for DCT/JPX soft-mask
        // expansion, which would silently downsample a plain image that is
        // merely bigger than 32 Mi pixels even when the DPI calls for full
        // source resolution (see EstimateDeviceTargetSize's doc comment).
        var (targetWidth, targetHeight) = (target.DeviceWidth, target.DeviceHeight);
        var request = new RawSampleImageDecodeRequest(
            data,
            width,
            height,
            bitsPerComponent,
            pdfColorSpace,
            componentsPerPixel,
            GetImageDecodeArray(_document, stream),
            colorKeyMask,
            _cancellationToken,
            targetWidth,
            targetHeight,
            target.Window);

        // #2354: a draw at about 2:1 or smaller reads a shrunk level of the image, built
        // here and dropped; see TryDecodeThroughKeptLevels for the viewer, which keeps them.
        return RawSampleImageDecoder.DecodeForDraw(request);
    }

    /// <summary>
    /// #2354: a render that keeps samples (the viewer) draws an image at about 2:1 or
    /// smaller from levels it keeps on the stream (<see cref="ImageLevelCache"/>), and
    /// lets the full-size samples go once they exist. Each band and zoom step then
    /// reads a level a quarter the size or less, and the page holds the levels
    /// instead of the samples. False when the draw does not read a level, or anything
    /// about the samples needs the materialised path's handling (a refused decode, a
    /// short array): that path reports it, and draws by the same pixel rule.
    /// </summary>
    private bool TryDecodeThroughKeptLevels(PdfImage image, ImageDecodeTarget target, out SKBitmap? bitmap)
    {
        var (stream, width, height, bitsPerComponent, colorSpace) = image;
        bitmap = null;
        if (width <= 0 || height <= 0 || stream.ResolveBool(_document, "ImageMask"))
            return false;

        PdfColorSpace pdfColorSpace;
        try { pdfColorSpace = _colorSpaces.ResolveForSamples(stream, colorSpace); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return false; }
        var componentsPerPixel = pdfColorSpace.Components;
        if (componentsPerPixel <= 0)
            return false;

        var request = new RawSampleImageDecodeRequest(
            Array.Empty<byte>(), width, height, bitsPerComponent, pdfColorSpace, componentsPerPixel,
            GetImageDecodeArray(_document, stream), TryGetColorKeyMask(_document, stream, componentsPerPixel), _cancellationToken,
            target.DeviceWidth, target.DeviceHeight, target.Window);
        if (!RawSampleImageDecoder.TryGetLevelTarget(request, out var level, out var targetWidth, out var targetHeight)
            || ImageLevelCache.KeyFor(stream, request, colorSpace) is not { } key)
            return false;

        // One build per stream: a band that arrives while another builds waits for
        // its levels instead of inflating the samples the build is about to release.
        var slot = ImageLevelCache.SlotFor(stream);
        ImageLevels? levels;
        lock (slot)
        {
            levels = ImageLevelCache.TryGet(stream, slot, key);
            if (levels == null)
            {
                if (!stream.TryEnsureDecoded())
                    return false;
                byte[] samples;
                try { samples = stream.DecodedData; }
                catch (InvalidOperationException) { return false; }
                levels = RawSampleImageDecoder.BuildLevels(request with { Samples = samples }, level);
                if (levels == null)
                    return false;
                ImageLevelCache.Store(stream, slot, key, samples, levels);
            }
        }

        bitmap = RawSampleImageDecoder.DecodeFromLevels(levels, request, level, targetWidth, targetHeight);

        // Every draw at about 2:1 or smaller now reads the levels. A larger draw
        // inflates the samples again; a reader holding them keeps its array.
        stream.TryReleaseDecoded();
        return true;
    }

    /// <summary>
    /// A decoded grey or RGB JPEG read through its image dictionary, as a Flate
    /// image's samples are; see <see cref="DctImageDecoder.InterpretDecodedSamples"/>.
    /// </summary>
    private SKBitmap InterpretDecodedJpegSamples(
        SKBitmap bitmap,
        PdfStream imageStream,
        PdfColorSpace colorSpace)
        => DctImageDecoder.InterpretDecodedSamples(
            bitmap,
            colorSpace,
            GetImageDecodeArray(_document, imageStream),
            TryGetColorKeyMask(_document, imageStream, colorSpace.Components),
            _cancellationToken);

    private void AddDiagnostic(string message) => _options.Diagnostics?.Add(message);
}
