using Excise.Core.ColorSpaces;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Rendering.Transparency;
using SkiaSharp;

namespace Excise.Rendering;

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
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { return null; }   // never let a degenerate dash array abort rendering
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
    private SKPaint CreateStrokeGeometryPaint() => new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeWidth = ResolvePathStrokeWidth(),
        StrokeCap = CurrentLineCap switch
        {
            1 => SKStrokeCap.Round,
            2 => SKStrokeCap.Square,
            _ => SKStrokeCap.Butt
        },
        StrokeJoin = CurrentLineJoin switch
        {
            1 => SKStrokeJoin.Round,
            2 => SKStrokeJoin.Bevel,
            _ => SKStrokeJoin.Miter
        },
        StrokeMiter = CurrentMiterLimit
    };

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

    // Consumes _currentPath without painting — the tail of a clip-only
    // Type 3 glyph pass (Tr 7) after its coverage has been collected.
    private void DropCurrentPathUnpainted()
    {
        _currentPath?.Dispose();
        _currentPath = null;
    }

    private void StrokePath()
    {
        if (_currentPath == null) return;

        ApplyPendingClipToCurrentPath();

        if (_type3ClipCollector != null)
        {
            using var geometry = CreateStrokeGeometryPaint();
            CollectType3ClipCoverage(_currentPath, geometry);
        }
        if (_type3ClipOnlyPass)
        {
            DropCurrentPathUnpainted();
            return;
        }

        if (CurrentStrokePatternName != null && RenderStrokePattern(_currentPath))
        {
            _currentPath.Dispose();
            _currentPath = null;
            return;
        }

        var strokeWidth = ResolvePathStrokeWidth();
        var lineOpacity = AlignThinLines(_currentPath, ref strokeWidth);

        using var paint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            Color = CurrentStrokeColor.WithAlpha((byte)(CurrentStrokeAlpha * lineOpacity * 255)),
            StrokeWidth = strokeWidth,
            StrokeCap = CurrentLineCap switch
            {
                1 => SKStrokeCap.Round,
                2 => SKStrokeCap.Square,
                _ => SKStrokeCap.Butt
            },
            StrokeJoin = CurrentLineJoin switch
            {
                1 => SKStrokeJoin.Round,
                2 => SKStrokeJoin.Bevel,
                _ => SKStrokeJoin.Miter
            },
            StrokeMiter = CurrentMiterLimit,
            BlendMode = CurrentBlendMode,
            IsAntialias = _options.AntiAlias
        };

        using var dash = CreateDashEffect();
        if (dash != null) paint.PathEffect = dash;

        // #2271: a spot paint records its shares; a process overprint over one recomposes.
        var spotPaint = BeginSpotOverprintPaint(
            _currentPath,
            SKPaintStyle.Stroke,
            strokeWidth,
            CurrentLineCap,
            CurrentLineJoin,
            CurrentMiterLimit,
            dash);

        if (!_deviceCmyk.IsInKnockoutGroup &&
            TryPaintDeviceCmykBlendPath(
                _currentPath,
                CurrentStrokeDeviceCmyk,
                CurrentStrokeAlpha,
                SKPaintStyle.Stroke,
                strokeWidth,
                CurrentLineCap,
                CurrentLineJoin,
                CurrentMiterLimit,
                dash))
        {
            _currentPath.Dispose();
            _currentPath = null;
            return;
        }

        if (TryPaintDeviceCmykOverprintPath(
                _currentPath,
                CurrentStrokeDeviceCmyk,
                CurrentStrokeAlpha,
                SKPaintStyle.Stroke,
                strokeWidth,
                CurrentLineCap,
                CurrentLineJoin,
                CurrentMiterLimit,
                dash))
        {
            EndSpotOverprintPaint(_currentPath, spotPaint);
            _currentPath.Dispose();
            _currentPath = null;
            return;
        }

        RenderWithCurrentSoftMask(
            () => _canvas.DrawPath(_currentPath, paint),
            paint);
        EndSpotOverprintPaint(_currentPath, spotPaint);
        _currentPath.Dispose();
        _currentPath = null;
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
    /// upright lines: a curve or a slanted line keeps its true width.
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
        if (thin is not (> 0 and < 1) || Math.Abs(scaleX - scaleY) > 0.01f * scaleX ||
            path.SegmentMasks != SKPathSegmentMask.Line || !matrix.TryInvert(out var inverse))
            return 1;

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
                            return 1;
                        contour.Add(matrix.MapPoint(points[0]));
                        break;
                    case SKPathVerb.Line:
                        contour.Add(matrix.MapPoint(points[1]));
                        break;
                    case SKPathVerb.Close:
                        // A line after a close starts where the closed contour did.
                        var start = contour[0];
                        if (!AddAlignedContour(aligned, contour, closed: true, inverse))
                            return 1;
                        contour.Add(start);
                        break;
                    default:
                        return 1;
                }
            }
        }

        if (!AddAlignedContour(aligned, contour, closed: false, inverse) || aligned.IsEmpty)
            return 1;

        path.Reset();
        path.AddPath(aligned);
        path.FillType = aligned.FillType;
        strokeWidth = 1 / scaleX;
        return Math.Clamp(thin * 4, 0.125f, 1);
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

    private void FillPath(bool evenOdd)
    {
        if (_currentPath == null) return;

        ApplyPendingClipToCurrentPath();
        _currentPath.FillType = evenOdd ? SKPathFillType.EvenOdd : SKPathFillType.Winding;

        CollectType3ClipCoverage(_currentPath, null);
        if (_type3ClipOnlyPass)
        {
            DropCurrentPathUnpainted();
            return;
        }

        var ruleOpacity = WidenThinRule(_currentPath);

        if (CurrentFillPatternName != null)
        {
            RenderFillPattern(_currentPath);
            _currentPath.Dispose();
            _currentPath = null;
            return;
        }

        // #2271: a spot paint records its shares; a process overprint over one recomposes.
        var spotPaint = BeginSpotOverprintPaint(
            _currentPath, SKPaintStyle.Fill, strokeWidth: 1, lineCap: 0, lineJoin: 0, miterLimit: 10, pathEffect: null);

        if (TryPaintDeviceCmykBlendPath(_currentPath, CurrentFillDeviceCmyk, CurrentFillAlpha) ||
            TryPaintDeviceCmykOverprintPath(_currentPath, CurrentFillDeviceCmyk, CurrentFillAlpha))
        {
            EndSpotOverprintPaint(_currentPath, spotPaint);
            _currentPath.Dispose();
            _currentPath = null;
            return;
        }

        using var paint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            Color = CurrentFillColor.WithAlpha((byte)(CurrentFillAlpha * ruleOpacity * 255)),
            BlendMode = CurrentBlendMode,
            IsAntialias = _options.AntiAlias
        };

        RenderWithCurrentSoftMask(
            () => _canvas.DrawPath(_currentPath, paint),
            paint);
        EndSpotOverprintPaint(_currentPath, spotPaint);
        _currentPath.Dispose();
        _currentPath = null;
    }

    private void FillAndStroke(bool evenOdd)
    {
        if (_currentPath == null) return;

        ApplyPendingClipToCurrentPath();
        _currentPath.FillType = evenOdd ? SKPathFillType.EvenOdd : SKPathFillType.Winding;

        if (_type3ClipCollector != null)
        {
            CollectType3ClipCoverage(_currentPath, null);
            using var geometry = CreateStrokeGeometryPaint();
            CollectType3ClipCoverage(_currentPath, geometry);
        }
        if (_type3ClipOnlyPass)
        {
            DropCurrentPathUnpainted();
            return;
        }

        // Fill first
        if (CurrentFillPatternName == null || !RenderFillPattern(_currentPath))
        {
            if (CurrentFillPatternName == null)
            {
                var spotFill = BeginSpotOverprintPaint(
                    _currentPath, SKPaintStyle.Fill, strokeWidth: 1, lineCap: 0, lineJoin: 0, miterLimit: 10, pathEffect: null);
                var filledWithDeviceCmykBlend =
                    TryPaintDeviceCmykBlendPath(
                        _currentPath,
                        CurrentFillDeviceCmyk,
                        CurrentFillAlpha) ||
                    TryPaintDeviceCmykOverprintPath(
                        _currentPath,
                        CurrentFillDeviceCmyk,
                        CurrentFillAlpha);
                if (!filledWithDeviceCmykBlend)
                {
                    using var fillPaint = new SKPaint
                    {
                        Style = SKPaintStyle.Fill,
                        Color = CurrentFillColor.WithAlpha((byte)(CurrentFillAlpha * 255)),
                        BlendMode = CurrentBlendMode,
                        IsAntialias = _options.AntiAlias
                    };
                    RenderWithCurrentSoftMask(
                        () => _canvas.DrawPath(_currentPath, fillPaint),
                        fillPaint);
                }

                EndSpotOverprintPaint(_currentPath, spotFill);
            }
        }

        // Then stroke
        if (CurrentStrokePatternName != null && RenderStrokePattern(_currentPath))
        {
            _currentPath.Dispose();
            _currentPath = null;
            return;
        }

        var strokeWidth = ResolvePathStrokeWidth();
        var lineOpacity = AlignThinLines(_currentPath, ref strokeWidth);

        using (var strokePaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            Color = CurrentStrokeColor.WithAlpha((byte)(CurrentStrokeAlpha * lineOpacity * 255)),
            StrokeWidth = strokeWidth,
            StrokeCap = CurrentLineCap switch
            {
                1 => SKStrokeCap.Round,
                2 => SKStrokeCap.Square,
                _ => SKStrokeCap.Butt
            },
            StrokeJoin = CurrentLineJoin switch
            {
                1 => SKStrokeJoin.Round,
                2 => SKStrokeJoin.Bevel,
                _ => SKStrokeJoin.Miter
            },
            StrokeMiter = CurrentMiterLimit,
            BlendMode = CurrentBlendMode,
            IsAntialias = _options.AntiAlias
        })
        using (var dash = CreateDashEffect())
        {
            if (dash != null) strokePaint.PathEffect = dash;
            var spotStroke = CurrentStrokePatternName == null
                ? BeginSpotOverprintPaint(
                    _currentPath,
                    SKPaintStyle.Stroke,
                    strokeWidth,
                    CurrentLineCap,
                    CurrentLineJoin,
                    CurrentMiterLimit,
                    dash)
                : null;
            if (!TryPaintDeviceCmykOverprintPath(
                    _currentPath,
                    CurrentStrokeDeviceCmyk,
                    CurrentStrokeAlpha,
                    SKPaintStyle.Stroke,
                    strokeWidth,
                    CurrentLineCap,
                    CurrentLineJoin,
                    CurrentMiterLimit,
                    dash))
            {
                RenderWithCurrentSoftMask(
                    () => _canvas.DrawPath(_currentPath, strokePaint),
                    strokePaint);
            }

            EndSpotOverprintPaint(_currentPath, spotStroke);
        }

        _currentPath.Dispose();
        _currentPath = null;
    }

    private bool TryPaintDeviceCmykBlendPath(SKPath path, DeviceCmykColor? sourceCmyk, float alpha)
        => TryPaintDeviceCmykBlendPath(
            path,
            sourceCmyk,
            alpha,
            SKPaintStyle.Fill,
            strokeWidth: 1,
            lineCap: 0,
            lineJoin: 0,
            miterLimit: 10,
            pathEffect: null);

    private bool TryPaintDeviceCmykBlendPath(
        SKPath path,
        DeviceCmykColor? sourceCmyk,
        float alpha,
        SKPaintStyle style,
        float strokeWidth,
        int lineCap,
        int lineJoin,
        float miterLimit,
        SKPathEffect? pathEffect)
    {
        if (!CanWriteDeviceCmykDirectly ||
            sourceCmyk == null ||
            CurrentSoftMask != null)
        {
            return false;
        }

        var isNormalBlend = CurrentBlendMode == SKBlendMode.SrcOver;
        PdfSeparableBlendMode blend = default;
        if (!isNormalBlend && !TryMapSkiaBlendToPdfBlend(CurrentBlendMode, out blend))
            return false;

        // #634: overprint against the group's true CMYK backdrop — zero source
        // components leave that colorant unchanged (see IsOverprintActive:
        // DeviceCMYK under OPM 1, or any Separation/DeviceN colour regardless
        // of OPM; requires Normal blend, so this never interacts with the
        // blend-mode branches below).
        var overprintActive = IsOverprintActive(style);

        var matrix = _canvas.TotalMatrix;
        var bounds = GetDeviceCmykPaintBounds(path, matrix, style, strokeWidth, lineCap, lineJoin, miterLimit, pathEffect);
        var left = Math.Clamp((int)Math.Floor(bounds.Left) - 1, 0, _rootBitmap.Width);
        var top = Math.Clamp((int)Math.Floor(bounds.Top) - 1, 0, _rootBitmap.Height);
        var right = Math.Clamp((int)Math.Ceiling(bounds.Right) + 1, 0, _rootBitmap.Width);
        var bottom = Math.Clamp((int)Math.Ceiling(bounds.Bottom) + 1, 0, _rootBitmap.Height);
        (left, top, right, bottom) = IntersectWithClipBounds(left, top, right, bottom);
        if (right <= left || bottom <= top)
            return true;

        SyncPageDeviceCmykBackdropBeforeRead(left, top, right, bottom);
        var (mask, maskOriginX, maskOriginY) = RasterizeDeviceCmykCoverageMask(
            path, matrix, left, top, right, bottom,
            style, strokeWidth, lineCap, lineJoin, miterLimit, pathEffect);
        if (!_canvas.IsClipRect)
            MultiplyMaskByClip(mask, left, top, right, bottom);

        _canvas.Flush();
        var source = sourceCmyk.Value;

        // Bulk pixel access: one managed span over the mask (and one over the
        // root bitmap) instead of a GetPixel/SetPixel P/Invoke per pixel.
        // Both bitmaps are premultiplied Rgba8888 with no color space:
        //   - reading: premultiplication never changes the alpha byte, so byte
        //     offset 3 yields exactly what GetPixel(x, y).Alpha returned — and
        //     alpha is the only channel this loop ever reads;
        //   - writing: SetPixel on such a bitmap stores round(channel*alpha/255)
        //     per channel with the alpha byte unchanged, replicated bit-exactly
        //     by WritePremulRgba (pinned exhaustively over all 256x256
        //     (alpha, channel) pairs by DeviceCmykBlendPixelContractTests).
        var maskRowBytes = mask.RowBytes;
        var maskPixels = mask.GetPixelSpan();
        var rootRowBytes = _rootBitmap.RowBytes;
        var rootPixels = GetRootPixelSpan();
        for (var y = top; y < bottom; y++)
        {
            var maskRowStart = (y - maskOriginY) * maskRowBytes;
            for (var x = left; x < right; x++)
            {
                var maskAlpha = maskPixels[maskRowStart + ((x - maskOriginX) * 4) + 3];
                if (maskAlpha == 0)
                    continue;

                var coverage = maskAlpha / 255.0;

                var effectiveAlpha = Math.Clamp(alpha * coverage, 0, 1);
                if (effectiveAlpha <= 0)
                {
                    if (_deviceCmyk.IsInKnockoutGroup)
                        ResetDeviceCmykKnockoutPixel(rootPixels, rootRowBytes, x, y, 0);
                    else if (_deviceCmyk.PreserveZeroAlphaShape)
                        PreserveDeviceCmykShapePixel(rootPixels, rootRowBytes, x, y, coverage);
                    continue;
                }

                if (IsZeroInk(source) &&
                    // #1395: "zero ink under a retained-backdrop blend changes
                    // nothing" holds when the destination IS the backdrop — the
                    // page. It does NOT hold inside a group buffer, which starts
                    // empty: the paint still contributes the group's SHAPE, and
                    // skipping it leaves the group with alpha 0 everywhere, so
                    // the whole group disappears. Measured on Ghent GWG168's
                    // "Outer Glow" cell (Fm4: `0 0 0 0 k` under /BM /Screen):
                    // group bitmap alphaMin=alphaMax=0, and the pale inner
                    // square both oracles draw was missing entirely.
                    !_isContainedGroupChild &&
                    !_deviceCmyk.IsInKnockoutGroup &&
                    !isNormalBlend &&
                    blend is not PdfSeparableBlendMode.Difference and
                        not PdfSeparableBlendMode.Exclusion and
                        not PdfSeparableBlendMode.Hue and
                        not PdfSeparableBlendMode.Saturation and
                        not PdfSeparableBlendMode.Color and
                        not PdfSeparableBlendMode.Luminosity)
                {
                    continue;
                }

                var backdrop = _deviceCmyk.Backdrop!.Get(x, y);
                if (IsFullBlackInk(source) &&
                    IsZeroInk(backdrop) &&
                    !isNormalBlend &&
                    blend is PdfSeparableBlendMode.Overlay or PdfSeparableBlendMode.SoftLight)
                {
                    continue;
                }

                var rootOffset = (y * rootRowBytes) + (x * 4);
                var dstAlphaByte = rootPixels[rootOffset + 3];
                if (_deviceCmyk.IsInKnockoutGroup)
                {
                    // The reset writes alpha 0, so the destination alpha the
                    // final composite sees is 0 (previously dst.Alpha of the
                    // SKColor returned by the reset — always its alpha arg).
                    ResetDeviceCmykKnockoutPixel(rootPixels, rootRowBytes, x, y, 0);
                    dstAlphaByte = 0;
                    backdrop = _deviceCmyk.Backdrop!.Get(x, y);
                }

                var blended = isNormalBlend
                    ? (overprintActive ? MergeOverprintZeroComponents(backdrop, source) : source)
                    : BlendDeviceCmykWithBackdropAlpha(
                        backdrop,
                        source,
                        blend,
                        _deviceCmyk.Backdrop!.GetAlpha(x, y));
                _deviceCmyk.Backdrop!.CompositeSourceOver(x, y, blended, effectiveAlpha);
                var output = _deviceCmyk.Backdrop.Get(x, y);
                var (r, g, b) = DeviceCmykBackdropToBitmapRgb(output, _deviceCmyk.Backdrop.GetAlpha(x, y));
                var dstAlpha = dstAlphaByte / 255.0;
                var outAlpha = effectiveAlpha + (dstAlpha * (1 - effectiveAlpha));
                WritePremulRgba(
                    rootPixels,
                    rootOffset,
                    ToByte(r),
                    ToByte(g),
                    ToByte(b),
                    ToByte(outAlpha));
            }
        }

        // SetPixel bumped the bitmap's generation per write; raw span writes do
        // not, so invalidate once for any downstream consumer that snapshots
        // the root bitmap (e.g. transparency-group backdrop seeding).
        _rootBitmap.NotifyPixelsChanged();
        return true;
    }

    /// <summary>
    /// Rasterizes path coverage into a reusable alpha mask for the DeviceCMYK
    /// per-pixel paint loops. The mask is bounded to the path's device-space
    /// bounds (the only pixels those loops ever read), not the full page.
    /// The mask canvas gets the same total matrix post-translated by the
    /// integer offset (-left, -top); an integer pixel translation leaves
    /// Skia's antialiased fill coverage of every in-window pixel
    /// byte-identical to a full-page mask. The mask itself ignores the canvas
    /// clip; the paint loops apply it (#2273): they shrink the window to the
    /// clip's bounds, and take a clip that is not a pixel rectangle from the canvas.
    ///
    /// All paint styles use the caller's bounded read window (#1924),
    /// including the complete stroke outline for strokes (#1932).
    /// </summary>
    private (SKBitmap Mask, int MaskOriginX, int MaskOriginY) RasterizeDeviceCmykCoverageMask(
        SKPath path,
        SKMatrix matrix,
        int left,
        int top,
        int right,
        int bottom,
        SKPaintStyle style,
        float strokeWidth,
        int lineCap,
        int lineJoin,
        float miterLimit,
        SKPathEffect? pathEffect)
    {
        // #1924: bound the mask to the caller's own read window for every
        // style, not just an undashed fill. TryPaintDeviceCmykBlendPath and
        // TryPaintDeviceCmykOverprintPath only ever read mask pixels in
        // [left,right)x[top,bottom) (see their pixel loops) regardless of
        // paint style or path effect, so a mask any larger than that window
        // wastes memory without changing what gets blended — a stroke (or a
        // dashed fill) used to fall back to a full `_rootBitmap`-sized mask
        // (10+ MB on a US-Letter page) to cover even a hairline rule.
        var maskOriginX = left;
        var maskOriginY = top;
        var maskWidth = right - left;
        var maskHeight = bottom - top;
        RasterizedMaskPeakPixels = Math.Max(RasterizedMaskPeakPixels, (long)maskWidth * maskHeight);
        var mask = _deviceCmyk.GetBlendMask(maskWidth, maskHeight);
        var maskMatrix = matrix;
        maskMatrix.TransX -= maskOriginX;
        maskMatrix.TransY -= maskOriginY;
        using (var maskCanvas = new SKCanvas(mask))
        using (var maskPaint = new SKPaint
        {
            Style = style,
            Color = SKColors.White,
            StrokeWidth = strokeWidth,
            StrokeCap = lineCap switch
            {
                1 => SKStrokeCap.Round,
                2 => SKStrokeCap.Square,
                _ => SKStrokeCap.Butt
            },
            StrokeJoin = lineJoin switch
            {
                1 => SKStrokeJoin.Round,
                2 => SKStrokeJoin.Bevel,
                _ => SKStrokeJoin.Miter
            },
            StrokeMiter = miterLimit,
            IsAntialias = _options.AntiAlias
        })
        {
            if (pathEffect != null)
                maskPaint.PathEffect = pathEffect;

            // Clear only the pixels the paint loops read. The draw itself
            // stays unclipped: the mask canvas's own extent now equals the
            // read window, and the geometry passed in is already bounded to
            // paint bounds (+-1px) by the caller, so it is always strictly
            // inside that window/cull rect -- a dash path effect's cull-line
            // optimisation only rewrites endpoints that fall OUTSIDE the
            // cull rect, which never happens here, so dash segmentation is
            // unaffected by the mask's size. Stale pixels the path may
            // repaint outside the window are never read.
            maskCanvas.Save();
            maskCanvas.ClipRect(
                SKRect.Create(left - maskOriginX, top - maskOriginY, right - left, bottom - top),
                SKClipOperation.Intersect,
                antialias: false);
            maskCanvas.Clear(SKColors.Transparent);
            maskCanvas.Restore();
            maskCanvas.SetMatrix(maskMatrix);
            maskCanvas.DrawPath(path, maskPaint);
        }

        return (mask, maskOriginX, maskOriginY);
    }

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
    /// OPM 1 colorant merge: components the source specifies as exactly zero
    /// leave the backdrop's colorant unchanged; nonzero components paint
    /// (replace) as usual. ISO 32000-1 §8.6.7, "nonzero overprint mode".
    /// </summary>
    private static DeviceCmykColor MergeOverprintZeroComponents(
        DeviceCmykColor backdrop,
        DeviceCmykColor source)
        => new(
            Math.Abs(source.C) < 1e-9 ? backdrop.C : source.C,
            Math.Abs(source.M) < 1e-9 ? backdrop.M : source.M,
            Math.Abs(source.Y) < 1e-9 ? backdrop.Y : source.Y,
            Math.Abs(source.K) < 1e-9 ? backdrop.K : source.K);

    private static bool HasZeroCmykComponent(DeviceCmykColor color)
        => Math.Abs(color.C) < 1e-9 ||
           Math.Abs(color.M) < 1e-9 ||
           Math.Abs(color.Y) < 1e-9 ||
           Math.Abs(color.K) < 1e-9;

    private bool TryPaintDeviceCmykOverprintPath(SKPath path, DeviceCmykColor? sourceCmyk, float alpha)
        => TryPaintDeviceCmykOverprintPath(
            path,
            sourceCmyk,
            alpha,
            SKPaintStyle.Fill,
            strokeWidth: 1,
            lineCap: 0,
            lineJoin: 0,
            miterLimit: 10,
            pathEffect: null);

    /// <summary>
    /// Overprint simulation for DeviceCMYK — and tint-transformed
    /// Separation/DeviceN (see IsOverprintActive) — fills/strokes OUTSIDE a
    /// DeviceCMYK transparency group (#634). Inside a group, TryPaintDeviceCmykBlendPath
    /// owns compositing and applies overprint against the true per-pixel CMYK
    /// backdrop; out here the page only has RGB pixels, so the backdrop's
    /// colorants are estimated by inverting the DeviceCMYK→RGB preview
    /// conversion. The estimate is exact whenever the backdrop pixel was
    /// itself painted from DeviceCMYK with some component zero (the common
    /// prepress overprint pairing); for mixed backdrops the residual error is
    /// bounded by the black-generation ambiguity of the round trip. A real
    /// colour-managed CMYK page buffer is the remaining #634 work.
    /// Only engages when overprint can actually change output (OPM 1, op/OP
    /// set, DeviceCMYK colour with at least one zero component, Normal blend,
    /// no soft mask), so every other fill/stroke keeps the untouched fast
    /// Skia path.
    /// </summary>
    private bool TryPaintDeviceCmykOverprintPath(
        SKPath path,
        DeviceCmykColor? sourceCmyk,
        float alpha,
        SKPaintStyle style,
        float strokeWidth,
        int lineCap,
        int lineJoin,
        float miterLimit,
        SKPathEffect? pathEffect)
    {
        if (OverprintsOnPaper(path, sourceCmyk, style, strokeWidth, miterLimit))
            return true;

        if (_rootBitmap == null ||
            sourceCmyk == null ||
            CurrentSoftMask != null ||
            _deviceCmyk.IsInTransparencyGroup ||
            _deviceCmyk.IsInKnockoutGroup)
        {
            return false;
        }

        if (!IsOverprintActive(style))
            return false;

        var source = sourceCmyk.Value;
        if (!HasZeroCmykComponent(source))
            return false; // no zero component → overprint output == normal paint

        var matrix = _canvas.TotalMatrix;
        var bounds = GetDeviceCmykPaintBounds(path, matrix, style, strokeWidth, lineCap, lineJoin, miterLimit, pathEffect);
        var left = Math.Clamp((int)Math.Floor(bounds.Left) - 1, 0, _rootBitmap.Width);
        var top = Math.Clamp((int)Math.Floor(bounds.Top) - 1, 0, _rootBitmap.Height);
        var right = Math.Clamp((int)Math.Ceiling(bounds.Right) + 1, 0, _rootBitmap.Width);
        var bottom = Math.Clamp((int)Math.Ceiling(bounds.Bottom) + 1, 0, _rootBitmap.Height);
        (left, top, right, bottom) = IntersectWithClipBounds(left, top, right, bottom);
        if (right <= left || bottom <= top)
            return true;

        var (mask, maskOriginX, maskOriginY) = RasterizeDeviceCmykCoverageMask(
            path, matrix, left, top, right, bottom,
            style, strokeWidth, lineCap, lineJoin, miterLimit, pathEffect);

        _canvas.Flush();

        var maskRowBytes = mask.RowBytes;
        var maskPixels = mask.GetPixelSpan();
        var rootRowBytes = _rootBitmap.RowBytes;
        var rootPixels = GetRootPixelSpan();

        // #2273: a clip that is not a pixel rectangle is Skia's to apply, so the ink
        // goes to a bitmap drawn through the canvas instead of straight to the page.
        using var clippedInk = _canvas.IsClipRect
            ? null
            : new SKBitmap(right - left, bottom - top, SKColorType.Rgba8888, SKAlphaType.Premul);
        clippedInk?.Erase(SKColors.Transparent);
        var inkPixels = clippedInk == null ? default : SkiaBitmapPixelBuffer.GetWritableSpan(clippedInk);
        for (var y = top; y < bottom; y++)
        {
            var maskRowStart = (y - maskOriginY) * maskRowBytes;
            for (var x = left; x < right; x++)
            {
                var maskAlpha = maskPixels[maskRowStart + ((x - maskOriginX) * 4) + 3];
                if (maskAlpha == 0)
                    continue;

                var effectiveAlpha = Math.Clamp(alpha * (maskAlpha / 255.0), 0, 1);
                if (effectiveAlpha <= 0)
                    continue;

                var rootOffset = (y * rootRowBytes) + (x * 4);
                var dstAlphaByte = rootPixels[rootOffset + 3];
                var dstAlpha = dstAlphaByte / 255.0;

                // Estimate the backdrop's colorants from the RGB pixel. A
                // fully transparent destination carries no ink at all.
                var backdrop = dstAlphaByte == 0
                    ? new DeviceCmykColor(0, 0, 0, 0)
                    : RgbToDeviceCmyk(
                        rootPixels[rootOffset] / (double)dstAlphaByte,
                        rootPixels[rootOffset + 1] / (double)dstAlphaByte,
                        rootPixels[rootOffset + 2] / (double)dstAlphaByte);

                var merged = MergeOverprintZeroComponents(backdrop, source);
                var (r, g, b) = DeviceCmykToRgb(merged);
                if (clippedInk != null)
                {
                    WritePremulRgba(
                        inkPixels,
                        ((y - top) * clippedInk.RowBytes) + ((x - left) * 4),
                        ToByte(r),
                        ToByte(g),
                        ToByte(b),
                        ToByte(effectiveAlpha));
                    continue;
                }

                var outAlpha = effectiveAlpha + (dstAlpha * (1 - effectiveAlpha));
                if (outAlpha <= 1e-9)
                    continue;

                // Source-over in unpremultiplied space; the destination's
                // premultiplied channels already carry dstAlpha.
                var outR = ((r * effectiveAlpha) + (rootPixels[rootOffset] / 255.0 * (1 - effectiveAlpha))) / outAlpha;
                var outG = ((g * effectiveAlpha) + (rootPixels[rootOffset + 1] / 255.0 * (1 - effectiveAlpha))) / outAlpha;
                var outB = ((b * effectiveAlpha) + (rootPixels[rootOffset + 2] / 255.0 * (1 - effectiveAlpha))) / outAlpha;
                WritePremulRgba(
                    rootPixels,
                    rootOffset,
                    ToByte(outR),
                    ToByte(outG),
                    ToByte(outB),
                    ToByte(outAlpha));
            }
        }

        if (clippedInk != null)
        {
            clippedInk.NotifyPixelsChanged();
            _canvas.Save();
            _canvas.SetMatrix(SKMatrix.Identity);
            _images.DrawBitmapShared(clippedInk, SKRect.Create(left, top, right - left, bottom - top));
            _canvas.Restore();
            return true;
        }

        _rootBitmap.NotifyPixelsChanged();
        return true;
    }

    /// <summary>The part of a paint window inside the canvas clip's bounding box (#2273).</summary>
    private (int Left, int Top, int Right, int Bottom) IntersectWithClipBounds(int left, int top, int right, int bottom)
    {
        var clip = _canvas.DeviceClipBounds;
        return (Math.Max(left, clip.Left), Math.Max(top, clip.Top), Math.Min(right, clip.Right), Math.Min(bottom, clip.Bottom));
    }

    /// <summary>
    /// Scales a coverage mask whose origin is (<paramref name="left"/>, <paramref name="top"/>)
    /// by the canvas clip's own coverage (#2273). Skia does not hand the clip back, so the
    /// window is emptied, filled white through the clip, read, and put back. Only for a canvas
    /// drawing straight onto the root bitmap (<see cref="CanWriteDeviceCmykDirectly"/>): inside
    /// a layer the fill would land in the layer.
    /// </summary>
    private void MultiplyMaskByClip(SKBitmap mask, int left, int top, int right, int bottom)
    {
        _canvas.Flush();
        var rowBytes = (right - left) * 4;
        var saved = new byte[rowBytes * (bottom - top)];
        var root = GetRootPixelSpan();
        for (var y = top; y < bottom; y++)
        {
            var row = root.Slice((y * _rootBitmap!.RowBytes) + (left * 4), rowBytes);
            row.CopyTo(saved.AsSpan((y - top) * rowBytes));
            row.Clear();
        }

        _canvas.Save();
        _canvas.SetMatrix(SKMatrix.Identity);
        using (var white = new SKPaint { Color = SKColors.White, BlendMode = SKBlendMode.Src })
            _canvas.DrawRect(new SKRect(left, top, right, bottom), white);
        _canvas.Restore();
        _canvas.Flush();

        var maskPixels = SkiaBitmapPixelBuffer.GetWritableSpan(mask);
        for (var y = top; y < bottom; y++)
        {
            var row = root.Slice((y * _rootBitmap!.RowBytes) + (left * 4), rowBytes);
            var maskRow = maskPixels.Slice((y - top) * mask.RowBytes, rowBytes);
            for (var alpha = 3; alpha < rowBytes; alpha += 4)
                maskRow[alpha] = PremulChannel(maskRow[alpha], row[alpha]);
            saved.AsSpan((y - top) * rowBytes, rowBytes).CopyTo(row);
        }
    }

    private static SKRect GetDeviceCmykPaintBounds(
        SKPath path, SKMatrix matrix, SKPaintStyle style, float strokeWidth,
        int lineCap, int lineJoin, float miterLimit, SKPathEffect? pathEffect)
    {
        if (style == SKPaintStyle.Fill || strokeWidth <= 0)
            return matrix.MapRect(path.Bounds);

        // #1932: raw path bounds omit stroke width, end caps and miter tips.
        // Bound the painted stroke before transforming it, so nonuniform scale
        // and shear also carry the complete outline into device space. Include
        // the dash effect so caps at interior dash endpoints are included too.
        using var paint = new SKPaint
        {
            Style = style,
            StrokeWidth = strokeWidth,
            StrokeCap = lineCap switch
            {
                1 => SKStrokeCap.Round,
                2 => SKStrokeCap.Square,
                _ => SKStrokeCap.Butt
            },
            StrokeJoin = lineJoin switch
            {
                1 => SKStrokeJoin.Round,
                2 => SKStrokeJoin.Bevel,
                _ => SKStrokeJoin.Miter
            },
            StrokeMiter = miterLimit,
            PathEffect = pathEffect
        };
        using var outline = new SKPath();
        if (paint.GetFillPath(path, outline))
            return matrix.MapRect(SKRect.Union(path.Bounds, outline.Bounds));

        // Degenerate stroke conversion: retain a conservative geometric bound.
        var bounds = path.Bounds;
        var outset = strokeWidth * Math.Max(2, miterLimit) / 2;
        bounds.Inflate(outset, outset);
        return matrix.MapRect(bounds);
    }

    private unsafe Span<byte> GetRootPixelSpan()
        => new((void*)_rootBitmap!.GetPixels(), _rootBitmap.RowBytes * _rootBitmap.Height);

    /// <summary>
    /// Premultiplies one channel exactly as Skia's SetPixel/erase does for a
    /// premul bitmap: round(value * alpha / 255) via the SkMulDiv255Round
    /// integer identity. Internal so DeviceCmykBlendPixelContractTests can pin
    /// the equivalence against SKBitmap.SetPixel exhaustively.
    /// </summary>
    internal static byte PremulChannel(byte value, byte alpha)
    {
        var prod = (alpha * value) + 128;
        return (byte)((prod + (prod >> 8)) >> 8);
    }

    /// <summary>
    /// Byte-exact replacement for SKBitmap.SetPixel on a premultiplied
    /// Rgba8888 bitmap with no color space (see
    /// DeviceCmykBlendPixelContractTests for the exhaustive equivalence pin).
    /// </summary>
    internal static void WritePremulRgba(Span<byte> pixels, int offset, byte r, byte g, byte b, byte a)
    {
        pixels[offset] = PremulChannel(r, a);
        pixels[offset + 1] = PremulChannel(g, a);
        pixels[offset + 2] = PremulChannel(b, a);
        pixels[offset + 3] = a;
    }

    private void ResetDeviceCmykKnockoutPixel(Span<byte> rootPixels, int rootRowBytes, int x, int y, byte alpha)
    {
        var initialBackdrop = _deviceCmyk.KnockoutInitialBackdrop?.Get(x, y)
                              ?? new DeviceCmykColor(0, 0, 0, 0);
        var initialAlpha = _deviceCmyk.KnockoutInitialBackdrop?.GetAlpha(x, y) ?? (alpha / 255.0);
        _deviceCmyk.Backdrop!.Set(x, y, initialBackdrop, initialAlpha);
        var (initialR, initialG, initialB) = DeviceCmykToRgb(initialBackdrop);
        WritePremulRgba(
            rootPixels,
            (y * rootRowBytes) + (x * 4),
            ToByte(initialR),
            ToByte(initialG),
            ToByte(initialB),
            alpha);
    }

    private void PreserveDeviceCmykShapePixel(Span<byte> rootPixels, int rootRowBytes, int x, int y, double coverage)
    {
        var backdrop = _deviceCmyk.Backdrop!.Get(x, y);
        var (r, g, b) = DeviceCmykToRgb(backdrop);
        var offset = (y * rootRowBytes) + (x * 4);
        var dstAlpha = rootPixels[offset + 3] / 255.0;
        var outAlpha = Math.Clamp(coverage, 0, 1) + (dstAlpha * (1 - Math.Clamp(coverage, 0, 1)));
        WritePremulRgba(
            rootPixels,
            offset,
            ToByte(r),
            ToByte(g),
            ToByte(b),
            ToByte(outAlpha));
    }

    private enum PdfSeparableBlendMode
    {
        Multiply,
        Screen,
        Overlay,
        Darken,
        Lighten,
        ColorDodge,
        ColorBurn,
        HardLight,
        SoftLight,
        Difference,
        Exclusion,
        Hue,
        Saturation,
        Color,
        Luminosity
    }

    private static bool TryMapSkiaBlendToPdfBlend(SKBlendMode mode, out PdfSeparableBlendMode blend)
    {
        switch (mode)
        {
            case SKBlendMode.Multiply: blend = PdfSeparableBlendMode.Multiply; return true;
            case SKBlendMode.Screen: blend = PdfSeparableBlendMode.Screen; return true;
            case SKBlendMode.Overlay: blend = PdfSeparableBlendMode.Overlay; return true;
            case SKBlendMode.Darken: blend = PdfSeparableBlendMode.Darken; return true;
            case SKBlendMode.Lighten: blend = PdfSeparableBlendMode.Lighten; return true;
            case SKBlendMode.ColorDodge: blend = PdfSeparableBlendMode.ColorDodge; return true;
            case SKBlendMode.ColorBurn: blend = PdfSeparableBlendMode.ColorBurn; return true;
            case SKBlendMode.HardLight: blend = PdfSeparableBlendMode.HardLight; return true;
            case SKBlendMode.SoftLight: blend = PdfSeparableBlendMode.SoftLight; return true;
            case SKBlendMode.Difference: blend = PdfSeparableBlendMode.Difference; return true;
            case SKBlendMode.Exclusion: blend = PdfSeparableBlendMode.Exclusion; return true;
            case SKBlendMode.Hue: blend = PdfSeparableBlendMode.Hue; return true;
            case SKBlendMode.Saturation: blend = PdfSeparableBlendMode.Saturation; return true;
            case SKBlendMode.Color: blend = PdfSeparableBlendMode.Color; return true;
            case SKBlendMode.Luminosity: blend = PdfSeparableBlendMode.Luminosity; return true;
            default:
                blend = default;
                return false;
        }
    }

    private static DeviceCmykColor BlendDeviceCmyk(
        DeviceCmykColor backdrop,
        DeviceCmykColor source,
        PdfSeparableBlendMode blend)
    {
        if (blend is PdfSeparableBlendMode.Hue or
            PdfSeparableBlendMode.Saturation or
            PdfSeparableBlendMode.Color or
            PdfSeparableBlendMode.Luminosity)
        {
            return BlendNonseparableDeviceCmyk(backdrop, source, blend);
        }

        return new DeviceCmykColor(
            1 - BlendAdditiveComponent(1 - backdrop.C, 1 - source.C, blend),
            1 - BlendAdditiveComponent(1 - backdrop.M, 1 - source.M, blend),
            1 - BlendAdditiveComponent(1 - backdrop.Y, 1 - source.Y, blend),
            1 - BlendAdditiveComponent(1 - backdrop.K, 1 - source.K, blend));
    }

    private static DeviceCmykColor BlendDeviceCmykWithBackdropAlpha(
        DeviceCmykColor backdrop,
        DeviceCmykColor source,
        PdfSeparableBlendMode blend,
        double backdropAlpha)
    {
        var blended = BlendDeviceCmyk(backdrop, source, blend);

        if (backdropAlpha <= 1e-9)
            return source;
        if (backdropAlpha >= 1 - 1e-9)
            return blended;

        return LerpDeviceCmyk(source, blended, backdropAlpha);
    }

    private static DeviceCmykColor LerpDeviceCmyk(DeviceCmykColor from, DeviceCmykColor to, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return new DeviceCmykColor(
            from.C + ((to.C - from.C) * t),
            from.M + ((to.M - from.M) * t),
            from.Y + ((to.Y - from.Y) * t),
            from.K + ((to.K - from.K) * t));
    }

    private static bool IsZeroInk(DeviceCmykColor color)
        => Math.Abs(color.C) < 1e-9 &&
           Math.Abs(color.M) < 1e-9 &&
           Math.Abs(color.Y) < 1e-9 &&
           Math.Abs(color.K) < 1e-9;

    private static bool IsFullBlackInk(DeviceCmykColor color)
        => Math.Abs(color.C) < 1e-9 &&
           Math.Abs(color.M) < 1e-9 &&
           Math.Abs(color.Y) < 1e-9 &&
           Math.Abs(color.K - 1) < 1e-9;

    private static double BlendAdditiveComponent(double b, double s, PdfSeparableBlendMode blend)
    {
        b = Math.Clamp(b, 0, 1);
        s = Math.Clamp(s, 0, 1);
        return blend switch
        {
            PdfSeparableBlendMode.Multiply => b * s,
            PdfSeparableBlendMode.Screen => b + s - (b * s),
            PdfSeparableBlendMode.Overlay => b <= 0.5 ? 2 * b * s : 1 - (2 * (1 - b) * (1 - s)),
            PdfSeparableBlendMode.Darken => Math.Min(b, s),
            PdfSeparableBlendMode.Lighten => Math.Max(b, s),
            PdfSeparableBlendMode.ColorDodge => s >= 1 ? 1 : b <= 0 ? 0 : Math.Min(1, b / (1 - s)),
            PdfSeparableBlendMode.ColorBurn => s <= 0 ? 0 : b >= 1 ? 1 : 1 - Math.Min(1, (1 - b) / s),
            PdfSeparableBlendMode.HardLight => s <= 0.5 ? 2 * b * s : 1 - (2 * (1 - b) * (1 - s)),
            PdfSeparableBlendMode.SoftLight => SoftLight(b, s),
            PdfSeparableBlendMode.Difference => Math.Abs(b - s),
            PdfSeparableBlendMode.Exclusion => b + s - (2 * b * s),
            _ => s
        };
    }

    /// <summary>
    /// The non-separable blend modes in a DeviceCMYK space, as ISO 32000-2 §11.3.5 closes that
    /// clause: C, M and Y are complemented to R, G and B (<c>1 - c</c>), the RGB formulae run on
    /// those, and the result is complemented back. K is not blended at all: it is the BACKDROP's K
    /// for Hue, Saturation and Color and the SOURCE's K for Luminosity.
    ///
    /// <para>This used to convert all four channels to RGB through the colour-managed preview
    /// conversion and back. That cannot return the backdrop's own ink: a grey Hue-blended over pure
    /// black <c>(0 0 0 1)</c> came back as <c>(0 .11 .09 .86)</c>, a lighter, tinted patch where
    /// Ghostscript and mutool leave the black untouched, which painted the "X" Ghent GWG160 and
    /// GWG161 exist to forbid in eight cells (#1528).</para>
    /// </summary>
    private static DeviceCmykColor BlendNonseparableDeviceCmyk(
        DeviceCmykColor backdrop,
        DeviceCmykColor source,
        PdfSeparableBlendMode blend)
    {
        var backdropColor = new RgbColor(1 - backdrop.C, 1 - backdrop.M, 1 - backdrop.Y);
        var sourceColor = new RgbColor(1 - source.C, 1 - source.M, 1 - source.Y);
        var rgb = blend switch
        {
            PdfSeparableBlendMode.Hue => SetLum(SetSat(sourceColor, Sat(backdropColor)), Lum(backdropColor)),
            PdfSeparableBlendMode.Saturation => SetLum(SetSat(backdropColor, Sat(sourceColor)), Lum(backdropColor)),
            PdfSeparableBlendMode.Color => SetLum(sourceColor, Lum(backdropColor)),
            PdfSeparableBlendMode.Luminosity => SetLum(backdropColor, Lum(sourceColor)),
            _ => sourceColor
        };
        return new DeviceCmykColor(
            Math.Clamp(1 - rgb.R, 0, 1),
            Math.Clamp(1 - rgb.G, 0, 1),
            Math.Clamp(1 - rgb.B, 0, 1),
            blend == PdfSeparableBlendMode.Luminosity ? source.K : backdrop.K);
    }

    private readonly record struct RgbColor(double R, double G, double B);

    private static double Lum(RgbColor color)
        => (0.3 * color.R) + (0.59 * color.G) + (0.11 * color.B);

    private static double Sat(RgbColor color)
        => Math.Max(color.R, Math.Max(color.G, color.B)) -
           Math.Min(color.R, Math.Min(color.G, color.B));

    private static RgbColor SetLum(RgbColor color, double targetLum)
    {
        var delta = targetLum - Lum(color);
        return ClipColor(new RgbColor(color.R + delta, color.G + delta, color.B + delta));
    }

    private static RgbColor ClipColor(RgbColor color)
    {
        var lum = Lum(color);
        var min = Math.Min(color.R, Math.Min(color.G, color.B));
        var max = Math.Max(color.R, Math.Max(color.G, color.B));
        var r = color.R;
        var g = color.G;
        var b = color.B;

        if (min < 0)
        {
            r = lum + (((r - lum) * lum) / (lum - min));
            g = lum + (((g - lum) * lum) / (lum - min));
            b = lum + (((b - lum) * lum) / (lum - min));
        }

        if (max > 1)
        {
            r = lum + (((r - lum) * (1 - lum)) / (max - lum));
            g = lum + (((g - lum) * (1 - lum)) / (max - lum));
            b = lum + (((b - lum) * (1 - lum)) / (max - lum));
        }

        return new RgbColor(
            Math.Clamp(r, 0, 1),
            Math.Clamp(g, 0, 1),
            Math.Clamp(b, 0, 1));
    }

    private static RgbColor SetSat(RgbColor color, double targetSat)
    {
        var channels = new[]
        {
            new ColorChannel(0, color.R),
            new ColorChannel(1, color.G),
            new ColorChannel(2, color.B)
        };
        Array.Sort(channels, static (a, b) => a.Value.CompareTo(b.Value));

        var min = channels[0];
        var mid = channels[1];
        var max = channels[2];
        if (max.Value > min.Value)
        {
            mid = mid with { Value = ((mid.Value - min.Value) * targetSat) / (max.Value - min.Value) };
            max = max with { Value = targetSat };
        }
        else
        {
            mid = mid with { Value = 0 };
            max = max with { Value = 0 };
        }
        min = min with { Value = 0 };

        var result = new double[3];
        result[min.Index] = min.Value;
        result[mid.Index] = mid.Value;
        result[max.Index] = max.Value;
        return new RgbColor(result[0], result[1], result[2]);
    }

    private readonly record struct ColorChannel(int Index, double Value);

    /// <summary>
    /// RGB to DeviceCMYK as the inverse of this context's own DeviceCMYK preview
    /// conversion (<see cref="DeviceCmykToRgb(DeviceCmykColor)"/>), so RGB paint folded
    /// into a CMYK backdrop reads back as the colour it was painted (#2219). See
    /// <see cref="DeviceCmykInverse"/>.
    /// </summary>
    private DeviceCmykColor RgbToDeviceCmyk(double r, double g, double b)
    {
        if (_cmykInverse == null)
        {
            var converter = ImageColorConverter.For(_deviceCmyk.PreviewColorSpace);
            var previewSpace = _deviceCmyk.PreviewColorSpace;
            _cmykInverse = converter != null
                ? DeviceCmykInverse.For(converter, (c, m, y, k) =>
                {
                    Span<double> values = stackalloc double[4] { c, m, y, k };
                    var (r8, g8, b8) = converter.ToRgb(values);
                    return (r8 / 255.0, g8 / 255.0, b8 / 255.0);
                })
                : DeviceCmykInverse.For(previewSpace, (c, m, y, k) =>
                {
                    var (fr, fg, fb) = previewSpace.ToRgb(new[] { c, m, y, k });
                    return (fr, fg, fb);
                });
        }

        return _cmykInverse.ToDeviceCmyk(r, g, b);
    }

    private static double SoftLight(double b, double s)
    {
        if (s <= 0.5)
            return b - ((1 - (2 * s)) * b * (1 - b));

        var d = b <= 0.25
            ? (((16 * b - 12) * b) + 4) * b
            : Math.Sqrt(b);
        return b + ((2 * s - 1) * (d - b));
    }

    private static byte ToByte(double value)
        => (byte)Math.Clamp(Math.Round(Math.Clamp(value, 0, 1) * 255), 0, 255);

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
