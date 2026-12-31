using Excise.Core.Document;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;
using Excise.Rendering.Canvas;
using Excise.Rendering.Resources;
using SkiaSharp;

namespace Excise.Rendering.Shadings;

/// <summary>What the graphics state says about how a shading is painted.</summary>
internal readonly record struct ShadingPaintState(SKBlendMode BlendMode, float FillAlpha)
{
    internal byte Alpha => (byte)Math.Clamp(FillAlpha * 255, 0, 255);
}

/// <summary>
/// Paints shadings, for the <c>sh</c> operator and as patterns. The renderer finds the shading, applies the
/// soft mask, and keeps the page's CMYK colorants in step with what was painted.
/// </summary>
internal sealed class ShadingPainter
{
    private readonly PageCanvas _canvas;
    private readonly PdfDocument _document;
    private readonly RenderOptions _options;
    private readonly ShadingEntries _entries;
    private readonly ShadingColorSpaces _colorSpaces;
    private readonly FunctionShadingPainter _functions;
    private readonly GradientShadingPainter _gradients;
    private readonly MeshShadingPainter _meshes;

    internal ShadingPainter(
        PageCanvas canvas, PdfDocument document, RenderOptions options, RenderResourceScope resourceScope,
        ActiveResources resources, CancellationToken cancellationToken)
    {
        _canvas = canvas;
        _document = document;
        _options = options;
        _entries = new ShadingEntries(document);
        _colorSpaces = new ShadingColorSpaces(document, resources);
        _functions = new FunctionShadingPainter(canvas, document, options, _entries, _colorSpaces, cancellationToken);
        _gradients = new GradientShadingPainter(
            canvas, document, options, _entries, new ShadingRamps(document, resourceScope, _entries, _colorSpaces));
        _meshes = new MeshShadingPainter(canvas, document, options, _entries, _colorSpaces);
    }

    /// <summary>
    /// A shading whose /Function no reference renderer can evaluate (unknown
    /// /FunctionType, a Type 4 program that does not compile, ...) is not painted:
    /// mutool, Ghostscript and pdftoppm all leave it out (#2239 probes). Before this
    /// the gradient paths substituted component 0 for every colour, i.e. black.
    /// </summary>
    internal bool HasUnusableFunction(PdfDictionary shading)
    {
        var function = shading.GetOptional("Function");
        if (function == null || PdfFunctions.IsUsable(function, _document))
            return false;

        _options.Diagnostics?.Add("Shading /Function cannot be evaluated; shading not drawn.");
        return true;
    }

    /// <summary>Paints the shading over the clip in force, for <c>sh</c>.</summary>
    /// <returns>Whether it reached the draw call.</returns>
    internal bool Paint(PdfDictionary shading, int shadingType, ShadingPaintState state)
    {
        switch (shadingType)
        {
            case 1:
                return _functions.Paint(shading, state);
            case 2:
            case 3:
                return PaintGradient(shading, shadingType, state);
            case 4:
            case 5:
            case 6:
            case 7:
                return PaintMesh(shading, shadingType, state) == MeshPaint.Drawn;
            default:
                // #633: ShadingType is only defined 1-7; anything else is
                // reserved/invalid. Previously silent — report it so a
                // missing-artwork page has a traceable cause.
                _options.Diagnostics?.Add($"Unsupported ShadingType {shadingType} in sh operator; nothing drawn.");
                return false;
        }
    }

