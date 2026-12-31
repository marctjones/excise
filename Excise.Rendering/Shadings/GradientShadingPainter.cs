using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Rendering.Canvas;
using SkiaSharp;

namespace Excise.Rendering.Shadings;

/// <summary>Draws the axial (type 2) and radial (type 3) shadings over the clip in force.</summary>
internal sealed class GradientShadingPainter
{
    private readonly PageCanvas _canvas;
    private readonly PdfDocument _document;
    private readonly RenderOptions _options;
    private readonly ShadingEntries _entries;
    private readonly ShadingRamps _ramps;

    internal GradientShadingPainter(
        PageCanvas canvas, PdfDocument document, RenderOptions options, ShadingEntries entries, ShadingRamps ramps)
    {
        _canvas = canvas;
        _document = document;
        _options = options;
        _entries = entries;
        _ramps = ramps;
    }

    internal bool PaintAxial(PdfDictionary shading, ShadingPaintState state)
    {
        // Get the coordinate array [x0, y0, x1, y1]
        var coords = _entries.Array(shading, "Coords");
        if (coords == null || coords.Count < 4)
            return false;

        var x0 = (float)coords.NumberAt(0, _document);
        var y0 = (float)coords.NumberAt(1, _document);
        var x1 = (float)coords.NumberAt(2, _document);
        var y1 = (float)coords.NumberAt(3, _document);

        var ramp = _ramps.Resolve(shading);
        var (extendStart, extendEnd) = _entries.Extend(shading);

        // The parameter range the clip needs: the projection of the clip
        // corners onto the axis, limited to [0, 1] on a side /Extend does
        // not enable (§8.7.4.5.3).
        var dx = (double)x1 - x0;
        var dy = (double)y1 - y0;
        var length2 = (dx * dx) + (dy * dy);
        // A zero-length axis defines no parameter, so no point has an s
        // to paint: MuPDF and Ghostscript draw nothing, with or without
        // /Extend.
        if (length2 < 1e-12)
            return false;

        if (extendStart && extendEnd)
        {
            // Both sides extended: Clamp is the whole rule.
            using var clamped = SKShader.CreateLinearGradient(
                new SKPoint(x0, y0), new SKPoint(x1, y1), ramp.Colors, ramp.Positions, SKShaderTileMode.Clamp);
            return DrawOverClip(clamped, state);
        }

        var bounds = _canvas.LocalClipBounds;
        double tMin = double.PositiveInfinity, tMax = double.NegativeInfinity;
        foreach (var corner in RectCorners(bounds))
        {
            var t = (((corner.X - x0) * dx) + ((corner.Y - y0) * dy)) / length2;
            tMin = Math.Min(tMin, t);
            tMax = Math.Max(tMax, t);
        }

        var range = new ShadingParameterRange(
            extendStart ? Math.Min(0, tMin) : 0,
            extendEnd ? Math.Max(1, tMax) : 1);
        var remapped = range.Remap(ramp);
        using var shader = SKShader.CreateLinearGradient(
            new SKPoint((float)(x0 + (range.Low * dx)), (float)(y0 + (range.Low * dy))),
            new SKPoint((float)(x0 + (range.High * dx)), (float)(y0 + (range.High * dy))),
            remapped.Colors,
            remapped.Positions,
            SKShaderTileMode.Decal);
        return DrawOverClip(shader, state);
    }

