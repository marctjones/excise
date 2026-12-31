using Excise.Core.Document;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;
using Excise.Rendering.Resources;
using SkiaSharp;

namespace Excise.Rendering.Shadings;

/// <summary>Finds the colour ramp of an axial or radial shading.</summary>
internal sealed class ShadingRamps
{
    private const int SampleCount = 384;

    // Shared by every two-stop ramp; SKShader.Create* copies it and nothing writes it.
    private static readonly float[] TwoStopPositions = [0f, 1f];

    private readonly PdfDocument _document;
    private readonly RenderResourceScope _resourceScope;
    private readonly ShadingEntries _entries;
    private readonly ShadingColorSpaces _colorSpaces;

    internal ShadingRamps(
        PdfDocument document, RenderResourceScope resourceScope, ShadingEntries entries, ShadingColorSpaces colorSpaces)
    {
        _document = document;
        _resourceScope = resourceScope;
        _entries = entries;
        _colorSpaces = colorSpaces;
    }

    /// <summary>
    /// The colour ramp of an axial or radial shading over s in [0, 1]:
    /// the sampled stops when the function needs them, else its two ends.
    /// </summary>
    internal ShadingRamp Resolve(PdfDictionary shading)
    {
        var colors = ResolveColors(shading);
        return colors is { Stops.Length: > 2, Positions: not null }
            ? new ShadingRamp(colors.Stops, colors.Positions)
            : new ShadingRamp([colors.Start, colors.End], TwoStopPositions);
    }

    /// <summary>
    /// Memoised per render (#1404). Every `sh` used to re-evaluate the shading
    /// function at 2 + (SampleCount + 1) points; bug1721218
    /// paints 3,523 `sh` over 41 shadings, i.e. ~1.36M evaluations for ~16K
    /// distinct ones.
    ///
    /// What the result depends on, checked against the uncached body below:
    /// the shading dictionary's /ColorSpace, /Function and /Domain entries;
    /// the document (Resolve, PdfFunctions, and the per-document
    /// DeviceCMYK output-intent instance behind FromName); and nothing from the
    /// graphics state, canvas, alpha or blend mode — those are applied later in
    /// GradientShadingPainter. The document is fixed for a
    /// RenderResourceScope (one per RenderPage). The one CONTEXT dependency is
    /// a /ColorSpace given as a NAME: ActiveResources.ColorSpace walks the current
    /// resource stack for /DefaultGray|RGB|CMYK and for a same-named
    /// /ColorSpace resource, so the same shading dictionary can resolve to
    /// different colours inside different form XObjects. That resource object
    /// is therefore part of the key (ColorSpaceSource, shared with
    /// ColorSpace so the key cannot drift from the lookup).
    /// </summary>
    private GradientColors ResolveColors(PdfDictionary shading)
    {
        if (!_colorSpaces.TryGetSource(shading, out var colorSpaceSource))
            return ResolveUncached(shading);

        if (!_resourceScope.TryGetGradientColors(shading, colorSpaceSource, out var colors) || colors is null)
        {
            colors = ResolveUncached(shading);
            _resourceScope.CacheGradientColors(shading, colorSpaceSource, colors);
        }

        return colors;
    }

    private GradientColors ResolveUncached(PdfDictionary shading)
    {
        var colorSpace = _colorSpaces.Resolve(shading);
        var funcRef = shading.GetOptional("Function");
        var funcObj = funcRef != null ? _document.Resolve(funcRef) : null;
        var domain = _entries.Numbers(shading, "Domain")
                     ?? (funcObj is PdfDictionary function ? _entries.Numbers(function, "Domain") : null)
                     ?? new[] { 0.0, 1.0 };
        var domainMin = domain.Length >= 2 ? domain[0] : 0.0;
        var domainMax = domain.Length >= 2 ? domain[1] : 1.0;
        if (Math.Abs(domainMax - domainMin) < 1e-9)
            domainMax = domainMin + 1.0;

        var c0 = PdfFunctions.Evaluate(funcObj, domainMin, _document) ?? new[] { 0.0 };
        var c1 = PdfFunctions.Evaluate(funcObj, domainMax, _document) ?? new[] { 1.0 };

        var startColor = ShadingColorSpaces.ToColor(c0, colorSpace);
        var endColor = ShadingColorSpaces.ToColor(c1, colorSpace);

        var (stops, positions) = NeedsSampling(funcObj)
            ? Sample(funcObj, colorSpace, domainMin, domainMax)
            : (null, null);

        return new GradientColors(startColor, endColor, stops, positions);
    }

    private (SKColor[] stops, float[] positions) Sample(
        PdfObject? funcObj,
        PdfColorSpace colorSpace,
        double domainMin,
        double domainMax)
    {
        var stops = new SKColor[SampleCount + 1];
        var positions = new float[SampleCount + 1];

        for (var i = 0; i <= SampleCount; i++)
        {
            var position = (double)i / SampleCount;
            var t = domainMin + ((domainMax - domainMin) * position);
            var comps = PdfFunctions.Evaluate(funcObj, t, _document) ?? new[] { 0.0 };
            stops[i] = ShadingColorSpaces.ToColor(comps, colorSpace);
            positions[i] = (float)position;
        }

        return (stops, positions);
    }

    private bool NeedsSampling(PdfObject? funcObj)
    {
        if (funcObj == null)
            return false;

        var resolved = _document.Resolve(funcObj);
        if (resolved is PdfArray array)
            return array.Any(NeedsSampling);

        if (resolved is not PdfDictionary function)
            return false;

        return function.ResolveInt(_document, "FunctionType", -1) switch
        {
            0 or 3 or 4 => true,
            2 => Math.Abs(function.ResolveNumber(_document, "N", 1.0) - 1.0) > 1e-9,
            _ => false
        };
    }
}