    /// <summary>Fills <paramref name="area"/> with a shading pattern.</summary>
    /// <param name="patternBaseToUser">
    /// From the space the pattern's /Matrix lands in to user space; null when the CTM has no inverse.
    /// </param>
    /// <returns>Whether the pattern was handled, so that no plain colour is painted instead.</returns>
    internal bool PaintPattern(
        SKPath area, PdfDictionary pattern, PdfDictionary shading, int shadingType,
        SKMatrix? patternBaseToUser, ShadingPaintState state)
    {
        if (shadingType is < 1 or > 7)
        {
            // #633: a page missing artwork needs a reason. Every other way to paint nothing
            // (missing stream, empty mesh, degenerate bounds) is the shading's own; this one
            // is a ShadingType PDF never defines.
            _options.Diagnostics?.Add($"Unsupported ShadingType {shadingType} in pattern fill; nothing drawn.");
            return false;
        }

        var saved = _canvas.Save();
        try
        {
            _canvas.ClipPath(area, SKClipOperation.Intersect, _options.AntiAlias);
            if (Background(shading) is not { } background)
                return PaintPatternShading(pattern, shading, shadingType, patternBaseToUser, state);

            // The pattern is one object: it is blended once, not the background and then the shading.
            using var layer = new SKPaint
            {
                Color = SKColors.White.WithAlpha(state.Alpha),
                BlendMode = state.BlendMode
            };
            using var fill = new SKPaint { Color = background };
            var bounds = _canvas.LocalClipBounds;
            _canvas.SaveLayer(bounds, layer);
            _canvas.DrawRect(bounds, fill);
            PaintPatternShading(
                pattern, shading, shadingType, patternBaseToUser, new ShadingPaintState(SKBlendMode.SrcOver, 1));
            return true;
        }
        finally
        {
            _canvas.RestoreToCount(saved);
        }
    }

    private bool PaintPatternShading(
        PdfDictionary pattern, PdfDictionary shading, int shadingType,
        SKMatrix? patternBaseToUser, ShadingPaintState state)
    {
        if (patternBaseToUser is { } toUser)
            _canvas.Concat(in toUser);
        var patternMatrix = _entries.Matrix(pattern);
        _canvas.Concat(in patternMatrix);

        // False only when the mesh decodes to nothing; true once it decoded, also when its
        // bounds are degenerate and nothing is drawn.
        if (shadingType >= 4)
            return PaintMesh(shading, shadingType, state) != MeshPaint.Empty;

        // #1511 gave the other types a bool ("reached the draw call"). It is DELIBERATELY
        // discarded here: this method's own bool means "this pattern was handled", and it
        // feeds the caller's fallbacks (a path's solid fill, StencilMask). Returning the
        // type's answer instead would make one that bailed on a degenerate clip fall back
        // to painting a solid colour.
        if (shadingType == 1)
            _functions.Paint(shading, state);
        else
            PaintGradient(shading, shadingType, state);
        return true;
    }

    // §8.7.4.3, Table 77: painted over the whole area before the shading, also outside /BBox, and only when
    // the shading is a pattern. Its components are the colour space's, not the input of the /Function.
    private SKColor? Background(PdfDictionary shading)
    {
        if (_entries.Numbers(shading, "Background") is not { Length: > 0 } components)
            return null;

        var colorSpace = _colorSpaces.Resolve(shading);
        return components.Length >= colorSpace.Components ? ShadingColorSpaces.ToColor(components, colorSpace) : null;
    }

    private bool PaintGradient(PdfDictionary shading, int shadingType, ShadingPaintState state)
    {
        _canvas.Save();
        try
        {
            ClipToBoundingBox(shading);
            return shadingType == 2 ? _gradients.PaintAxial(shading, state) : _gradients.PaintRadial(shading, state);
        }
        finally
        {
            _canvas.Restore();
        }
    }

    private MeshPaint PaintMesh(PdfDictionary shading, int shadingType, ShadingPaintState state)
    {
        if (shading is not PdfStream stream)
            return MeshPaint.Empty;

        _canvas.Save();
        try
        {
            ClipToBoundingBox(shading);
            return _meshes.Paint(stream, shadingType, state);
        }
        finally
        {
            _canvas.Restore();
        }
    }

    // An empty /BBox does not clip. A function shading, which intersects its own bounds with /BBox, draws
    // nothing then.
    private void ClipToBoundingBox(PdfDictionary shading)
    {
        if (_entries.BoundingBox(shading) is { Width: > 0, Height: > 0 } bbox)
            _canvas.ClipRect(bbox, SKClipOperation.Intersect, _options.AntiAlias);
    }
}
