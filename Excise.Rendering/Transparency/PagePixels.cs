using System.Diagnostics.CodeAnalysis;
using Excise.Rendering.Images;
using Excise.Rendering.Paper;
using SkiaSharp;
using static Excise.Rendering.Images.DeviceMapping;
using static Excise.Rendering.Transparency.PremulPixels;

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
    private readonly SKColor _paper;

    // The bitmap is a transparency GROUP's, cleared to transparent, rather than the page's, which a
    // DeviceCMYK-group page clears to the paper colour (SkiaRenderer.RenderPage's startsInDeviceCmykGroup
    // branch).
    //
    // This is the property that decides WHICH sync is correct (#1510): a page bitmap is cleared to paper and
    // nothing lowers its alpha afterwards, so resolving partial alpha against paper is right there and a
    // zero-alpha pixel would be a truth to record; a group bitmap starts empty, so an unpainted pixel carries
    // no information at all and must be left alone. (Measured over the #1510 fixtures: the page-flavoured sync
    // met 0 pixels below alpha 255 while running on a page bitmap, against 25,600 partial and 14,600 zero-alpha
    // pixels when it was wrongly running on a group bitmap. On the page the two syncs therefore agree in
    // practice — the dispatch is what keeps that from being load-bearing.)
    //
    // Constructor-set and readonly on purpose: a group bitmap and the fact that it is one are two halves of one
    // decision, and #1510 exists because they were made in different places.
    private readonly bool _isGroup;

    // Set by BeginGroup. #1395: a group composited as a whole starts EMPTY, which changes what "this paint
    // cannot change the backdrop" means; see TryPaintPath.
    private bool _isContainedGroup;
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
        SKColor paper,
        bool antiAlias)
    {
        _canvas = canvas;
        _bitmap = bitmap;
        _isGroup = isGroup;
        _cmyk = keepsCmyk && bitmap != null ? new DeviceCmykBackdrop(bitmap.Width, bitmap.Height) : null;
        _colors = colors;
        _paper = paper;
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
    /// Folds Skia-RGB paint in the bitmap into the CMYK copy, over one region, choosing the sync that matches
    /// what the bitmap IS (#1510).
    ///
    /// <para>The two syncs differ only where the bitmap's alpha is below 255 — at alpha 255 they store the same
    /// colour and the same alpha — so this choice is exactly the choice of what a partially or fully
    /// transparent pixel MEANS. On the page bitmap it means "partly covered paper", which <see
    /// cref="SyncPageCmyk"/> resolves; in a group bitmap it means "the group has not painted here", which <see
    /// cref="SyncGroupCmyk"/> leaves alone.</para>
    /// </summary>
    public void SyncCmyk(SKRectI region)
    {
        if (!KeepsCmyk)
            return;

        _canvas.Flush();
        if (_isGroup)
            SyncGroupCmyk(_bitmap, _cmyk, region);
        else
            SyncPageCmyk(_bitmap, _cmyk, region);
    }

    /// <summary>
    /// Folds RGB paint on the PAGE bitmap into the CMYK copy over a region, just before a DeviceCMYK path reads
    /// the copy there (#2250).
    ///
    /// <para>On a page whose own group is DeviceCMYK, everything Skia paints in RGB (shadings, patterns,
    /// DeviceRGB/Gray fills, text) lands only in the bitmap. A child group folds such paint in before it
    /// composites (#1511, #2201); the page never completes, so nothing did. The next CMYK paint then composited
    /// against the backdrop as it was before that paint: a <c>0 0 0 1 K</c> hairline over a dark shading wrote
    /// the hairline over white back into the bitmap, a light seam (pdf.js bug1703683).</para>
    ///
    /// <para>Pixels the CMYK paths wrote agree with the copy and the sync keeps them (its 12-unit tolerance),
    /// so CMYK-exact colour survives. Page bitmap only: a group bitmap keeps its own sync points (#1510), and a
    /// knockout group's copy holds its initial backdrop on purpose.</para>
    /// </summary>
    public void SyncPageCmykBeforeRead(SKRectI region)
    {
        if (!_isGroup && !IsInKnockoutGroup && !HasNoPixels(region))
            SyncCmyk(region);
    }

    private void SyncPageCmyk(SKBitmap bitmap, DeviceCmykBackdrop cmyk, SKRectI region)
    {
        // #1425/#1426: GetPixel returns STRAIGHT (unpremultiplied) colour from the raw premultiplied bytes this
        // bitmap actually stores, so reproducing its output needs an actual unpremultiply, not just re-deriving
        // the formula in premultiplied terms (that changes the skip-threshold comparison's behaviour materially
        // at low alpha -- SyncDeviceCmykBackdropFromRootBitmapPixelContractTests caught it). Unpremultiply
        // matches SKBitmap.GetPixel's own unpremultiply to within 1/255 in the rare case they diverge at all
        // (measured: 322/65280 value/alpha pairs, always by exactly 1), which only ever flips this function's
        // approximate 12-unit skip threshold at an exact tie (measured: 1/200,000 random trials) -- see that
        // test file for both measurements.
        var rowBytes = bitmap.RowBytes;
        ForRows(region, (top, bottom, colors) =>
        {
            var pixels = Bytes;

            // The copy's bitmap RGB, memoised for the last colour seen: backdrop regions are mostly runs of one
            // colour, and since #2250 this runs before every page-level CMYK paint.
            var memoKey = ulong.MaxValue;
            (byte R, byte G, byte B) memoRgb = default;

            for (var y = top; y < bottom; y++)
            {
                for (var x = region.Left; x < region.Right; x++)
                {
                    var offset = (y * rowBytes) + (x * 4);
                    var rawAlpha = pixels[offset + 3];
                    var straightR = Unpremultiply(pixels[offset], rawAlpha);
                    var straightG = Unpremultiply(pixels[offset + 1], rawAlpha);
                    var straightB = Unpremultiply(pixels[offset + 2], rawAlpha);

                    var key = cmyk.Key(x, y);
                    if (key != memoKey)
                    {
                        var (retainedR, retainedG, retainedB) = ShownRgb(cmyk.Get(x, y), cmyk.GetAlpha(x, y), colors);
                        memoKey = key;
                        memoRgb = (ToByte(retainedR), ToByte(retainedG), ToByte(retainedB));
                    }

                    if (Math.Abs(straightR - memoRgb.R) +
                        Math.Abs(straightG - memoRgb.G) +
                        Math.Abs(straightB - memoRgb.B) <= 12)
                    {
                        continue;
                    }

                    var alpha = rawAlpha / 255.0;
                    var r = (straightR / 255.0 * alpha) + (1 - alpha);
                    var g = (straightG / 255.0 * alpha) + (1 - alpha);
                    var b = (straightB / 255.0 * alpha) + (1 - alpha);
                    cmyk.Set(x, y, colors.FromRgb(r, g, b), alpha);
                }
            }
        });
    }

    /// <summary>
    /// Fold Skia-RGB paint in a CHILD group bitmap into the child's CMYK copy (#1395).
    ///
    /// <para>Differs from <see cref="SyncPageCmyk"/> in the one way a group bitmap differs from a page bitmap:
    /// it starts TRANSPARENT, not on paper. That sync mixes a partially transparent pixel with white (it is
    /// resolving the page's paper), and the composite then applies the same alpha again — a 50% black soft
    /// shadow would come out 25% dark. Here the straight colour and the pixel's own alpha are stored as they
    /// are, so the composite applies the alpha exactly once.</para>
    ///
    /// <para>Pixels the CMYK paths wrote already agree with the copy (within the same 12-unit tolerance), so
    /// CMYK-exact colour is kept; fully transparent pixels carry nothing and are skipped, which leaves a
    /// non-isolated group's seeded backdrop alone where the group did not paint. That last property is what
    /// makes this — and not <see cref="SyncPageCmyk"/> — the sync a child group may run BEFORE seeding a nested
    /// group (#1505), and since #1510 the sync it runs in EVERY position, chosen by <see
    /// cref="SyncCmyk(SKRectI)"/>. Knockout makes it more correct rather than merely different: a knocked-out
    /// pixel has the group's INITIAL backdrop in the copy and alpha 0 in the bitmap (§11.4.6), so it survives
    /// to be the backdrop a nested blend acts on.</para>
    ///
    /// <para>⚠️ <c>Set</c> replaces colour AND alpha, so a partially transparent pixel is recorded at its own
    /// alpha rather than at the union with the backdrop it overwrites. That is the right shape for the
    /// pre-composite call (the composite applies the alpha exactly once) and a known approximation where the
    /// value is consumed AS a backdrop — #1513, which #1510 gives two more call sites and does not
    /// change.</para>
    /// </summary>
    private void SyncGroupCmyk(SKBitmap bitmap, DeviceCmykBackdrop cmyk, SKRectI region)
    {
        var rowBytes = bitmap.RowBytes;
        ForRows(region, (top, bottom, colors) =>
        {
            var pixels = Bytes;
            for (var y = top; y < bottom; y++)
            {
                for (var x = region.Left; x < region.Right; x++)
                {
                    var offset = (y * rowBytes) + (x * 4);
                    var rawAlpha = pixels[offset + 3];
                    if (rawAlpha == 0)
                        continue;

                    var straightR = Unpremultiply(pixels[offset], rawAlpha);
                    var straightG = Unpremultiply(pixels[offset + 1], rawAlpha);
                    var straightB = Unpremultiply(pixels[offset + 2], rawAlpha);

                    var (retainedR, retainedG, retainedB) = colors.ToRgb(cmyk.Get(x, y));
                    if (Math.Abs(straightR - ToByte(retainedR)) +
                        Math.Abs(straightG - ToByte(retainedG)) +
                        Math.Abs(straightB - ToByte(retainedB)) <= 12)
                    {
                        continue;
                    }

                    cmyk.Set(
                        x,
                        y,
                        colors.FromRgb(straightR / 255.0, straightG / 255.0, straightB / 255.0),
                        rawAlpha / 255.0);
                }
            }
        });
    }

    /// <summary>
    /// The colour a pixel of the CMYK copy shows in THIS bitmap. A group bitmap stores the group's own colour
    /// and alpha, so the colour is written as it is and the alpha travels in the pixel (the enclosing composite
    /// applies it). The page bitmap is opaque paper, so there the page group's result has to be composited with
    /// the paper here, in the group's blending space (ISO 32000-2 §11.4.7): <c>C = (1 - αg) × W + αg × Cg</c>,
    /// where the page group itself starts from a TRANSPARENT backdrop (α0 = 0), which is why an unpainted pixel
    /// of the copy has alpha 0. Writing <c>Cg</c> without <c>αg</c> drew a <c>/ca 0.5</c> black fill as solid
    /// black on every DeviceCMYK page group (#2172).
    /// </summary>
    private (double R, double G, double B) ShownRgb(DeviceCmykColor color, double alpha, CmykConverter colors)
    {
        if (_isGroup || alpha >= 1)
            return colors.ToRgb(color);

        var a = Math.Clamp(alpha, 0, 1);
        var w = colors.FromRgb(_paper.Red / 255.0, _paper.Green / 255.0, _paper.Blue / 255.0);
        return colors.ToRgb(new DeviceCmykColor(
            (a * color.C) + ((1 - a) * w.C),
            (a * color.M) + ((1 - a) * w.M),
            (a * color.Y) + ((1 - a) * w.Y),
            (a * color.K) + ((1 - a) * w.K)));
    }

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
        var (r, g, b) = ShownRgb(_cmyk.Get(x, y), _cmyk.GetAlpha(x, y), colors);
        var outAlpha = alpha + (pixels[offset + 3] / 255.0 * (1 - alpha));
        Write(pixels, offset, ToByte(r), ToByte(g), ToByte(b), ToByte(outAlpha));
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

        var zeroInkChangesNothing =
            CmykBlending.IsZeroInk(source) &&
            // #1395: "zero ink under a retained-backdrop blend changes nothing" holds when the destination IS
            // the backdrop — the page. It does NOT hold inside a group buffer, which starts empty: the paint
            // still contributes the group's SHAPE, and skipping it leaves the group with alpha 0 everywhere, so
            // the whole group disappears. Measured on Ghent GWG168's "Outer Glow" cell (Fm4: `0 0 0 0 k` under
            // /BM /Screen): group bitmap alphaMin=alphaMax=0, and the pale inner square both oracles draw was
            // missing entirely.
            !_isContainedGroup &&
            !IsInKnockoutGroup &&
            blend is not (null or
                PdfBlendMode.Difference or PdfBlendMode.Exclusion or PdfBlendMode.Hue or
                PdfBlendMode.Saturation or PdfBlendMode.Color or PdfBlendMode.Luminosity);
        var blackLeavesPaper =
            CmykBlending.IsFullBlackInk(source) && blend is PdfBlendMode.Overlay or PdfBlendMode.SoftLight;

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

                    if (zeroInkChangesNothing)
                        continue;

                    var backdrop = _cmyk.Get(x, y);
                    if (blackLeavesPaper && CmykBlending.IsZeroInk(backdrop))
                        continue;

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
    /// <param name="isContained"> The group stands for one of the #1395 invocations: a soft mask, <c>/ca</c> or
    /// <c>/BM</c> acts on it as a whole. </param>
    public void BeginGroup(PagePixels parent, SKRectI region, bool isIsolated, bool isKnockout, bool isContained)
    {
        _isContainedGroup = isContained;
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
                    if (group._isContainedGroup && pixelAlpha < 1)
                        CompositeContainedGroupPixel(pixels, offset, x, y, blended, pixelAlpha, colors);
                    else
                        CompositePixel(pixels, offset, x, y, blended, pixelAlpha, colors);
                }
            }
        });

        _bitmap.NotifyPixelsChanged();
    }

    /// <summary>
    /// The CMYK copy carries INK, not paper: where nothing has painted yet its alpha is 0, so Get() returns the
    /// group's own colour at FULL strength and a partial group alpha never lightens toward the page. (Painting
    /// straight onto the page has the same problem; <see cref="ShownRgb"/> composites with the paper there,
    /// #2172.) For a GROUP the alpha is applied here, to the bitmap's own colour. Measured on Ghent GWG168's
    /// drop shadow: group alpha 0.75 x mask 0.45 produced solid black where mutool and Ghostscript both draw
    /// light grey.
    /// </summary>
    private void CompositeContainedGroupPixel(
        Span<byte> pixels, int offset, int x, int y, DeviceCmykColor color, double alpha, CmykConverter colors)
    {
        _cmyk!.CompositeSourceOver(x, y, color, alpha);
        var dstAlpha = pixels[offset + 3];
        var dstR = Unpremultiply(pixels[offset], dstAlpha) / 255.0;
        var dstG = Unpremultiply(pixels[offset + 1], dstAlpha) / 255.0;
        var dstB = Unpremultiply(pixels[offset + 2], dstAlpha) / 255.0;
        var (r, g, b) = colors.ToRgb(color);
        Write(
            pixels,
            offset,
            ToByte((r * alpha) + (dstR * (1 - alpha))),
            ToByte((g * alpha) + (dstG * (1 - alpha))),
            ToByte((b * alpha) + (dstB * (1 - alpha))),
            ToByte(alpha + (dstAlpha / 255.0 * (1 - alpha))));
    }

    #endregion
}
