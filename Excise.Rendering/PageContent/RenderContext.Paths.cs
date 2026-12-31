using Excise.Content;
using Excise.Objects.ColorSpaces;
using Excise.Rendering.Skia;
using Excise.Rendering.Transparency;
using SkiaSharp;

namespace Excise.Rendering.PageContent;

internal partial class RenderContext
{
    #region Path Construction

    // Path coordinates can be large in producer coordinate systems that
    // immediately scale down through the CTM. Keep a finite guard for hostile
    // ±FLT_MAX conformance probes, but do not use the stricter matrix-component
    // limit here or valid scaled content collapses into a corner.
    private void MoveTo(double x, double y)
    {
        _currentPath ??= new SKPath();
        _currentPath.MoveTo(ClampPathCoordinate(x), ClampPathCoordinate(y));
    }

    private void LineTo(double x, double y)
    {
        _currentPath ??= new SKPath();
        _currentPath.LineTo(ClampPathCoordinate(x), ClampPathCoordinate(y));
    }

    private void CurveTo(double x1, double y1, double x2, double y2, double x3, double y3)
    {
        _currentPath ??= new SKPath();
        _currentPath.CubicTo(
            ClampPathCoordinate(x1), ClampPathCoordinate(y1),
            ClampPathCoordinate(x2), ClampPathCoordinate(y2),
            ClampPathCoordinate(x3), ClampPathCoordinate(y3));
    }

    private void CurveToV(double x2, double y2, double x3, double y3)
    {
        // v operator: current point replicated as first control point
        if (_currentPath == null) return;
        var last = _currentPath.LastPoint;
        _currentPath.CubicTo(
            last.X,
            last.Y,
            ClampPathCoordinate(x2),
            ClampPathCoordinate(y2),
            ClampPathCoordinate(x3),
            ClampPathCoordinate(y3));
    }

    private void CurveToY(double x1, double y1, double x3, double y3)
    {
        // y operator: endpoint replicated as second control point
        _currentPath ??= new SKPath();
        var endX = ClampPathCoordinate(x3);
        var endY = ClampPathCoordinate(y3);
        _currentPath.CubicTo(ClampPathCoordinate(x1), ClampPathCoordinate(y1), endX, endY, endX, endY);
    }

    private void ClosePath()
    {
        _currentPath?.Close();
    }

    private void Rectangle(double x, double y, double w, double h)
    {
        _currentPath ??= new SKPath();
        var x0 = ClampPathCoordinate(x);
        var y0 = ClampPathCoordinate(y);
        var x1 = ClampPathCoordinate(x + w);
        var y1 = ClampPathCoordinate(y + h);

        _currentPath.MoveTo(x0, y0);
        _currentPath.LineTo(x1, y0);
        _currentPath.LineTo(x1, y1);
        _currentPath.LineTo(x0, y1);
        _currentPath.Close();
    }

    private const float PathCoordinateMax = 10_000_000f;

