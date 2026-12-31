using Excise.Rendering.Canvas;
using System.Diagnostics.CodeAnalysis;
using Excise.Rendering.Images;
using Excise.Rendering.Skia;
using SkiaSharp;
using static Excise.Rendering.Images.DeviceMapping;
using static Excise.Rendering.Skia.PremulPixels;

namespace Excise.Rendering.Transparency;

/// <summary>
/// The bitmap that a page or a transparency group is drawn into and, inside a DeviceCMYK transparency group,
/// the CMYK copy of its colors. This is the only type that writes the copy, so that the two stay in step.
///
/// <para>Skia paints RGB into the bitmap and knows nothing of the copy. DeviceCMYK paint goes to both here,
/// pixel by pixel, because its blending needs the inks underneath (ISO 32000-2 §11.3.4). What Skia painted is
/// folded into the copy (<see cref="SyncCmyk"/>) before the copy is read.</para>
/// </summary>
internal sealed class PagePixels : IDeviceCmykImageTarget, IDisposable
{
    private readonly PageCanvas _canvas;
    private readonly SKBitmap? _bitmap;
    private readonly DeviceCmykBackdrop? _cmyk;
    private readonly CmykConverter _colors;

    // The bitmap is a transparency group's on the page, not the page's own. Both start transparent: the page
    // is a group too, and the paper goes under it last (§11.4.7).
    private readonly bool _isGroup;

    // The page's pixels that CMYK paint left partly transparent, for MixInksWithPaper; null while there are none.
    private bool[]? _halfInked;
    private bool _keepsShapeAtZeroAlpha;
    // What a non-isolated group was seeded from, in the parent's pixels.
    private DeviceCmykBackdrop? _seededFrom;
    // The backdrop every element of a knockout group composites with; null outside one.
    private DeviceCmykBackdrop? _knockoutInitial;

    // Depth of Skia layers whose contents must NOT write around the layer (#1395).
    private int _containedDraws;
    private int _openLayers;

    public PagePixels(
        PageCanvas canvas,
        SKBitmap? bitmap,
        bool isGroup,
        bool keepsCmyk,
        CmykConverter colors,
        bool antiAlias)
    {
        _canvas = canvas;
        _bitmap = bitmap;
        _isGroup = isGroup;
        _cmyk = keepsCmyk && bitmap != null ? new DeviceCmykBackdrop(bitmap.Width, bitmap.Height) : null;
        _colors = colors;
        Coverage = new PathCoverage(antiAlias);
    }

    /// <summary>The bitmap; null where nothing that is drawn can be read back, as in a pattern cell.</summary>
    public SKBitmap? Bitmap => _bitmap;

    public PathCoverage Coverage { get; }

    /// <summary>A DeviceCMYK transparency group is being drawn, the page's own or one on it.</summary>
    [MemberNotNullWhen(true, nameof(_bitmap), nameof(_cmyk), nameof(Bitmap))]
    public bool KeepsCmyk => _cmyk != null;

    public bool IsInKnockoutGroup => _knockoutInitial != null;

    /// <summary>
    /// DeviceCMYK paint goes straight into the bitmap and its copy, bypassing the Skia layer stack. That bypass
    /// is what let a soft-masked group's contents escape the layer the mask was applied to (#1395), so it is
    /// off in <see cref="DrawContained"/>.
    /// </summary>
    [MemberNotNullWhen(true, nameof(_bitmap), nameof(_cmyk), nameof(Bitmap))]
    public bool WritesDirectly => KeepsCmyk && _containedDraws == 0;

    /// <summary>A pixel's inks in the CMYK copy; ask only while <see cref="KeepsCmyk"/>.</summary>
    internal DeviceCmykColor InkAt(int x, int y) => _cmyk!.Get(x, y);

    public Span<byte> Bytes => SkiaBitmapPixelBuffer.GetWritableSpan(_bitmap!);

    public void Dispose() => Coverage.Dispose();

    #region Regions

