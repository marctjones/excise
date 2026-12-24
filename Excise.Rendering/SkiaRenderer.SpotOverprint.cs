using System.Runtime.InteropServices;
using Excise.Core.ColorSpaces;
using Excise.Core.Primitives;
using Excise.Rendering.Transparency;
using SkiaSharp;

namespace Excise.Rendering;

/// <summary>
/// Process-colour overprint over a spot colourant on a page with no transparency
/// group (#2271).
///
/// <para>ISO 32000-2 §8.6.7: a paint in a device colour space marks the process
/// colourants of the output device, all four on a CMYK device, and with overprint on
/// leaves every other colourant as it was. A spot ink is such a colourant. So
/// <c>.5 g</c>, or <c>0 0 0 .5 k</c> at /OPM 0, over a spot sets C, M, Y and K and
/// keeps the spot; over a process green the same paint replaces the green. /OPM 1
/// narrows a DeviceCMYK paint to its nonzero components; a Separation or DeviceN
/// that names only process colourants marks just those.</para>
///
/// <para>The page is RGB, and the overprint loop (<c>TryPaintDeviceCmykOverprintPath</c>)
/// recovers the backdrop's colourants by inverting RGB to CMYK, which cannot tell a
/// spot green from a process green: the spot was knocked out (GWG030's X). So a
/// Separation or DeviceN paint that names a spot records, per fully covered pixel,
/// its process share and its spot share (<see cref="SpotInkPlane"/>), and a later
/// process-colour overprint over a still-valid record is recomposed from those
/// shares after it has drawn. The draw itself is unchanged, so the clip and
/// antialiasing are Skia's: a pixel the paint did not change is left alone.</para>
///
/// <para>Scope: the page bitmap only (no transparency group, knockout group or soft
/// mask), Normal blend, fills and strokes. Images, shadings and text neither record
/// nor recompose; a later paint by any of them retires a record by changing the
/// pixel under it.</para>
/// </summary>
internal partial class RenderContext
{
    private SpotInkPlane? _spotInkPlane;
    private bool? _pageResourcesOverprint;
    private bool _overprintExtGStateSeen;

    private enum SpotPaintKind
    {
        Record,
        Recompose,
    }

    private sealed class SpotPaint
    {
        public required SpotPaintKind Kind { get; init; }
        public required int Left { get; init; }
        public required int Top { get; init; }
        public required int Right { get; init; }
        public required int Bottom { get; init; }
        public required SKMatrix Matrix { get; init; }
        public required SKPaintStyle Style { get; init; }
        public required float StrokeWidth { get; init; }
        public required int LineCap { get; init; }
        public required int LineJoin { get; init; }
        public required float MiterLimit { get; init; }
        public SKPathEffect? PathEffect { get; init; }
        public float Alpha { get; init; } = 1;

        // Record: the shares of the paint and the pixel it draws at full coverage.
        public DeviceCmykColor Process { get; init; }
        public DeviceCmykColor Spot { get; init; }
        public uint ExpectedPixel { get; init; }

        // Recompose: the source's process colour, which process colourants it marks,
        // and the valid records under the paint, read before it drew.
        public DeviceCmykColor Source { get; init; }
        public bool[] Marked { get; init; } = [];
        public List<(int X, int Y, uint Before, DeviceCmykColor Process, DeviceCmykColor Spot)> Records { get; init; } = [];
    }

    /// <summary>Called by ApplyExtGState: a page that turns overprint on mid-stream still records.</summary>
    private void NoteOverprintExtGState(bool strokeOverprint, bool fillOverprint)
    {
        if (strokeOverprint || fillOverprint)
            _overprintExtGStateSeen = true;
    }

    private bool PageMayOverprint()
    {
        if (_overprintExtGStateSeen)
            return true;

        if (_pageResourcesOverprint is { } known)
            return known;

        var found = false;
        if (_page.Resources?.GetOptional("ExtGState") is { } extGStatesObj &&
            _page.Document.Resolve(extGStatesObj) is PdfDictionary extGStates)
        {
            foreach (var entry in extGStates)
            {
                if (_page.Document.Resolve(entry.Value) is PdfDictionary gs &&
                    (gs.GetBool("OP") || gs.GetBool("op")))
                {
                    found = true;
                    break;
                }
            }
        }

        _pageResourcesOverprint = found;
        return found;
    }

