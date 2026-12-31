using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;
using Excise.Rendering.Resources;
using Excise.Rendering.Skia;
using Excise.Rendering.Transparency;
using SkiaSharp;

namespace Excise.Rendering.PageContent;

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
    private bool? _pageResourcesOverprint;
    private bool _overprintExtGStateSeen;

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
                    (gs.ResolveBool(_page.Document, "OP") || gs.ResolveBool(_page.Document, "op")))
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
    /// <see cref="RgbPageOverprint.End"/> completes it.
    /// </summary>
    private RgbPageOverprint.SpotPaint? BeginSpotOverprintPaint(SKPath path, StrokeSettings? stroke)
    {
        var isStroke = stroke != null;
        if (_canvas.IsCollecting && !_canvas.Page.HasSpotInk)
        {
            _canvas.Page.HasSpotInk = DescribeSpotOverprintSource(
                isStroke ? CurrentStrokeColorSpace : CurrentFillColorSpace,
                isStroke ? CurrentStrokeDeviceCmyk : CurrentFillDeviceCmyk,
                isStroke).Kind == SourceKind.SpotShares;
        }

        if (!_rgbOverprint.CanKeepSpots ||
            _pixels.KeepsCmyk ||
            CurrentSoftMask != null ||
            CurrentBlendMode != SKBlendMode.SrcOver ||
            (isStroke ? CurrentStrokePatternName : CurrentFillPatternName) != null ||
            !PageMayOverprint())
        {
            return null;
        }

        var alpha = isStroke ? CurrentStrokeAlpha : CurrentFillAlpha;
        var source = DescribeSpotOverprintSource(
            isStroke ? CurrentStrokeColorSpace : CurrentFillColorSpace,
            isStroke ? CurrentStrokeDeviceCmyk : CurrentFillDeviceCmyk,
            isStroke);
        switch (source.Kind)
        {
            case SourceKind.SpotShares when alpha >= 1:
                return _rgbOverprint.BeginRecording(
                    path, stroke, source.Process, source.Spot, isStroke ? CurrentStrokeColor : CurrentFillColor);
            case SourceKind.Process when _rgbOverprint.HasSpots &&
                    (isStroke ? CurrentStrokeOverprint : CurrentFillOverprint):
                return _rgbOverprint.BeginOverSpots(path, stroke, source.Process, source.Marked, alpha);
            default:
                return null;
        }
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
            ? PdfFunctions.Evaluate(arr[3], processTints, _page.Document)
            : [0, 0, 0, 0];
        var spotShare = PdfFunctions.Evaluate(arr[3], spotTints, _page.Document);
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