    /// <summary>The bitmap's pixels that a shape with these device bounds can touch, one more on each side for
    /// its soft edge.</summary>
    public SKRectI PixelsAround(SKRect device) => new(
        Math.Clamp((int)Math.Floor(device.Left) - 1, 0, _bitmap!.Width),
        Math.Clamp((int)Math.Floor(device.Top) - 1, 0, _bitmap.Height),
        Math.Clamp((int)Math.Ceiling(device.Right) + 1, 0, _bitmap.Width),
        Math.Clamp((int)Math.Ceiling(device.Bottom) + 1, 0, _bitmap.Height));

    /// <summary>The part of a region inside the canvas clip's bounding box (#2273).</summary>
    public SKRectI WithinClip(SKRectI region)
    {
        var clip = _canvas.DeviceClipBounds;
        return new SKRectI(
            Math.Max(region.Left, clip.Left),
            Math.Max(region.Top, clip.Top),
            Math.Min(region.Right, clip.Right),
            Math.Min(region.Bottom, clip.Bottom));
    }

    /// <summary>
    /// Runs <paramref name="draw"/> inside a Skia layer that holds only what Skia itself draws: CMYK paint
    /// still writes straight to the bitmap.
    /// </summary>
    public void DrawInLayer(Action draw)
    {
        _openLayers++;
        try
        {
            draw();
        }
        finally
        {
            _openLayers--;
        }
    }

    /// <summary>
    /// False inside a layer with a clip that is no rectangle: reading its shape
    /// (<see cref="PathCoverage.MultiplyByClip(SKBitmap, SKRectI, PageCanvas, SKBitmap)"/>) would paint the
    /// layer white, so Skia has to do the drawing there.
    /// </summary>
    public bool CanApplyClip => _openLayers == 0 || _canvas.IsClipRect;

    /// <summary>
    /// A group's soft mask (one byte per pixel of the region, null for none) times the shape of the
    /// canvas clip, which the group's own canvas does not have. Unchanged for a rectangular clip:
    /// <see cref="WithinClip"/> has cut the region to it.
    /// </summary>
    public byte[]? WithClipShape(byte[]? maskPlane, SKRectI region)
    {
        if (_canvas.IsClipRect)
            return maskPlane;

        if (maskPlane == null)
        {
            maskPlane = new byte[region.Width * region.Height];
            Array.Fill(maskPlane, (byte)255);
        }

        PathCoverage.MultiplyByClip(maskPlane, region, _canvas, _bitmap!);
        return maskPlane;
    }

    /// <summary>
    /// Runs <paramref name="rows"/> over the rows of a region. A page drawn for paper has tens of millions
    /// of pixels, so large regions are shared out over the processors: no pixel depends on another.
    /// One region at a time only, because the viewer draws several parts of a page side by side already (#2312).
    /// </summary>
    private void ForRows(SKRectI region, RowAction rows)
    {
        var workers = Environment.ProcessorCount;
        if ((long)region.Width * region.Height < MinimumSharedPixels || workers < 2 ||
            Interlocked.CompareExchange(ref s_isSharing, 1, 0) != 0)
        {
            rows(region.Top, region.Bottom, _colors);
            return;
        }

        try
        {
            var bands = Math.Min(region.Height, workers * 4);
            Parallel.For(0, bands, band => rows(
                region.Top + (int)((long)region.Height * band / bands),
                region.Top + (int)((long)region.Height * (band + 1) / bands),
                _colors.ForAnotherThread()));
        }
        finally
        {
            Volatile.Write(ref s_isSharing, 0);
        }
    }

    private delegate void RowAction(int top, int bottom, CmykConverter colors);

    private const int MinimumSharedPixels = 250_000;
    private static int s_isSharing;

    public static bool HasNoPixels(SKRectI region) => region.Right <= region.Left || region.Bottom <= region.Top;

    #endregion

    #region Keeping the copy in step

    /// <summary>
    /// Runs <paramref name="draw"/>, which opens a Skia layer, with everything it draws kept in that layer,
    /// where the group's <c>/SMask</c>, <c>/ca</c> and <c>/BM</c> can act on it (#1395). The layer's result is
    /// folded into the copy afterwards, over <paramref name="localBounds"/>, or over the clip when the group
    /// has no usable <c>/BBox</c>.
    /// </summary>
    public void DrawContained(SKRect? localBounds, Action draw)
    {
        var clip = _canvas.DeviceClipBounds;
        var region = WithinClip(PixelsAround(localBounds is { } bounds
            ? _canvas.TotalMatrix.MapRect(bounds)
            : new SKRect(clip.Left, clip.Top, clip.Right, clip.Bottom)));

        _containedDraws++;
        try
        {
            draw();
        }
        finally
        {
            _containedDraws--;
        }

        if (!HasNoPixels(region))
            SyncCmyk(region);
    }