    /// <summary>
    /// Decides, before a fill or stroke draws, whether it records a spot or recomposes
    /// over one. Returns null for every other paint, which then costs nothing more.
    /// </summary>
    private SpotPaint? BeginSpotOverprintPaint(
        SKPath path,
        SKPaintStyle style,
        float strokeWidth,
        int lineCap,
        int lineJoin,
        float miterLimit,
        SKPathEffect? pathEffect)
    {
        if (_canvas.IsCollecting && !_canvas.Page.HasSpotInk)
        {
            var isStroked = style == SKPaintStyle.Stroke;
            _canvas.Page.HasSpotInk = DescribeSpotOverprintSource(
                isStroked ? CurrentStrokeColorSpace : CurrentFillColorSpace,
                isStroked ? CurrentStrokeDeviceCmyk : CurrentFillDeviceCmyk,
                isStroked).Kind == SourceKind.SpotShares;
        }

        if (_rootBitmap == null ||
            _rootBitmap.ColorType != SKColorType.Rgba8888 ||
            CurrentSoftMask != null ||
            CurrentBlendMode != SKBlendMode.SrcOver ||
            _deviceCmyk.IsInTransparencyGroup ||
            _deviceCmyk.IsInKnockoutGroup ||
            !PageMayOverprint())
        {
            return null;
        }

        var isStroke = style == SKPaintStyle.Stroke;
        var colorSpaceName = isStroke ? CurrentStrokeColorSpace : CurrentFillColorSpace;
        var patternName = isStroke ? CurrentStrokePatternName : CurrentFillPatternName;
        if (patternName != null)
            return null;

        var alpha = isStroke ? CurrentStrokeAlpha : CurrentFillAlpha;
        var overprint = isStroke ? CurrentStrokeOverprint : CurrentFillOverprint;
        var deviceCmyk = isStroke ? CurrentStrokeDeviceCmyk : CurrentFillDeviceCmyk;

        var source = DescribeSpotOverprintSource(colorSpaceName, deviceCmyk, isStroke);
        if (source.Kind == SourceKind.Other)
            return null;

        if (source.Kind == SourceKind.SpotShares && alpha < 1)
            return null;

        if (source.Kind != SourceKind.SpotShares && (!overprint || _spotInkPlane == null))
            return null;

        var matrix = _canvas.TotalMatrix;
        var bounds = GetDeviceCmykPaintBounds(path, matrix, style, strokeWidth, lineCap, lineJoin, miterLimit, pathEffect);
        var left = Math.Clamp((int)Math.Floor(bounds.Left) - 1, 0, _rootBitmap.Width);
        var top = Math.Clamp((int)Math.Floor(bounds.Top) - 1, 0, _rootBitmap.Height);
        var right = Math.Clamp((int)Math.Ceiling(bounds.Right) + 1, 0, _rootBitmap.Width);
        var bottom = Math.Clamp((int)Math.Ceiling(bounds.Bottom) + 1, 0, _rootBitmap.Height);
        if (right <= left || bottom <= top)
            return null;

        if (source.Kind == SourceKind.SpotShares)
        {
            var color = isStroke ? CurrentStrokeColor : CurrentFillColor;
            return new SpotPaint
            {
                Kind = SpotPaintKind.Record,
                Left = left,
                Top = top,
                Right = right,
                Bottom = bottom,
                Matrix = matrix,
                Style = style,
                StrokeWidth = strokeWidth,
                LineCap = lineCap,
                LineJoin = lineJoin,
                MiterLimit = miterLimit,
                PathEffect = pathEffect,
                Process = source.Process,
                Spot = source.Spot,
                ExpectedPixel = PackPixel(color.Red, color.Green, color.Blue, 255),
            };
        }

        if (!_spotInkPlane!.AnyTileIn(left, top, right, bottom))
            return null;

        _canvas.Flush();
        var pixels = GetRootPixelSpan();
        var rowBytes = _rootBitmap.RowBytes;
        var records = new List<(int, int, uint, DeviceCmykColor, DeviceCmykColor)>();
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                var before = MemoryMarshal.Read<uint>(pixels[((y * rowBytes) + (x * 4))..]);
                if (_spotInkPlane.TryGet(x, y, before, out var process, out var spot))
                    records.Add((x, y, before, process, spot));
            }
        }

        if (records.Count == 0)
            return null;

        return new SpotPaint
        {
            Kind = SpotPaintKind.Recompose,
            Left = left,
            Top = top,
            Right = right,
            Bottom = bottom,
            Matrix = matrix,
            Style = style,
            StrokeWidth = strokeWidth,
            LineCap = lineCap,
            LineJoin = lineJoin,
            MiterLimit = miterLimit,
            PathEffect = pathEffect,
            Alpha = alpha,
            Source = source.Process,
            Marked = source.Marked,
            Records = records,
        };
    }

    /// <summary>Completes a paint that <see cref="BeginSpotOverprintPaint"/> took on.</summary>
    private void EndSpotOverprintPaint(SKPath path, SpotPaint? paint)
    {
        if (paint == null || _rootBitmap == null)
            return;

        _canvas.Flush();
        var (mask, maskOriginX, maskOriginY) = RasterizeDeviceCmykCoverageMask(
            path, paint.Matrix, paint.Left, paint.Top, paint.Right, paint.Bottom,
            paint.Style, paint.StrokeWidth, paint.LineCap, paint.LineJoin, paint.MiterLimit, paint.PathEffect);
        var maskPixels = mask.GetPixelSpan();
        var maskRowBytes = mask.RowBytes;
        var pixels = GetRootPixelSpan();
        var rowBytes = _rootBitmap.RowBytes;

        if (paint.Kind == SpotPaintKind.Record)
        {
            _spotInkPlane ??= new SpotInkPlane(_rootBitmap.Width, _rootBitmap.Height);
            for (var y = paint.Top; y < paint.Bottom; y++)
            {
                var maskRow = (y - maskOriginY) * maskRowBytes;
                for (var x = paint.Left; x < paint.Right; x++)
                {
                    if (maskPixels[maskRow + ((x - maskOriginX) * 4) + 3] != 255)
                        continue;

                    // The pixel holds exactly the paint's colour only where the paint
                    // reached it: a clipped-out pixel is not recorded.
                    var current = MemoryMarshal.Read<uint>(pixels[((y * rowBytes) + (x * 4))..]);
                    if (current == paint.ExpectedPixel)
                        _spotInkPlane.Set(x, y, current, paint.Process, paint.Spot);
                }
            }

            return;
        }

        var changed = false;
        foreach (var (x, y, before, recordedProcess, spot) in paint.Records)
        {
            var offset = (y * rowBytes) + (x * 4);
            var current = MemoryMarshal.Read<uint>(pixels[offset..]);
            if (current == before)
                continue; // the paint did not reach this pixel (clip, or outside the shape)

            var coverage = maskPixels[((y - maskOriginY) * maskRowBytes) + ((x - maskOriginX) * 4) + 3] / 255.0;
            var effective = Math.Clamp(paint.Alpha * coverage, 0, 1);
            if (effective <= 0)
            {
                _spotInkPlane!.Clear(x, y);
                continue;
            }

            var process = new DeviceCmykColor(
                paint.Marked[0] ? paint.Source.C : recordedProcess.C,
                paint.Marked[1] ? paint.Source.M : recordedProcess.M,
                paint.Marked[2] ? paint.Source.Y : recordedProcess.Y,
                paint.Marked[3] ? paint.Source.K : recordedProcess.K);

            // A record's stamp is opaque, so its bytes are the unpremultiplied colour.
            var br = (before & 0xFF) / 255.0;
            var bg = ((before >> 8) & 0xFF) / 255.0;
            var bb = ((before >> 16) & 0xFF) / 255.0;

            // Unchanged process colourants leave the pixel exactly as it was: the
            // overprint is invisible there (GWG030's X). Converting the same colour
            // again could differ from the original paint's conversion by a level.
            double r, g, b;
            if (SpotInkPlane.Quantise(process) == recordedProcess)
            {
                (r, g, b) = (br, bg, bb);
            }
            else
            {
                (r, g, b) = DeviceCmykToRgb(CombineInks(process, spot));
            }

            r = (r * effective) + (br * (1 - effective));
            g = (g * effective) + (bg * (1 - effective));
            b = (b * effective) + (bb * (1 - effective));
            WritePremulRgba(pixels, offset, ToByte(r), ToByte(g), ToByte(b), 255);
            changed = true;

            if (effective >= 1)
                _spotInkPlane!.Set(x, y, MemoryMarshal.Read<uint>(pixels[offset..]), process, spot);
            else
                _spotInkPlane!.Clear(x, y);
        }

        if (changed)
            _rootBitmap.NotifyPixelsChanged();
    }

    /// <summary>
    /// Two inks on one pixel, one colourant at a time: what is not covered by either.
    /// The same rule the multiplicative tint transforms of real DeviceN spaces use.
    /// </summary>
    private static DeviceCmykColor CombineInks(DeviceCmykColor a, DeviceCmykColor b)
        => new(
            1 - ((1 - a.C) * (1 - b.C)),
            1 - ((1 - a.M) * (1 - b.M)),
            1 - ((1 - a.Y) * (1 - b.Y)),
            1 - ((1 - a.K) * (1 - b.K)));

    private static uint PackPixel(byte r, byte g, byte b, byte a)
    {
        Span<byte> bytes = [r, g, b, a];
        return MemoryMarshal.Read<uint>(bytes);
    }

    private enum SourceKind
    {
        Other,
        /// <summary>A Separation or DeviceN that names a spot: records its shares.</summary>
        SpotShares,
        /// <summary>A paint that marks only process colourants: recomposes over a record.</summary>
        Process,
    }

    private readonly record struct SpotSource(
        SourceKind Kind,
        DeviceCmykColor Process,
        DeviceCmykColor Spot,
        bool[] Marked);

    private static readonly bool[] AllProcessColourants = [true, true, true, true];

    private SpotSource DescribeSpotOverprintSource(string colorSpaceName, DeviceCmykColor? deviceCmyk, bool isStroke)
    {
        var other = new SpotSource(SourceKind.Other, default, default, []);
        switch (colorSpaceName)
        {
            case "DeviceGray":
                return DescribeDeviceSource(PdfColorSpaceType.DeviceGray, deviceCmyk, isStroke);
            case "DeviceCMYK":
                return DescribeDeviceSource(PdfColorSpaceType.DeviceCMYK, deviceCmyk, isStroke);
            case "DeviceRGB":
                return other;
        }

        var cs = ResolveColorSpace(colorSpaceName);
        if (cs == null)
            return other;
        if (cs.Type is PdfColorSpaceType.DeviceGray or PdfColorSpaceType.DeviceCMYK)
            return DescribeDeviceSource(cs.Type, deviceCmyk, isStroke);
        if (cs.Type == PdfColorSpaceType.ICCBased && cs.Components == 4)
            return DescribeDeviceSource(PdfColorSpaceType.DeviceCMYK, deviceCmyk, isStroke);
        if (cs.Type is not (PdfColorSpaceType.Separation or PdfColorSpaceType.DeviceN))
            return other;

        if (ResolveColorSpaceObject(colorSpaceName) is not { } csObj ||
            _page.Document.Resolve(csObj) is not PdfArray arr ||
            arr.Count < 4 ||
            arr[0] is not PdfName family ||
            PdfColorSpace.Parse(arr[2], _page.Document).Type != PdfColorSpaceType.DeviceCMYK)
        {
            return other;
        }

        string[] names;
        if (family.Value == "Separation" && arr[1] is PdfName separationName)
        {
            names = [separationName.Value];
        }
        else if (family.Value == "DeviceN" && _page.Document.Resolve(arr[1]) is PdfArray nameArray)
        {
            names = nameArray.Select(n => (n as PdfName)?.Value ?? string.Empty).ToArray();
        }
        else
        {
            return other;
        }

        if (names.Any(n => n is "All" or ""))
            return other;

        var marked = new bool[4];
        var hasSpot = false;
        foreach (var name in names)
        {
            switch (name)
            {
                case "Cyan": marked[0] = true; break;
                case "Magenta": marked[1] = true; break;
                case "Yellow": marked[2] = true; break;
                case "Black": marked[3] = true; break;
                case "None": break;
                default: hasSpot = true; break;
            }
        }

        if (!hasSpot)
        {
            return deviceCmyk is { } tint
                ? new SpotSource(SourceKind.Process, tint, default, marked)
                : other;
        }

        // The tints the paint was set with. Its process share is the tint transform
        // with every spot input at 0; its spot share is the transform with every
        // process input at 0. For the usual multiplicative transform the two combine
        // back to the full colour (CombineInks).
        var operandSource = isStroke ? CurrentStrokeColorSource : CurrentFillColorSource;
        var produced = isStroke ? CurrentStrokeColor : CurrentFillColor;
        if (operandSource == null ||
            operandSource.ColorSpace != colorSpaceName ||
            operandSource.Produced != produced)
        {
            return other;
        }

        var tints = operandSource.Operands.Where(o => o is not PdfName).Select(o => o.TryGetNumber(out var n) ? n : 0).ToArray();
        if (tints.Length != names.Length)
            return other;

        var processTints = new double[tints.Length];
        var spotTints = new double[tints.Length];
        for (var i = 0; i < tints.Length; i++)
        {
            var isProcess = names[i] is "Cyan" or "Magenta" or "Yellow" or "Black";
            processTints[i] = isProcess ? tints[i] : 0;
            spotTints[i] = isProcess || names[i] == "None" ? 0 : tints[i];
        }

        var processShare = names.Any(n => n is "Cyan" or "Magenta" or "Yellow" or "Black")
            ? PdfFunctionEvaluator.Evaluate(arr[3], processTints, _page.Document)
            : [0, 0, 0, 0];
        var spotShare = PdfFunctionEvaluator.Evaluate(arr[3], spotTints, _page.Document);
        if (processShare is not { Length: >= 4 } || spotShare is not { Length: >= 4 })
            return other;

        return new SpotSource(
            SourceKind.SpotShares,
            SpotInkPlane.Quantise(new DeviceCmykColor(processShare[0], processShare[1], processShare[2], processShare[3])),
            new DeviceCmykColor(spotShare[0], spotShare[1], spotShare[2], spotShare[3]),
            []);
    }

    private SpotSource DescribeDeviceSource(PdfColorSpaceType type, DeviceCmykColor? deviceCmyk, bool isStroke)
    {
        switch (type)
        {
            case PdfColorSpaceType.DeviceGray:
                // A gray paint marks all four process colourants: K = 1 - gray, C = M = Y = 0
                // (ISO 32000-2 §10.4.2.3 with no black generation for gray).
                var color = isStroke ? CurrentStrokeColor : CurrentFillColor;
                return new SpotSource(
                    SourceKind.Process,
                    new DeviceCmykColor(0, 0, 0, 1 - (color.Red / 255.0)),
                    default,
                    AllProcessColourants);
            case PdfColorSpaceType.DeviceCMYK when deviceCmyk is { } cmyk:
                // /OPM 1 narrows DeviceCMYK to its nonzero components; /OPM 0 marks all four.
                var marked = CurrentOverprintMode == 1
                    ? new[] { cmyk.C != 0, cmyk.M != 0, cmyk.Y != 0, cmyk.K != 0 }
                    : AllProcessColourants;
                return new SpotSource(SourceKind.Process, cmyk, default, marked);
            default:
                return new SpotSource(SourceKind.Other, default, default, []);
        }
    }
}
