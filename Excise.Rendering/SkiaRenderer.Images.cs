using Excise.Core.Primitives;
using Excise.Rendering.Images;
using SkiaSharp;
using static Excise.Rendering.Images.DeviceMapping;
using static Excise.Rendering.Images.ImageDictionary;

namespace Excise.Rendering;

/// <summary>
/// Where the page's graphics state meets a picture: whether it is drawn at all, and under which soft mask,
/// blend mode and DeviceCMYK backdrop. <see cref="ImagePainter"/> decodes and draws it.
/// </summary>
internal partial class RenderContext : IDeviceCmykImageTarget
{
    // This context's picture code. Child contexts have their own, and share the render's resource scope.
    private readonly ImageColorSpaces _imageColorSpaces;
    private readonly JpxImages _jpxImages;
    private readonly SoftMaskDecoder _softMasks;
    private readonly SoftMaskReuse _softMaskReuse = new();
    private readonly ImagePainter _images;

    private void RenderImageXObject(PdfStream imageStream)
    {
        var width = imageStream.GetInt("Width", 0);
        var height = imageStream.GetInt("Height", 0);
        if (width <= 0 || height <= 0)
            return;

        // Type 3 clipping text render modes (Tr 4-7, #514): an image painted
        // by the CharProc contributes its unit-square bounds to the glyph's
        // clip shape. This is a bbox approximation — for an /ImageMask glyph
        // the reference behaviour clips to the mask's inked pixels, which a
        // path-based clip cannot express; the declared d1 box (applied as a
        // clip on the glyph) still bounds it. Exact raster-mask clip
        // contribution is a documented follow-up on #514.
        if (_type3ClipCollector != null)
        {
            using var unitSquare = new SKPath();
            unitSquare.AddRect(new SKRect(0, 0, 1, 1));
            CollectType3ClipCoverage(unitSquare, null);
        }
        if (_type3ClipOnlyPass)
            return;

        if (_images.ImageMissesBandClip())
            return;

        // Before the first sample read below (the pattern stencil reads them
        // too), so the scope can tell whether this render is the one that
        // decoded them (#1468).
        _resourceScope.NoteImageSampleRead(imageStream);

        if (imageStream.GetBool("ImageMask") &&
            CurrentFillPatternName != null &&
            (_canvas.IsCollecting
                ? FillImageMaskOnPaper(imageStream, width, height)
                : TryDrawImageMaskWithPattern(imageStream, width, height)))
        {
            return;
        }

        // ISO 32000-2 §8.9.6.2: an /ImageMask true image dictionary's
        // /BitsPerComponent "shall not be specified" -- implicitly 1. Real
        // producers commonly omit it (it's the norm, not an edge case), and
        // GetInt's default-to-8 for the missing key meant CreateBitmapFromRawData's
        // `bitsPerComponent == 1 && isImageMask` check never triggered for a
        // spec-conformant stencil mask: it fell through into the non-mask
        // decode path and rendered as a blank page, silently. Force 1 for
        // ImageMask regardless of what the key says (or doesn't).
        var isImageMaskForBpc = imageStream.GetBool("ImageMask");
        var bitsPerComponent = isImageMaskForBpc ? 1 : imageStream.GetInt("BitsPerComponent", 8);
        var colorSpace = _imageColorSpaces.ResolveFamilyName(imageStream);
        if (TryDrawProcessColorantImageWithOverprint(imageStream, width, height, bitsPerComponent))
        {
            ReportPhoto(imageStream, bitsPerComponent, bitmap: null, state: default);
            return;
        }

        var image = new PdfImage(imageStream, width, height, bitsPerComponent, colorSpace);
        var state = new ImagePaintState(
            CurrentCtm,
            isImageMaskForBpc ? CurrentFillColor : default,
            CurrentFillAlpha,
            InType3Glyph: _type3GlyphStack.Count > 0,
            GoesStraightToPage: DrawsOnPageBitmap
                && _type3ClipCollector == null
                && CurrentSoftMask == null
                && !CanWriteDeviceCmykDirectly);
        var bitmap = _images.Decode(image, state);
        if (bitmap == null)
        {
            // The single common exit for EVERY image that fails to produce
            // a bitmap, and it used to be silent.
            //
            // #878's guard made the RAW-SAMPLE path announce itself, but a
            // codec path (DCTDecode / JPX) fails earlier and never reaches
            // it — pdf.js issue18042.pdf declares a 7300x7600 DeviceRGB
            // /DCTDecode image whose stream is FOUR BYTES, so the JPEG
            // decode simply returns null and four pages rendered blank
            // with nothing anywhere saying why.
            //
            // Drawing nothing is the RIGHT behaviour here and is not being
            // changed: pdftocairo also renders it blank ("Could not find
            // start of jpeg data"), while mutool fills the image area with
            // a SOLID BLACK BOX. excise must not copy mutool — a black
            // rectangle where an undecodable image was is indistinguishable
            // from a successful redaction, which is the precise hazard #874
            // and #878 exist to prevent. So: same pixels, but say so.
            _options.Diagnostics?.Add(
                $"Image XObject produced no bitmap ({DescribeFilters(imageStream, _page.Document)}, " +
                $"{width}x{height}, {bitsPerComponent} bpc, {colorSpace}); nothing drawn.");
            return;
        }

        ReportPhoto(imageStream, bitsPerComponent, bitmap, state);

        // Draw the image at unit square (0,0)-(1,1), the CTM handles positioning
        using var paint = new SKPaint
        {
            BlendMode = CurrentBlendMode,
            IsAntialias = _options.AntiAlias
        };
        if (CurrentFillAlpha < 1.0f)
        {
            paint.Color = paint.Color.WithAlpha((byte)(CurrentFillAlpha * 255));
        }

        // §11.6.4.3: the graphics state's soft mask applies to images as it
        // does to paths and text, unless the image brings its own mask
        // (/SMask, /Mask, or /SMaskInData other than 0), which overrides it
        // for this image only. Images never went through it, so an
        // ExtGState /SMask on an image was dropped and the image drew
        // unmasked (#2172). The layer bounds are the unit square in USER
        // space, before the image-pixel scale below; the mask group itself
        // is placed by the gs-time CTM (RenderFormSoftMaskBitmap).
        var drawImage = () => _images.Draw(bitmap, image, paint);
        var unit = new SKRect(0, 0, 1, 1);
        if (_canvas.IsCollecting)
        {
            DrawImageOnPaper(imageStream, width, height, drawImage);
            return;
        }

        if (CurrentSoftMask == null || ImageOverridesGraphicsStateSoftMask(imageStream, _page.Document))
        {
            drawImage();
        }
        else if (CanWriteDeviceCmykDirectly)
        {
            // On a DeviceCMYK page the image would also be composited
            // straight into the retained CMYK backdrop, around the mask
            // layer, and later CMYK paint would blend with the UNMASKED
            // image (#1395's escape). Contain it in the layer and fold the
            // masked result back into the backdrop afterwards.
            var syncRegion = GetDeviceCmykSyncRegion(unit);
            _deviceCmykDirectWriteSuppression++;
            try
            {
                RenderWithCurrentSoftMask(drawImage, paint, unit);
            }
            finally
            {
                _deviceCmykDirectWriteSuppression--;
            }

            if (syncRegion is { } region)
                SyncDeviceCmykBackdropForThisBitmap(region.Left, region.Top, region.Width, region.Height);
        }
        else
        {
            RenderWithCurrentSoftMask(drawImage, paint, unit);
        }
    }