    /// <summary>Folds everything Skia painted into the copy, before the group is composited.</summary>
    public void SyncCmyk()
    {
        if (KeepsCmyk)
            SyncCmyk(new SKRectI(0, 0, _bitmap.Width, _bitmap.Height));
    }

    /// <summary>
    /// Folds what Skia painted in RGB into the CMYK copy, over one region. The bitmap holds only paint, never
    /// paper, so the color goes in as it is with the pixel's own alpha, and whoever composites the bitmap
    /// applies that alpha once (#1395, #1510).
    ///
    /// <para>Pixels the CMYK paths wrote agree with the copy, within 12 units, and keep their exact inks.
    /// Pixels without paint are skipped, which leaves the backdrop alone that a non-isolated group was seeded
    /// with (#1505) or that a knockout group put back (§11.4.6).</para>
    ///
    /// <para>⚠️ <c>Set</c> replaces color AND alpha, so a partially transparent pixel of a group is recorded at
    /// its own alpha rather than at the union with the backdrop it overwrites. That is right just before the
    /// group is composited, and an approximation where the value is used AS a backdrop (#1513).</para>
    /// </summary>
    public void SyncCmyk(SKRectI region)
    {
        if (!KeepsCmyk)
            return;

        _canvas.Flush();
        var rowBytes = _bitmap.RowBytes;
        ForRows(region, (top, bottom, colors) =>
        {
            var pixels = Bytes;

            // The copy's RGB, memoised for the last color seen: regions are mostly runs of one color, and since
            // #2250 this runs before every CMYK paint on the page.
            var memoKey = ulong.MaxValue;
            (double R, double G, double B) memoRgb = default;

            for (var y = top; y < bottom; y++)
            {
                for (var x = region.Left; x < region.Right; x++)
                {
                    var offset = (y * rowBytes) + (x * 4);
                    var rawAlpha = pixels[offset + 3];
                    if (rawAlpha == 0)
                        continue;

                    var key = _cmyk.Key(x, y);
                    if (key != memoKey)
                    {
                        memoKey = key;
                        memoRgb = colors.ToRgb(_cmyk.Get(x, y));
                    }

                    if (Agrees(pixels, offset, memoRgb) && AlphaAgrees(rawAlpha, x, y))
                        continue;

                    _cmyk.Set(
                        x,
                        y,
                        colors.FromRgb(
                            Unpremultiply(pixels[offset], rawAlpha) / 255.0,
                            Unpremultiply(pixels[offset + 1], rawAlpha) / 255.0,
                            Unpremultiply(pixels[offset + 2], rawAlpha) / 255.0),
                        rawAlpha / 255.0);
                }
            }
        });
    }

    /// <summary>
    /// <see cref="SyncCmyk(SKRectI)"/> on the PAGE, just before a DeviceCMYK path reads the copy there (#2250).
    /// A child group folds RGB paint in before it composites (#1511, #2201), but the page never completes, so
    /// the next CMYK paint met the backdrop as it was before that paint: a hairline over a dark shading left a
    /// light seam (pdf.js bug1703683). A group keeps its own sync points (#1510), and a knockout group's copy
    /// holds its initial backdrop on purpose.
    /// </summary>
    public void SyncPageCmykBeforeRead(SKRectI region)
    {
        if (!_isGroup && !IsInKnockoutGroup && !HasNoPixels(region))
            SyncCmyk(region);
    }