    internal bool PaintRadial(PdfDictionary shading, ShadingPaintState state)
    {
        // Get the coordinate array [x0, y0, r0, x1, y1, r1]
        var coords = _entries.Array(shading, "Coords");
        if (coords == null || coords.Count < 6)
            return false;

        var x0 = (float)coords.NumberAt(0, _document);
        var y0 = (float)coords.NumberAt(1, _document);
        var r0 = (float)coords.NumberAt(2, _document);
        var x1 = (float)coords.NumberAt(3, _document);
        var y1 = (float)coords.NumberAt(4, _document);
        var r1 = (float)coords.NumberAt(5, _document);

        var ramp = _ramps.Resolve(shading);
        var (extendStart, extendEnd) = _entries.Extend(shading);

        if (extendStart && extendEnd)
        {
            // Unbounded on both sides: Skia's conical gradient takes the
            // largest s with r(s) >= 0, which is §8.7.4.5.4 exactly.
            using var clamped = SKShader.CreateTwoPointConicalGradient(
                new SKPoint(x0, y0), r0, new SKPoint(x1, y1), r1,
                ramp.Colors, ramp.Positions, SKShaderTileMode.Clamp);
            return DrawOverClip(clamped, state);
        }

        var range = RadialParameterRange(x0, y0, r0, x1, y1, r1, extendStart, extendEnd, _canvas.LocalClipBounds);
        var dx = (double)x1 - x0;
        var dy = (double)y1 - y0;
        var dr = (double)r1 - r0;
        var low = new SKPoint((float)(x0 + (range.Low * dx)), (float)(y0 + (range.Low * dy)));
        var lowRadius = (float)Math.Max(0, r0 + (range.Low * dr));
        var high = new SKPoint((float)(x0 + (range.High * dx)), (float)(y0 + (range.High * dy)));
        var highRadius = (float)Math.Max(0, r0 + (range.High * dr));
        var remapped = range.Remap(ramp);

        // A point lies on up to two blend circles, s_a <= s_b. The colour
        // is the larger s in range. Skia takes the larger root (with
        // r >= 0) BEFORE tiling, so where s_b is past High it would leave
        // the point transparent although s_a is in range: the cone's end
        // disk and the shrinking sphere's annulus (#2217). The same
        // gradient read backwards takes s_a; drawn under the forward one
        // it fills exactly those points. With the end extended, s_b is in
        // range whenever s_a is, so one pass is the whole rule.
        using var forward = SKShader.CreateTwoPointConicalGradient(
            low, lowRadius, high, highRadius,
            remapped.Colors, remapped.Positions, SKShaderTileMode.Decal);
        if (extendEnd)
            return DrawOverClip(forward, state);

        var reversedRamp = remapped.Reversed();
        using var backward = SKShader.CreateTwoPointConicalGradient(
            high, highRadius, low, lowRadius,
            reversedRamp.Colors, reversedRamp.Positions, SKShaderTileMode.Decal);
        using var shader = SKShader.CreateCompose(backward, forward, SKBlendMode.SrcOver);
        return DrawOverClip(shader, state);
    }

    /// <summary>
    /// The finite parameter range [Low, High] whose blend circles cover every
    /// point of <paramref name="clip"/> that the enabled range covers. A side
    /// that is not extended stops at 0 or 1. An extended side stops where
    /// r(s) reaches 0 (no circle beyond it is painted), or at a bound past
    /// which no blend circle passes through the clip: a point p on circle s
    /// satisfies |s| * ||c1 - c0| - |r1 - r0|| &lt;= |p - c0| + |r0|.
    /// </summary>
    private static ShadingParameterRange RadialParameterRange(
        float x0, float y0, float r0, float x1, float y1, float r1,
        bool extendStart, bool extendEnd, SKRect clip)
    {
        // Past this bound one unit of s is below float precision of the
        // remapped [0, 1] for 8-bit colour; only near-degenerate cones
        // (|c1 - c0| == |r1 - r0|) reach it.
        const double MaxParameter = 1e4;

        var centreDistance = Math.Sqrt(((double)x1 - x0) * (x1 - x0) + ((double)y1 - y0) * (y1 - y0));
        var dr = (double)r1 - r0;
        var farthest = 0.0;
        foreach (var corner in RectCorners(clip))
            farthest = Math.Max(farthest, Math.Sqrt(((double)corner.X - x0) * (corner.X - x0) + ((double)corner.Y - y0) * (corner.Y - y0)));

        var slope = Math.Abs(centreDistance - Math.Abs(dr));
        var bound = slope > 1e-9
            ? Math.Min(MaxParameter, ((farthest + Math.Abs(r0)) / slope) + 1)
            : MaxParameter;

        var low = 0.0;
        if (extendStart)
            low = dr > 0 ? Math.Max(-bound, -r0 / dr) : -bound;

        var high = 1.0;
        if (extendEnd)
            high = dr < 0 ? Math.Min(bound, -r0 / dr) : bound;

        return new ShadingParameterRange(Math.Min(0, low), Math.Max(1, high));
    }

    private static SKPoint[] RectCorners(SKRect rect) =>
    [
        new(rect.Left, rect.Top), new(rect.Right, rect.Top),
        new(rect.Left, rect.Bottom), new(rect.Right, rect.Bottom),
    ];

    private bool DrawOverClip(SKShader shader, ShadingPaintState state)
    {
        var clipBounds = _canvas.LocalClipBounds;
        if (clipBounds.Width <= 0 || clipBounds.Height <= 0)
            return false;

        var alpha = state.Alpha;
        using var paint = new SKPaint
        {
            Shader = shader,
            BlendMode = alpha == 255 ? state.BlendMode : SKBlendMode.SrcOver,
            IsAntialias = _options.AntiAlias
        };

        if (alpha == 255)
        {
            _canvas.DrawRect(clipBounds, paint);
            return true;
        }

        using var layerPaint = new SKPaint
        {
            Color = SKColors.White.WithAlpha(alpha),
            BlendMode = state.BlendMode,
            IsAntialias = _options.AntiAlias
        };
        _canvas.SaveLayer(clipBounds, layerPaint);
        try
        {
            _canvas.DrawRect(clipBounds, paint);
        }
        finally
        {
            _canvas.Restore();
        }

        return true;
    }
}