    private bool TryDrawImageMaskWithPattern(PdfStream imageStream, int width, int height)
    {
        if (CurrentFillPatternName == null)
            return false;

        // A name that resolves to no pattern (an unknown name, or a Pattern space before
        // any scn, #2428) paints nothing, as a path fill does.
        if (ResolvePatternFromActiveResources(CurrentFillPatternName) == null)
            return true;

        return _images.TryDrawImageMaskWithPattern(
            imageStream, width, height, CurrentFillAlpha, path => RenderFillPattern(path));
    }

    /// <param name="bitmap">The decoded picture, or null when it was drawn another way.</param>
    private void ReportPhoto(PdfStream imageStream, int bitsPerComponent, SKBitmap? bitmap, ImagePaintState state)
    {
        if (_options.PhotoSink is not { } sink || PageInDevice.IsEmpty || CurrentFillAlpha < 0.5f)
            return;

        PhotoReport.Add(
            sink, PageInDevice, _canvas, imageStream, bitsPerComponent, bitmap,
            mayBePart: bitmap != null && _images.MayDecodeOnlyBandPixels(imageStream, state));
    }

    bool IDeviceCmykImageTarget.WritesDirectly => CanWriteDeviceCmykDirectly;

    void IDeviceCmykImageTarget.CompositeImage(SKBitmap image, int imageWidth, int imageHeight, SKPaint imagePaint)
    {
        if (!CanWriteDeviceCmykDirectly ||
            image.Width <= 0 ||
            image.Height <= 0 ||
            imageWidth <= 0 ||
            imageHeight <= 0)
        {
            return;
        }

        var imageBounds = new SKRect(0, 0, imageWidth, imageHeight);
        var matrix = _canvas.TotalMatrix;
        var deviceBounds = MapRect(matrix, imageBounds);
        var clipBounds = _canvas.LocalClipBounds;
        if (clipBounds.Width > 0 && clipBounds.Height > 0)
        {
            var deviceClip = MapRect(matrix, clipBounds);
            deviceBounds.Intersect(deviceClip);
            if (deviceBounds.Width <= 0 || deviceBounds.Height <= 0)
                return;
        }

        var left = Math.Clamp((int)Math.Floor(deviceBounds.Left) - 1, 0, _rootBitmap.Width);
        var top = Math.Clamp((int)Math.Floor(deviceBounds.Top) - 1, 0, _rootBitmap.Height);
        var right = Math.Clamp((int)Math.Ceiling(deviceBounds.Right) + 1, 0, _rootBitmap.Width);
        var bottom = Math.Clamp((int)Math.Ceiling(deviceBounds.Bottom) + 1, 0, _rootBitmap.Height);
        if (right <= left || bottom <= top)
            return;

        if (!TryInvertAffine(matrix, out var inverse))
            return;

        // #2250. The image itself is already in the bitmap (drawn just before
        // this call), so the sync covers only what was there before it plus the
        // image; the composite below then overwrites the image's own pixels.
        SyncPageDeviceCmykBackdropBeforeRead(left, top, right, bottom);

        var paintAlpha = imagePaint.Color.Alpha / 255.0;
        var isNormalBlend = imagePaint.BlendMode == SKBlendMode.SrcOver;
        PdfSeparableBlendMode blend = default;
        if (!isNormalBlend && !TryMapSkiaBlendToPdfBlend(imagePaint.BlendMode, out blend))
            return;

        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                var sourcePoint = MapPoint(inverse, x + 0.5f, y + 0.5f);
                if (sourcePoint.X < imageBounds.Left ||
                    sourcePoint.X >= imageBounds.Right ||
                    sourcePoint.Y < imageBounds.Top ||
                    sourcePoint.Y >= imageBounds.Bottom)
                {
                    continue;
                }

                var sourceX = Math.Clamp(
                    (int)((sourcePoint.X - imageBounds.Left) * image.Width / imageBounds.Width),
                    0,
                    image.Width - 1);
                var sourceY = Math.Clamp(
                    (int)((sourcePoint.Y - imageBounds.Top) * image.Height / imageBounds.Height),
                    0,
                    image.Height - 1);
                var pixel = image.GetPixel(sourceX, sourceY);
                var alpha = (pixel.Alpha / 255.0) * paintAlpha;
                if (alpha <= 0)
                    continue;

                var source = RgbToDeviceCmyk(
                    pixel.Red / 255.0,
                    pixel.Green / 255.0,
                    pixel.Blue / 255.0);
                var backdrop = _deviceCmyk.Backdrop!.Get(x, y);
                var blended = isNormalBlend
                    ? source
                    : BlendDeviceCmykWithBackdropAlpha(
                        backdrop,
                        source,
                        blend,
                        _deviceCmyk.Backdrop!.GetAlpha(x, y));
                _deviceCmyk.Backdrop!.CompositeSourceOver(x, y, blended, alpha);
            }
        }
    }

    /// <summary>
    /// The context that draws straight onto the page bitmap, set by <see cref="SkiaRenderer"/>.
    /// Child contexts (pattern cells, groups, masks) draw onto canvases that are later
    /// replayed or composited elsewhere, so their device clip is not what the page shows.
    /// </summary>
    internal bool DrawsOnPageBitmap { get; init; }

    /// <inheritdoc cref="ImagePainter.PageGridPhase"/>
    internal SKPoint PageGridPhase { init => _images.PageGridPhase = value; }

    /// <summary>
    /// The whole page in this context's device pixels, or empty where a picture's place on the page
    /// is not known: pattern cells and soft-mask groups.
    /// </summary>
    internal SKRect PageInDevice { get; init; }

    /// <summary>The same page seen from a group bitmap whose corner is at this context's device pixel.</summary>
    private SKRect PageSeenFrom(int left, int top)
    {
        var page = PageInDevice;
        if (!page.IsEmpty)
            page.Offset(-left, -top);
        return page;
    }
}