    /// <summary>
    /// The page's last step on a page whose group is DeviceCMYK (§11.4.7): what CMYK paint left partly
    /// transparent is mixed with the paper in inks, so that half-transparent black is the same as 50% black
    /// (#2172). What Skia painted stays, for the paper that goes under everything afterwards.
    /// </summary>
    public void MixInksWithPaper(SKColor paper)
    {
        if (!KeepsCmyk || _halfInked == null || paper.Alpha < 255)
            return;

        _canvas.Flush();
        var rowBytes = _bitmap.RowBytes;
        var w = _colors.FromRgb(paper.Red / 255.0, paper.Green / 255.0, paper.Blue / 255.0);
        var halfInked = _halfInked;
        ForRows(new SKRectI(0, 0, _bitmap.Width, _bitmap.Height), (top, bottom, colors) =>
        {
            var pixels = Bytes;
            for (var y = top; y < bottom; y++)
            {
                for (var x = 0; x < _bitmap.Width; x++)
                {
                    var offset = (y * rowBytes) + (x * 4);
                    var rawAlpha = pixels[offset + 3];
                    if (rawAlpha is 0 or 255 || !halfInked[(y * _bitmap.Width) + x])
                        continue;

                    var ink = _cmyk.Get(x, y);
                    if (!Agrees(pixels, offset, colors.ToRgb(ink)) || !AlphaAgrees(rawAlpha, x, y))
                        continue;

                    var a = _cmyk.GetAlpha(x, y);
                    var (r, g, b) = colors.ToRgb(new DeviceCmykColor(
                        (a * ink.C) + ((1 - a) * w.C),
                        (a * ink.M) + ((1 - a) * w.M),
                        (a * ink.Y) + ((1 - a) * w.Y),
                        (a * ink.K) + ((1 - a) * w.K)));
                    Write(pixels, offset, ToByte(r), ToByte(g), ToByte(b), 255);
                }
            }
        });

        _bitmap.NotifyPixelsChanged();
    }

    // Whether a pixel still shows what the CMYK copy holds, or Skia painted over it since.
    private static bool Agrees(ReadOnlySpan<byte> pixels, int offset, (double R, double G, double B) copy)
    {
        var alpha = pixels[offset + 3];
        return Math.Abs(Unpremultiply(pixels[offset], alpha) - ToByte(copy.R)) +
               Math.Abs(Unpremultiply(pixels[offset + 1], alpha) - ToByte(copy.G)) +
               Math.Abs(Unpremultiply(pixels[offset + 2], alpha) - ToByte(copy.B)) <= 12;
    }

    // A group's copy may hold the alpha of its backdrop too; the page has none.
    private bool AlphaAgrees(byte alpha, int x, int y) =>
        _isGroup || Math.Abs(alpha - (_cmyk!.GetAlpha(x, y) * 255)) <= 2;

    /// <summary>
    /// The inks of a pixel, estimated from its RGB where no copy is kept. A fully transparent pixel carries no
    /// ink at all.
    /// </summary>
    public DeviceCmykColor EstimateInk(ReadOnlySpan<byte> pixels, int offset)
    {
        var alpha = pixels[offset + 3];
        return alpha == 0
            ? new DeviceCmykColor(0, 0, 0, 0)
            : _colors.FromRgb(
                pixels[offset] / (double)alpha,
                pixels[offset + 1] / (double)alpha,
                pixels[offset + 2] / (double)alpha);
    }

    /// <summary>Composites <paramref name="color"/> onto one pixel of the copy, and shows the result in the
    /// bitmap.</summary>
    private void CompositePixel(
        Span<byte> pixels, int offset, int x, int y, DeviceCmykColor color, double alpha, CmykConverter colors)
    {
        _cmyk!.CompositeSourceOver(x, y, color, alpha);
        var (r, g, b) = colors.ToRgb(_cmyk.Get(x, y));
        var outAlpha = ToByte(alpha + (pixels[offset + 3] / 255.0 * (1 - alpha)));
        Write(pixels, offset, ToByte(r), ToByte(g), ToByte(b), outAlpha);
        if (!_isGroup && outAlpha < 255)
            (_halfInked ?? StartHalfInked())[(y * _bitmap!.Width) + x] = true;
    }

    // Several threads may paint rows of one page, so the first of them to get here decides.
    private bool[] StartHalfInked()
    {
        Interlocked.CompareExchange(ref _halfInked, new bool[_bitmap!.Width * _bitmap.Height], null);
        return _halfInked;
    }