    private static float ClampPathCoordinate(double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) return 0f;
        if (v > PathCoordinateMax) return PathCoordinateMax;
        if (v < -PathCoordinateMax) return -PathCoordinateMax;
        return (float)v;
    }

    #endregion

    #region Path Painting

    // #2386 step 6c: line style is the walker's, the one interpreter of w, J, j, M, d and the
    // ExtGState line entries (step 6h removed the renderer's copy). What excise draws that is
    // not content (a synthesized appearance) has no walker and strokes at the §8.4.1 initial
    // values.
    private double CurrentLineWidth => _walker?.LineWidth ?? 1;
    private int CurrentLineCap => _walker?.LineCap ?? 0;
    private int CurrentLineJoin => _walker?.LineJoin ?? 0;
    private float CurrentMiterLimit => _walker is { } w ? (float)w.MiterLimit : 10;
    private float CurrentDashPhase => _walker is { } w ? (float)w.Dash.Phase : 0;

    // #2386 step 6d: the CTM and the pattern spaces are the walker's too. Drawing that is not
    // content (a synthesized appearance) is in the page's default space.
    private SKMatrix CurrentCtm => _walker is { } w ? ToSkMatrix(w.Ctm) : SKMatrix.Identity;

    private static SKMatrix ToSkMatrix(ContentTransform t)
        => new((float)t.A, (float)t.C, (float)t.E, (float)t.B, (float)t.D, (float)t.F, 0, 0, 1);

    private double[]? _dashSource;
    private float[]? _dashFloats;

    private float[]? CurrentDashArray
    {
        get
        {
            if (_walker is not { } w)
                return null;
            var dash = w.Dash.Array;
            if (!ReferenceEquals(dash, _dashSource))
            {
                _dashSource = dash;
                _dashFloats = dash == null ? null : Array.ConvertAll(dash, v => (float)v);
            }

            return _dashFloats;
        }
    }

    /// <summary>
    /// Build the Skia dash <see cref="SKPathEffect"/> for the current state, or
    /// null for a solid line. Skia requires an even number of positive intervals;
    /// PDF allows an odd-length array (it repeats), so we double it.
    /// </summary>
    private SKPathEffect? CreateDashEffect()
    {
        var arr = CurrentDashArray;
        if (arr == null || arr.Length == 0) return null;

        var intervals = arr;
        if (intervals.Length % 2 != 0)
        {
            intervals = new float[arr.Length * 2];
            Array.Copy(arr, 0, intervals, 0, arr.Length);
            Array.Copy(arr, 0, intervals, arr.Length, arr.Length);
        }
        if (intervals.All(v => v <= 0)) return null;

        try { return SKPathEffect.CreateDash(intervals, CurrentDashPhase); }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex)) { return null; }   // never let a degenerate dash array abort rendering
    }

    /// <summary>
    /// Adds the device-space coverage of a path about to be painted inside a
    /// Type 3 CharProc to the active text-clip collector (Tr 4-7, #514).
    /// Fill coverage is the path itself; stroke coverage is the stroke's
    /// fill outline. Device space makes the collected shape indifferent to
    /// the CharProc's internal q/Q/cm churn — RenderType3Glyph maps it back
    /// to the text object's user space once the glyph state is restored.
    /// </summary>
    private void CollectType3ClipCoverage(SKPath path, SKPaint? strokeGeometry)
    {
        if (_type3ClipCollector == null)
            return;

        SKPath? outline = null;
        try
        {
            var source = path;
            if (strokeGeometry != null)
            {
                outline = new SKPath();
                if (!strokeGeometry.GetFillPath(path, outline))
                    return;
                source = outline;
            }

            using var deviceSpace = new SKPath();
            source.Transform(_canvas.TotalMatrix, deviceSpace);
            deviceSpace.FillType = source.FillType;
            if (deviceSpace.IsEmpty)
                return;

            // Painting inside the CharProc is bounded by the clip in effect
            // there — most importantly the d1 bbox clip — so the glyph's clip
            // contribution must be bounded the same way.
            var clipBounds = _canvas.DeviceClipBounds;
            using var clipRectPath = new SKPath();
            clipRectPath.AddRect(SKRect.Create(
                clipBounds.Left, clipBounds.Top, clipBounds.Width, clipBounds.Height));
            using var bounded = deviceSpace.Op(clipRectPath, SKPathOp.Intersect);
            if (bounded != null)
            {
                if (!bounded.IsEmpty)
                    AppendAsWinding(_type3ClipCollector, bounded);
                return;
            }

            // Op failed (degenerate geometry): keep the unbounded shape —
            // over-inclusive clip coverage is the safe fallback.
            AppendAsWinding(_type3ClipCollector, deviceSpace);
        }
        finally
        {
            outline?.Dispose();
        }
    }

    /// <summary>
    /// The collector holds shapes from many operations under one nonzero fill
    /// (ApplyPendingTextClipPath clips with it), so each shape goes in as contours
    /// that cover the same area under nonzero. Appended as they are, an even-odd
    /// shape's hole would fill back in (#2424). Op's results are always even-odd.
    /// </summary>
    private static void AppendAsWinding(SKPath collector, SKPath shape)
    {
        using var winding = shape.ToWinding();
        collector.AddPath(winding ?? shape, SKPathAddMode.Append);
    }

    /// <summary>
    /// Stroke parameters only, for computing stroke COVERAGE geometry via
    /// GetFillPath — no color/blend, and deliberately no dash effect: a
    /// dashed stroke's coverage is a subset of the solid outline, and an
    /// over-inclusive clip shape is the safe approximation for the (already
    /// pathological) dashed-stroke-inside-a-clipping-Type 3-glyph case.
    /// </summary>
    private SKPaint CreateStrokeGeometryPaint()
        => CurrentStrokeSettings(ResolvePathStrokeWidth(), dash: null).CreatePaint();

    /// <summary>The line style of the current graphics state, at <paramref name="width"/>.</summary>
    private StrokeSettings CurrentStrokeSettings(float width, SKPathEffect? dash)
        => StrokeSettings.FromPdf(width, CurrentLineCap, CurrentLineJoin, CurrentMiterLimit, dash);

    /// <summary>
    /// The area a stroke of <paramref name="path"/> covers, as a path to fill: width,
    /// caps, joins, miter limit and dash applied (#2229). A zero-width line is the
    /// thinnest line the device can draw (§8.4.3.2), taken here as one device pixel.
    /// </summary>
    private SKPath? CreateStrokeOutline(SKPath path)
    {
        var matrix = _canvas.TotalMatrix;
        var scale = (float)Math.Max(
            Math.Sqrt(matrix.ScaleX * matrix.ScaleX + matrix.SkewY * matrix.SkewY),
            Math.Sqrt(matrix.SkewX * matrix.SkewX + matrix.ScaleY * matrix.ScaleY));
        if (!(scale > 0) || float.IsInfinity(scale))
            return null;

        using var paint = CreateStrokeGeometryPaint();
        if (paint.StrokeWidth <= 0)
            paint.StrokeWidth = 1f / scale;
        using var dash = CreateDashEffect();
        if (dash != null)
            paint.PathEffect = dash;

        var outline = new SKPath();
        if (!paint.GetFillPath(path, outline, scale) || outline.IsEmpty)
        {
            outline.Dispose();
            return null;
        }

        outline.FillType = SKPathFillType.Winding;
        return outline;
    }

    private void StrokePath() => PaintCurrentPath(fillRule: null, stroke: true);

    private void FillPath(bool evenOdd) => PaintCurrentPath(FillRule(evenOdd), stroke: false);

    private void FillAndStroke(bool evenOdd) => PaintCurrentPath(FillRule(evenOdd), stroke: true);

    private static SKPathFillType FillRule(bool evenOdd)
        => evenOdd ? SKPathFillType.EvenOdd : SKPathFillType.Winding;

    /// <summary>
    /// Fills the current path under <paramref name="fillRule"/> (null: no fill), then strokes
    /// it, and consumes it.
    /// </summary>
    private void PaintCurrentPath(SKPathFillType? fillRule, bool stroke)
    {
        if (_currentPath == null) return;

        ApplyPendingClipToCurrentPath();
        if (fillRule is { } rule)
            _currentPath.FillType = rule;

        if (_type3ClipCollector != null)
        {
            if (fillRule != null)
                CollectType3ClipCoverage(_currentPath, null);
            if (stroke)
            {
                using var geometry = CreateStrokeGeometryPaint();
                CollectType3ClipCoverage(_currentPath, geometry);
            }
        }

        // A clip-only Type 3 glyph pass (Tr 7) ends here: its coverage has been collected.
        if (!_type3ClipOnlyPass)
        {
            if (fillRule != null)
            {
                if (stroke && StrokeShowsWhatIsUnder())
                    PaintFillBesideStroke(_currentPath);
                else
                    PaintFill(_currentPath, isAlsoStroked: stroke);
            }
            if (stroke)
                PaintStroke(_currentPath);
        }

        _currentPath.Dispose();
        _currentPath = null;
    }

    private void PaintFill(SKPath path, bool isAlsoStroked)
    {
        // Widening moves the path itself, so a path that is stroked next keeps its place.
        var ruleOpacity = isAlsoStroked ? 1 : WidenThinRule(path);

        if (CurrentFillPatternName != null)
        {
            RenderFillPattern(path);
            return;
        }

        using var paint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            Color = CurrentFillColor.WithAlpha((byte)(CurrentFillAlpha * ruleOpacity * 255)),
            BlendMode = CurrentBlendMode,
            IsAntialias = _options.AntiAlias
        };

        // #2271: a spot paint records its shares; a process overprint over one recomposes.
        var spotPaint = BeginSpotOverprintPaint(path, stroke: null);
        if (!TryPaintDeviceCmykBlendPath(path, CurrentFillDeviceCmyk, CurrentFillAlpha * ruleOpacity, stroke: null) &&
            !TryPaintDeviceCmykOverprintPath(path, CurrentFillDeviceCmyk, CurrentFillAlpha * ruleOpacity, stroke: null))
        {
            RenderWithCurrentSoftMask(() => _canvas.DrawPath(path, paint), paint);
        }

        _rgbOverprint.End(path, spotPaint);
    }

    /// <summary>
    /// Whether the fill of a fill-and-stroke would show through its stroke. ISO 32000-2
    /// §11.7.4.4 makes the two one knockout group, so it must not. An opaque stroke hides the
    /// fill anyway, which is nearly every page and needs nothing more. Not the exception, equal
    /// alphas with overprint on, where the fill's inks stay under the stroke. Not a pattern
    /// either: the gaps between a tiling's marks show the fill.
    /// </summary>
    private bool StrokeShowsWhatIsUnder()
        => (CurrentStrokeAlpha < 1 || CurrentBlendMode != SKBlendMode.SrcOver || CurrentSoftMask != null) &&
           CurrentStrokePatternName == null &&
           !(CurrentStrokeOverprint && CurrentFillOverprint && CurrentStrokeAlpha == CurrentFillAlpha);

    /// <summary>
    /// Fills <paramref name="path"/> except where its stroke goes, which leaves the stroke to
    /// blend with what was under the shape: the knockout group's result without a layer.
    /// </summary>
    private void PaintFillBesideStroke(SKPath path)
    {
        // Half of a line thinner than a pixel hides nothing that could be seen.
        var width = ResolvePathStrokeWidth();
        var matrix = _canvas.TotalMatrix;
        var isThin = width * width * Math.Abs((matrix.ScaleX * matrix.ScaleY) - (matrix.SkewX * matrix.SkewY)) < 1;
        using var outline = isThin ? null : CreateStrokeOutline(path);
        if (outline == null)
        {
            PaintFill(path, isAlsoStroked: true);
            return;
        }

        // Paper takes shapes and has no clip that cuts out. On screen the clip is the surer way:
        // path operations can fail or be slow on a path with many lines.
        if (_canvas.IsCollecting)
        {
            using var beside = path.Op(outline, SKPathOp.Difference);
            PaintFill(beside ?? path, isAlsoStroked: true);
            return;
        }

        _canvas.Save();
        _canvas.ClipPath(outline, SKClipOperation.Difference, _options.AntiAlias);
        PaintFill(path, isAlsoStroked: true);
        _canvas.Restore();
    }

    // The values of J (Table 54).
    private const int RoundCap = 1;
    private const int SquareCap = 2;

    private void PaintStroke(SKPath path)
    {
        using var dots = TakeDots(path);
        if (dots != null)
        {
            if (CurrentLineCap == RoundCap)
                PaintStrokedPath(dots, isDashed: false);
            if (path.IsEmpty)
                return;
        }
        PaintStrokedPath(path, isDashed: true);
    }

    /// <summary>
    /// ISO 32000-2 §8.5.3.2: a subpath whose points are all the same is a dot when the line ends are round, dashed
    /// or not, and nothing when they aren't. Skia paints a square for square ends, and drops the dashed dot.
    /// Moves those subpaths out of <paramref name="path"/>; null when there is none.
    /// </summary>
    private SKPath? TakeDots(SKPath path)
    {
        if (path.VerbCount < 2 || CurrentLineCap != SquareCap && !(CurrentLineCap == RoundCap && CurrentDashArray is { Length: > 0 }))
            return null;

        using var rest = new SKPath { FillType = path.FillType };
        var found = new SKPath();
        using var pieces = new SKPath();
        var points = new SKPoint[4];
        void Finish()
        {
            // A lone move is no subpath to paint; a closed one is.
            var isDot = pieces.VerbCount > 1 && pieces.Bounds is { Width: 0, Height: 0 };
            (isDot ? found : rest).AddPath(pieces);
            pieces.Reset();
        }

        using (var segments = path.CreateRawIterator())
        {
            SKPathVerb verb;
            while ((verb = segments.Next(points)) != SKPathVerb.Done)
            {
                switch (verb)
                {
                    case SKPathVerb.Move: Finish(); pieces.MoveTo(points[0]); break;
                    case SKPathVerb.Line: pieces.LineTo(points[1]); break;
                    case SKPathVerb.Quad: pieces.QuadTo(points[1], points[2]); break;
                    case SKPathVerb.Conic: pieces.ConicTo(points[1], points[2], segments.ConicWeight()); break;
                    case SKPathVerb.Cubic: pieces.CubicTo(points[1], points[2], points[3]); break;
                    case SKPathVerb.Close: pieces.Close(); break;
                }
            }
        }
        Finish();
        if (found.IsEmpty)
        {
            found.Dispose();
            return null;
        }
        path.Reset();
        path.AddPath(rest);
        path.FillType = rest.FillType;
        return found;
    }

    private void PaintStrokedPath(SKPath path, bool isDashed)
    {
        if (CurrentStrokePatternName != null && RenderStrokePattern(path))
            return;

        var strokeWidth = ResolvePathStrokeWidth();
        var lineOpacity = AlignThinLines(path, ref strokeWidth);
        using var dash = isDashed ? CreateDashEffect() : null;
        var stroke = CurrentStrokeSettings(strokeWidth, dash);

        using var paint = stroke.CreatePaint();
        paint.Color = CurrentStrokeColor.WithAlpha((byte)(CurrentStrokeAlpha * lineOpacity * 255));
        paint.BlendMode = CurrentBlendMode;
        paint.IsAntialias = _options.AntiAlias;

        // #2271: a spot paint records its shares; a process overprint over one recomposes.
        var spotPaint = BeginSpotOverprintPaint(path, stroke);
        if ((_pixels.IsInKnockoutGroup || !TryPaintDeviceCmykBlendPath(path, CurrentStrokeDeviceCmyk, CurrentStrokeAlpha * lineOpacity, stroke)) &&
            !TryPaintDeviceCmykOverprintPath(path, CurrentStrokeDeviceCmyk, CurrentStrokeAlpha * lineOpacity, stroke))
        {
            RenderWithCurrentSoftMask(() => _canvas.DrawPath(path, paint), paint);
        }

        _rgbOverprint.End(path, spotPaint);
    }

    /// <summary>
    /// #2595: a filled rectangle thinner than a device pixel, as word processors draw
    /// underlines and table rules, covers so little of any pixel that it fades or
    /// vanishes. Move it onto one row or column of pixels (ISO 32000-2 §10.6,
    /// automatic stroke adjustment) and return how dark to paint it: in full from
    /// half a pixel thick, and below that as dark as it is thick, which is what
    /// Poppler does. Only a long rectangle painted opaque: dots stay as they are,
    /// and overlapping translucent fills would darken.
    /// </summary>
    private float WidenThinRule(SKPath path)
    {
        if (!_options.AntiAlias || CurrentFillAlpha < 1 || CurrentBlendMode != SKBlendMode.SrcOver)
            return 1;

        var matrix = _canvas.TotalMatrix;
        var upright = matrix.SkewX == 0 && matrix.SkewY == 0;
        if (!upright && (matrix.ScaleX != 0 || matrix.ScaleY != 0))
            return 1;

        var device = matrix.MapRect(path.Bounds);
        var thin = Math.Min(device.Width, device.Height);
        if (thin is <= 0 or >= 1 || Math.Max(device.Width, device.Height) < 3 || !path.IsRect)
            return 1;

        if (device.Height < 1)
        {
            device.Top = MathF.Floor(device.MidY);
            device.Bottom = device.Top + 1;
        }
        else
        {
            device.Left = MathF.Floor(device.MidX);
            device.Right = device.Left + 1;
        }

        if (!matrix.TryInvert(out var inverse))
            return 1;

        var fillType = path.FillType;
        path.Reset();
        path.AddRect(inverse.MapRect(device));
        path.FillType = fillType;
        return thin >= 0.5f ? 1 : Math.Max(thin, 0.125f);
    }

    /// <summary>
    /// #2595: the same for a stroked line or border thinner than a device pixel: centre
    /// it on one row or column of pixels, one pixel wide, and return how dark to paint
    /// it. That is in full from a quarter of a pixel, so that a hairline border shows as
    /// it does in Poppler and Apple's renderer, and fainter below that, so that a page
    /// drawn as a thumbnail does not fill up with lines. Only opaque paths made of
    /// upright lines: a curve or a slanted line keeps its true width, unless the file sets
    /// stroke adjustment (/SA true). ISO 32000-1 §10.6.5 then asks for one full pixel for any line, so
    /// those are also in full down to a sixteenth of a pixel.
    /// </summary>
    private float AlignThinLines(SKPath path, ref float strokeWidth)
    {
        if (!_options.AntiAlias || strokeWidth <= 0 || CurrentStrokeAlpha < 1 ||
            CurrentBlendMode != SKBlendMode.SrcOver)
            return 1;

        var matrix = _canvas.TotalMatrix;
        var upright = matrix.SkewX == 0 && matrix.SkewY == 0;
        if (!upright && (matrix.ScaleX != 0 || matrix.ScaleY != 0))
            return 1;

        var scaleX = Math.Abs(upright ? matrix.ScaleX : matrix.SkewX);
        var scaleY = Math.Abs(upright ? matrix.ScaleY : matrix.SkewY);
        var thin = strokeWidth * scaleX;
        if (thin is not (> 0 and < 1) || Math.Abs(scaleX - scaleY) > 0.01f * scaleX || !matrix.TryInvert(out var inverse))
            return 1;

        var adjusts = _walker is { StrokeAdjustment: true };
        var darkness = Math.Clamp(thin * (adjusts ? 16 : 4), 0.125f, 1);
        if (path.SegmentMasks != SKPathSegmentMask.Line)
            return KeepShape(ref strokeWidth);

        using var aligned = new SKPath { FillType = path.FillType };
        var contour = new List<SKPoint>();
        var points = new SKPoint[4];
        using (var segments = path.CreateRawIterator())
        {
            SKPathVerb verb;
            while ((verb = segments.Next(points)) != SKPathVerb.Done)
            {
                switch (verb)
                {
                    case SKPathVerb.Move:
                        if (!AddAlignedContour(aligned, contour, closed: false, inverse))
                            return KeepShape(ref strokeWidth);
                        contour.Add(matrix.MapPoint(points[0]));
                        break;
                    case SKPathVerb.Line:
                        contour.Add(matrix.MapPoint(points[1]));
                        break;
                    case SKPathVerb.Close:
                        // A line after a close starts where the closed contour did.
                        var start = contour[0];
                        if (!AddAlignedContour(aligned, contour, closed: true, inverse))
                            return KeepShape(ref strokeWidth);
                        contour.Add(start);
                        break;
                    default:
                        return 1;
                }
            }
        }

        if (!AddAlignedContour(aligned, contour, closed: false, inverse))
            return KeepShape(ref strokeWidth);
        if (aligned.IsEmpty)
            return 1;

        path.Reset();
        path.AddPath(aligned);
        path.FillType = aligned.FillType;
        strokeWidth = 1 / scaleX;
        return darkness;

        float KeepShape(ref float width)
        {
            if (!adjusts)
                return 1;
            width = 1 / scaleX;
            return darkness;
        }
    }

    /// <summary>
    /// Adds <paramref name="contour"/> (device space) to <paramref name="path"/> with each
    /// line centred on its pixels, and empties it. False when a line in it is slanted.
    /// </summary>
    private static bool AddAlignedContour(SKPath path, List<SKPoint> contour, bool closed, SKMatrix inverse)
    {
        const float level = 0.01f;
        var count = contour.Count;
        if (count < 2)
        {
            contour.Clear();
            return true;
        }

        var aligned = contour.ToArray();
        for (var i = 0; i < (closed ? count : count - 1); i++)
        {
            var next = (i + 1) % count;
            var (a, b) = (contour[i], contour[next]);
            var vertical = Math.Abs(a.X - b.X) <= level;
            var horizontal = Math.Abs(a.Y - b.Y) <= level;
            if (!vertical && !horizontal)
                return false;
            if (vertical && !horizontal)
                aligned[i].X = aligned[next].X = MathF.Floor((a.X + b.X) / 2) + 0.5f;
            else if (horizontal && !vertical)
                aligned[i].Y = aligned[next].Y = MathF.Floor((a.Y + b.Y) / 2) + 0.5f;
        }

        path.MoveTo(inverse.MapPoint(aligned[0]));
        for (var i = 1; i < count; i++)
            path.LineTo(inverse.MapPoint(aligned[i]));
        if (closed)
            path.Close();
        contour.Clear();
        return true;
    }

    /// <summary>
    /// Paints a path in DeviceCMYK where the page keeps the inks of its pixels: it blends with
    /// them, and overprint leaves them as they are.
    /// </summary>
    private bool TryPaintDeviceCmykBlendPath(
        SKPath path,
        DeviceCmykColor? sourceCmyk,
        float alpha,
        StrokeSettings? stroke)
        => _pixels.WritesDirectly &&
           sourceCmyk is { } source &&
           CurrentSoftMask == null &&
           _pixels.TryPaintPath(path, source, alpha, CurrentBlendMode, stroke, IsOverprintActive(StyleOf(stroke)));

    /// <summary>
    /// True when overprint's "zero component leaves the backdrop colorant
    /// unchanged" rule applies to the given paint style (#634, ISO 32000-1
    /// §8.6.7 + Table 58). In every case /OP (strokes) or /op (fills) must be
    /// set and the blend mode must be Normal (overprint belongs to the opaque
    /// imaging model; PDF consumers apply it only under Normal blending). The
    /// colour space then decides the mode:
    /// <list type="bullet">
    /// <item><b>DeviceCMYK</b> (incl. a named space that resolves to it):
    /// the component skip applies only under nonzero overprint mode (/OPM 1).
    /// Under /OPM 0 every DeviceCMYK component — zeros included — paints, i.e.
    /// knocks out.</item>
    /// <item><b>Separation / DeviceN</b>: the colorants the space does not
    /// name are left unchanged whenever overprint is on, INDEPENDENT of /OPM.
    /// The tint transform has already mapped the colour into the alternate
    /// DeviceCMYK (see TryEvaluateTintTransformToDeviceCmyk); the same
    /// zero-component merge then reproduces "unnamed process colorants stay
    /// put". Confirmed against <c>gs -dOverprint=/simulate</c>, which renders
    /// the identical overprinted result for /OPM 0 and /OPM 1 on a Separation
    /// fill (green overlap over a cyan backdrop) versus a plain-yellow knockout
    /// with overprint off.</item>
    /// <item><b>ICCBased with N=4</b> (#803): treated as DeviceCMYK for
    /// overprint — same /OPM 1 gating; the raw four components drive the merge.
    /// Preview-grade participation only, not a colour-managed CMM.</item>
    /// </list>
    /// A Separation/DeviceN whose alternate is not DeviceCMYK leaves
    /// <c>FillDeviceCmyk</c>/<c>StrokeDeviceCmyk</c> null, so the paint loops
    /// fall through to the normal Skia path (no CMYK backdrop to merge with).
    /// </summary>
    private bool IsOverprintActive(SKPaintStyle style)
    {
        if (!(style == SKPaintStyle.Stroke ? CurrentStrokeOverprint : CurrentFillOverprint))
            return false;
        if (CurrentBlendMode != SKBlendMode.SrcOver)
            return false;

        var colorSpaceName = style == SKPaintStyle.Stroke
            ? CurrentStrokeColorSpace
            : CurrentFillColorSpace;
        // "DeviceCMYK" is what the k/K operators and `/DeviceCMYK cs` store;
        // it stays DeviceCMYK for overprint purposes even when a /DefaultCMYK
        // preview remap is installed.
        if (string.Equals(colorSpaceName, "DeviceCMYK", StringComparison.Ordinal))
            return CurrentOverprintMode == 1;

        // Resource names are resolved so a named colour space participates
        // under the rule for its underlying family.
        var cs = ResolveColorSpace(colorSpaceName);
        // An ICCBased space with N=4 is CMYK; #803 lets it overprint under the
        // same nonzero-overprint-mode rule as DeviceCMYK (its four components
        // are populated as FillDeviceCmyk/StrokeDeviceCmyk by
        // TryParseDeviceCmykOperands). Preview-grade only, no ICC CMM.
        if (cs?.Type == PdfColorSpaceType.ICCBased && cs.Components == 4)
            return CurrentOverprintMode == 1;
        return cs?.Type switch
        {
            PdfColorSpaceType.DeviceCMYK => CurrentOverprintMode == 1,
            PdfColorSpaceType.Separation or PdfColorSpaceType.DeviceN => true,
            _ => false,
        };
    }

    /// <summary>
    /// Overprint simulation for DeviceCMYK — and tint-transformed
    /// Separation/DeviceN (see IsOverprintActive) — fills/strokes OUTSIDE a
    /// DeviceCMYK transparency group (#634). Inside a group, TryPaintDeviceCmykBlendPath
    /// owns compositing and applies overprint against the true per-pixel CMYK
    /// backdrop; out here the page only has RGB pixels to estimate it from.
    /// Only engages when overprint can actually change output (OPM 1, op/OP
    /// set, DeviceCMYK colour with at least one zero component, Normal blend,
    /// no soft mask), so every other fill/stroke keeps the untouched fast
    /// Skia path.
    /// </summary>
    private bool TryPaintDeviceCmykOverprintPath(
        SKPath path,
        DeviceCmykColor? sourceCmyk,
        float alpha,
        StrokeSettings? stroke)
    {
        if (OverprintsOnPaper(path, sourceCmyk, stroke))
            return true;

        if (_pixels.Bitmap == null ||
            _pixels.KeepsCmyk ||
            sourceCmyk is not { } source ||
            CurrentSoftMask != null ||
            !IsOverprintActive(StyleOf(stroke)) ||
            !CmykBlending.HasZeroComponent(source)) // no zero component → overprint output == normal paint
        {
            return false;
        }

        _rgbOverprint.PaintPath(path, source, alpha, stroke);
        return true;
    }

    private static SKPaintStyle StyleOf(StrokeSettings? stroke)
        => stroke == null ? SKPaintStyle.Fill : SKPaintStyle.Stroke;

    private float ResolvePathStrokeWidth()
    {
        // A stroke narrower than one device pixel draws as a hairline inside a
        // tiling pattern cell (#506) and inside a Type3 glyph procedure. Glyph
        // space is typically 1/1000 of text space, so a CharProc's default
        // 1-unit line at 12 pt is ~0.025 px at 150 dpi: handed to Skia at that
        // width it antialiases to near-nothing, while mutool, pdftocairo,
        // Ghostscript, PDFBox and PDFium all draw a visible thinnest line
        // (poppler tests/encoding.pdf; veraPDF 6-2-10-t04-fail-b and
        // 6-2-9-t04-fail-b, whose CharProcs only stroke).
        var width = (float)CurrentLineWidth;
        if (width <= 0 || (_tilingPatternDepth <= 0 && _type3GlyphStack.Count == 0))
            return width;

        var matrix = _canvas.TotalMatrix;
        var scaleX = Math.Sqrt(matrix.ScaleX * matrix.ScaleX + matrix.SkewY * matrix.SkewY);
        var scaleY = Math.Sqrt(matrix.SkewX * matrix.SkewX + matrix.ScaleY * matrix.ScaleY);
        var deviceWidth = width * (float)Math.Max(scaleX, scaleY);
        return deviceWidth is > 0 and < 1 ? 0 : width;
    }

    #endregion
}