    /// <summary>
    /// §11.4.6: puts a knockout group's initial backdrop back under one pixel, which leaves the pixel itself
    /// without paint, so the element drawn next replaces what was there.
    /// </summary>
    private void KnockOutPixel(Span<byte> pixels, int offset, int x, int y)
    {
        _cmyk!.Set(x, y, _knockoutInitial!.Get(x, y), _knockoutInitial.GetAlpha(x, y));
        pixels.Slice(offset, 4).Clear();
    }

    #endregion

    #region Paths

    /// <summary>
    /// Fills or strokes a path in DeviceCMYK, blending with the inks underneath. False when that is Skia's to
    /// do; ask only while <see cref="WritesDirectly"/>.
    /// </summary>
    /// <param name="overprints"> #634: zero source components leave that colorant unchanged. Requires Normal
    /// blend, so this never interacts with the blend modes. </param>
    public bool TryPaintPath(
        SKPath path, DeviceCmykColor source, float alpha, SKBlendMode blendMode, StrokeSettings? stroke, bool overprints)
    {
        if (!WritesDirectly || !CanApplyClip || !CmykBlending.TryMap(blendMode, out var blend))
            return false;

        var matrix = _canvas.TotalMatrix;
        var region = WithinClip(PixelsAround(PathCoverage.DeviceBounds(path, matrix, stroke)));
        if (HasNoPixels(region))
            return true;

        SyncPageCmykBeforeRead(region);
        var mask = Coverage.Rasterize(path, matrix, region, stroke);
        if (!_canvas.IsClipRect)
            PathCoverage.MultiplyByClip(mask, region, _canvas, _bitmap);
        _canvas.Flush();

        // Bulk pixel access: one managed span over the mask and one over the bitmap instead of a
        // GetPixel/SetPixel P/Invoke per pixel. Both bitmaps are premultiplied Rgba8888 with no color space: -
        // reading: premultiplication never changes the alpha byte, so byte offset 3 yields exactly what
        // GetPixel(x, y).Alpha returned — and alpha is the only channel this loop ever reads; - writing:
        // SetPixel on such a bitmap stores round(channel*alpha/255) per channel with the alpha byte unchanged,
        // replicated bit-exactly by PremulPixels.Write (pinned exhaustively over all 256x256 (alpha, channel)
        // pairs by DeviceCmykBlendPixelContractTests).
        var maskRowBytes = mask.RowBytes;
        var rowBytes = _bitmap.RowBytes;
        ForRows(region, (top, bottom, colors) =>
        {
            var maskPixels = mask.GetPixelSpan();
            var pixels = Bytes;
            for (var y = top; y < bottom; y++)
            {
                for (var x = region.Left; x < region.Right; x++)
                {
                    var maskAlpha = maskPixels[((y - region.Top) * maskRowBytes) + ((x - region.Left) * 4) + 3];
                    if (maskAlpha == 0)
                        continue;

                    var offset = (y * rowBytes) + (x * 4);
                    var coverage = maskAlpha / 255.0;
                    var effectiveAlpha = Math.Clamp(alpha * coverage, 0, 1);
                    if (effectiveAlpha <= 0)
                    {
                        if (IsInKnockoutGroup)
                            KnockOutPixel(pixels, offset, x, y);
                        else if (_keepsShapeAtZeroAlpha)
                            KeepShapePixel(pixels, offset, x, y, coverage, colors);
                        continue;
                    }

                    var backdrop = _cmyk.Get(x, y);
                    if (IsInKnockoutGroup)
                    {
                        KnockOutPixel(pixels, offset, x, y);
                        backdrop = _cmyk.Get(x, y);
                    }

                    var painted = overprints
                        ? CmykBlending.MergeOverprintZeroComponents(backdrop, source)
                        : CmykBlending.BlendWithBackdropAlpha(backdrop, source, blend, _cmyk.GetAlpha(x, y));
                    CompositePixel(pixels, offset, x, y, painted, effectiveAlpha, colors);
                }
            }
        });

        // SetPixel bumped the bitmap's generation per write; raw span writes do not, so invalidate once for any
        // downstream consumer that snapshots the bitmap (e.g. transparency-group backdrop seeding).
        _bitmap.NotifyPixelsChanged();
        return true;
    }

    /// <summary>The shape an element at zero alpha leaves in a non-isolated group inside a knockout
    /// group.</summary>
    private void KeepShapePixel(
        Span<byte> pixels, int offset, int x, int y, double coverage, CmykConverter colors)
    {
        var (r, g, b) = colors.ToRgb(_cmyk!.Get(x, y));
        var dstAlpha = pixels[offset + 3] / 255.0;
        var outAlpha = Math.Clamp(coverage, 0, 1) + (dstAlpha * (1 - Math.Clamp(coverage, 0, 1)));
        Write(pixels, offset, ToByte(r), ToByte(g), ToByte(b), ToByte(outAlpha));
    }

    #endregion

    #region Pictures

    /// <summary>
    /// Paints a picture, which Skia has just drawn into the bitmap, into the copy as well. The bitmap is left
    /// as Skia drew it.
    /// </summary>
    public void CompositeImage(SKBitmap image, int imageWidth, int imageHeight, SKPaint imagePaint)
    {
        if (!WritesDirectly ||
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

        var region = PixelsAround(deviceBounds);
        if (HasNoPixels(region) || !TryInvertAffine(matrix, out var inverse))
            return;

        // #2250. The image itself is already in the bitmap (drawn just before this call), so the sync covers
        // only what was there before it plus the image; the composite below then overwrites the image's own
        // pixels.
        SyncPageCmykBeforeRead(region);

        var paintAlpha = imagePaint.Color.Alpha / 255.0;
        if (!CmykBlending.TryMap(imagePaint.BlendMode, out var blend))
            return;

        var isRgba = image is { ColorType: SKColorType.Rgba8888, AlphaType: SKAlphaType.Premul or SKAlphaType.Opaque };
        var imageRowBytes = image.RowBytes;
        ForRows(region, (top, bottom, colors) =>
        {
            var imagePixels = isRgba ? image.GetPixelSpan() : [];
            for (var y = top; y < bottom; y++)
            {
                for (var x = region.Left; x < region.Right; x++)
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
                    // An opaque pixel's bytes are its color; only the others need Skia to work it out.
                    var at = (sourceY * imageRowBytes) + (sourceX * 4);
                    var pixel = isRgba && imagePixels[at + 3] == 255
                        ? new SKColor(imagePixels[at], imagePixels[at + 1], imagePixels[at + 2])
                        : image.GetPixel(sourceX, sourceY);
                    var alpha = (pixel.Alpha / 255.0) * paintAlpha;
                    if (alpha <= 0)
                        continue;

                    var source = colors.FromRgb(
                        pixel.Red / 255.0,
                        pixel.Green / 255.0,
                        pixel.Blue / 255.0);
                    var blended = CmykBlending.BlendWithBackdropAlpha(
                        _cmyk.Get(x, y), source, blend, _cmyk.GetAlpha(x, y));
                    _cmyk.CompositeSourceOver(x, y, blended, alpha);
                }
            }
        });
    }

    /// <summary>
    /// Turns the tints of a picture into the colors to draw: each colorant it names takes the picture's tint
    /// (zero included), the others keep what is under it. With <paramref name="intoCopy"/> the merged inks go
    /// into the copy too; without, the inks underneath are estimated from RGB.
    /// </summary>
    /// <param name="tints">A tint a color channel, coverage in alpha; its corner at the region's
    /// corner.</param>
    /// <param name="channels">The process colorant (0 C, 1 M, 2 Y, 3 K) of each color channel.</param>
    public void MergeTints(SKBitmap tints, SKRectI region, int[] channels, float fillAlpha, bool intoCopy)
    {
        if (intoCopy)
            SyncPageCmykBeforeRead(region); // #2250
        _canvas.Flush();
        var pixels = Bytes;
        var rowBytes = _bitmap!.RowBytes;
        var tintPixels = SkiaBitmapPixelBuffer.GetWritableSpan(tints);
        Span<double> components = stackalloc double[4];
        for (var y = region.Top; y < region.Bottom; y++)
        {
            for (var x = region.Left; x < region.Right; x++)
            {
                var tintOffset = ((y - region.Top) * tints.RowBytes) + ((x - region.Left) * 4);
                var coverageByte = tintPixels[tintOffset + 3];
                if (coverageByte == 0)
                    continue;

                var backdrop = intoCopy ? _cmyk!.Get(x, y) : EstimateInk(pixels, (y * rowBytes) + (x * 4));
                components[0] = backdrop.C;
                components[1] = backdrop.M;
                components[2] = backdrop.Y;
                components[3] = backdrop.K;
                for (var i = 0; i < channels.Length; i++)
                    components[channels[i]] = tintPixels[tintOffset + i] / (double)coverageByte;

                var merged = new DeviceCmykColor(components[0], components[1], components[2], components[3]);
                var (r, g, b) = _colors.ToRgb(merged);
                var coverage = coverageByte / 255.0 * fillAlpha;
                if (intoCopy)
                    _cmyk!.CompositeSourceOver(x, y, merged, coverage);
                Write(tintPixels, tintOffset, ToByte(r), ToByte(g), ToByte(b), ToByte(coverage));
            }
        }

        tints.NotifyPixelsChanged();
    }

    #endregion

    #region Groups

    /// <summary>
    /// Makes this the pixels of a transparency group on <paramref name="parent"/>, whose corner is the region's
    /// corner. A non-isolated group starts from the backdrop it is painted on (§11.4.4), which goes into the
    /// copy only: the bitmap holds what the group itself painted.
    /// </summary>
    public void BeginGroup(PagePixels parent, SKRectI region, bool isIsolated, bool isKnockout)
    {
        _keepsShapeAtZeroAlpha = parent.IsInKnockoutGroup && !isIsolated;
        if (!isIsolated)
        {
            // The enclosing knockout group's INITIAL backdrop when there is one: §11.4.6's note that a
            // non-isolated group nested in a knockout group takes the OUTER group's initial backdrop, not its
            // immediate one.
            _seededFrom = parent._knockoutInitial ?? parent._cmyk;
            if (_seededFrom != null)
                _cmyk?.CopyRegionFrom(_seededFrom, region.Left, region.Top, region.Width, region.Height);
        }

        if (isKnockout)
            _knockoutInitial = _cmyk?.Clone();
    }

    /// <summary>
    /// Composite a finished DeviceCMYK child group onto this bitmap and its copy. <paramref name="maskPlane"/>,
    /// when present, is the group's soft mask in device space aligned with the group's bitmap (one byte per
    /// pixel); it multiplies the group alpha BEFORE the zero-alpha skip, so a fully masked-out pixel never
    /// triggers the knockout reset below (#1395).
    ///
    /// <para>What a NON-isolated group was seeded from is removed from the group's accumulated colour before
    /// the group is composited (§11.4.4, #1504) — see <see cref="CmykBlending.RemoveInitialBackdrop"/>. That is
    /// the very backdrop it was seeded from, not a re-derivation of it.</para>
    ///
    /// <para><c>/AIS</c> (alpha is shape) is not read. Outside a knockout parent shape and opacity multiply
    /// into the same composite alpha, so it cannot change this result; inside one it would select which of the
    /// two the knockout test uses.</para>
    /// </summary>
    public void CompositeGroup(
        PagePixels group, SKPointI corner, SKBlendMode blendMode, float alpha, byte[]? maskPlane)
    {
        if (!KeepsCmyk || !group.KeepsCmyk || !CmykBlending.TryMap(blendMode, out var blend))
            return;

        // #1402: raw premultiplied bytes, not GetPixel/SetPixel per pixel — each call marshals through
        // SKBitmap.Info — over a region that is routinely the FULL PAGE (measured: 57 group compositions at
        // 1275x1650 = ~120M pixel visits on the #1402 fixture, none of them from the mesh shading the issue
        // named). It is byte-identical: GetPixel's .Alpha is unaffected by premultiplication (raw alpha byte ==
        // straight alpha byte), and PremulPixels.Write is pinned exhaustively equal to SetPixel by
        // DeviceCmykBlendPixelContractTests.
        var invocationAlpha = Math.Clamp(alpha, 0, 1);
        var groupWidth = group._bitmap.Width;
        var groupRowBytes = group._bitmap.RowBytes;

        _canvas.Flush();
        var rowBytes = _bitmap.RowBytes;
        var region = SKRectI.Create(corner.X, corner.Y, groupWidth, group._bitmap.Height);
        var onPage = SKRectI.Intersect(region, new SKRectI(0, 0, _bitmap.Width, _bitmap.Height));
        ForRows(onPage, (top, bottom, colors) =>
        {
            var groupPixels = group.Bytes;
            var pixels = Bytes;
            for (var y = top; y < bottom; y++)
            {
                var groupY = y - region.Top;
                for (var x = onPage.Left; x < onPage.Right; x++)
                {
                    var groupX = x - region.Left;

                    // The group's OWN accumulated alpha: §11.4.4's agn, the result alpha of the group compositing
                    // function. The group bitmap starts transparent and only the group's contents paint into it — a
                    // non-isolated group's seed goes into the CMYK copy, never here — so this byte excludes the
                    // backdrop. It is what the removal step needs, and it is NOT `pixelAlpha` below, which has the
                    // invocation's /ca and /SMask folded in; those apply to the finished group as an object
                    // (§11.6.6), after the group compositing function has returned.
                    var groupAlpha = groupPixels[(groupY * groupRowBytes) + (groupX * 4) + 3] / 255.0;

                    // §11.4.6 knocks out on SHAPE, not on opacity: inside a knockout group each element is
                    // composited against the group's INITIAL backdrop wherever the element has shape, so an element
                    // at /ca 0 contributes no colour and still erases its predecessor. Shape here is the group's
                    // own coverage (and the mask, which #1395 deliberately folds in before the skip so a fully
                    // masked-out pixel triggers no reset); the invocation's /ca is opacity and belongs only to the
                    // colour composite below.
                    //
                    // #1514: with this skip still keyed on the alpha that has /ca in it, a /ca 0 element was
                    // dropped before it could knock anything out and the PRECEDING element survived — Ghent
                    // GWG161's "Opacity (0%)" cell then failed on red 122.5 against a floor of 40.
                    var shape = groupAlpha;
                    if (maskPlane != null)
                        shape *= maskPlane[(groupY * groupWidth) + groupX] / 255.0;
                    var pixelAlpha = shape * invocationAlpha;
                    if (shape <= 0 || (pixelAlpha <= 0 && !IsInKnockoutGroup))
                        continue;

                    // §11.4.4 backdrop removal, BEFORE anything below can write to this pixel of the copy: in the
                    // non-knockout case the group was seeded from this very copy, which the composite mutates pixel
                    // by pixel, so C0 has to be read while this pixel still holds what was seeded (#1504).
                    var source = group._cmyk.Get(groupX, groupY);
                    // groupAlpha == 1 is both the common case (an opaque group hides its backdrop, so removal is a
                    // no-op) and the one where the a0 derivation is 0/0 — short-circuited here so the parent
                    // backdrop is not even read for it.
                    if (group._seededFrom != null && groupAlpha < 1)
                    {
                        source = CmykBlending.RemoveInitialBackdrop(
                            source,
                            group._cmyk.GetAlpha(groupX, groupY),
                            groupAlpha,
                            group._seededFrom.Get(x, y));
                    }

                    var offset = (y * rowBytes) + (x * 4);
                    if (IsInKnockoutGroup)
                        KnockOutPixel(pixels, offset, x, y);

                    // The knockout reset has run; a zero-opacity element contributes no colour beyond it (#1514).
                    // Deliberately AFTER the reset, and after the §11.4.4 removal above, which must read C0 while
                    // this pixel still holds what was seeded (#1504).
                    if (pixelAlpha <= 0)
                        continue;

                    var blended = CmykBlending.BlendWithBackdropAlpha(
                        _cmyk.Get(x, y), source, blend, _cmyk.GetAlpha(x, y));
                    CompositePixel(pixels, offset, x, y, blended, pixelAlpha, colors);
                }
            }
        });

        _bitmap.NotifyPixelsChanged();
    }

    #endregion
}
