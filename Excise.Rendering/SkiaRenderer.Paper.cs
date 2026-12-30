using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Rendering.Images;
using Excise.Rendering.Paper;
using Excise.Rendering.Transparency;
using SkiaSharp;

namespace Excise.Rendering;

public partial class SkiaRenderer
{
    /// <summary>
    /// Draw a page into finished shapes at the printer's resolution, so that line widths and picture
    /// detail are chosen for paper, instead of into a bitmap.
    /// </summary>
    internal PaperPage CollectForPaper(PdfPage page, RenderOptions options, CancellationToken cancellationToken)
    {
        var scale = options.Dpi / 72f;
        var box = ResolveEffectiveRenderBox(page);
        float left = (float)box.Left * scale, bottom = (float)box.Bottom * scale;
        float right = (float)box.Right * scale, top = (float)box.Top * scale;
        var isTurned = page.Rotation is 90 or 270;
        var width = isTurned ? top - bottom : right - left;
        var height = isTurned ? right - left : top - bottom;
        var toPaper = page.Rotation switch
        {
            90 => new SKMatrix(0, scale, -bottom, scale, 0, -left, 0, 0, 1),
            180 => new SKMatrix(-scale, 0, right, 0, scale, -bottom, 0, 0, 1),
            270 => new SKMatrix(0, -scale, top, -scale, 0, right, 0, 0, 1),
            _ => new SKMatrix(scale, 0, -left, 0, -scale, top, 0, 0, 1),
        };

#pragma warning disable CA2000 // returned to the caller, or disposed below
        var paper = new PaperPage(
            width, height, options.Dpi, IsDeviceCmykTransparencyGroup(page.Dictionary.GetOptional("Group"), page.Document));
#pragma warning restore CA2000
        try
        {
            using var nowhere = new SKNoDrawCanvas((int)Math.Ceiling(width), (int)Math.Ceiling(height));
            nowhere.SetMatrix(toPaper);
            using var scope = new RenderResourceScope(
                options.ReleaseDecodedImageSamples, options.ImageSampleStreamSink, page.Dictionary);
            using var context = new RenderContext(nowhere, page, options, scope, cancellationToken, paper: paper)
            {
                PageInDevice = SKRect.Create(0, 0, width, height),
            };
            context.Render();
            return paper;
        }
        catch
        {
            paper.Dispose();
            throw;
        }
    }
}

internal partial class RenderContext
{
    /// <summary>
    /// True when what is about to be drawn cannot be written as shapes, because its colours depend on
    /// what is under it; its area is then marked to go in as a picture.
    /// </summary>
    private bool GoesOnPaperAsPicture(SKRect? localBounds, SKBlendMode blendMode, float alpha)
    {
        if (!_canvas.IsCollecting || !NeedsPictureOnPaper(blendMode, alpha))
            return false;
        _canvas.NeedPicture(localBounds);
        return true;
    }

    private bool NeedsPictureOnPaper(SKBlendMode blendMode, float alpha) =>
        CurrentSoftMask != null || blendMode != SKBlendMode.SrcOver || (alpha < 1 && _canvas.Page.CompositesInCmyk);

    /// <summary>Overprint keeps the inks underneath, which shapes in RGB cannot (§11.7.4).</summary>
    private bool OverprintsOnPaper(SKPath path, DeviceCmykColor? sourceCmyk, StrokeSettings? stroke)
    {
        if (!_canvas.IsCollecting || sourceCmyk is not { } source || CurrentSoftMask != null)
            return false;
        var mixesInk = IsOverprintActive(StyleOf(stroke)) && CmykBlending.HasZeroComponent(source);
        var keepsSpots = _canvas.Page.HasSpotInk &&
            (stroke != null ? CurrentStrokeOverprint : CurrentFillOverprint);
        if (!mixesInk && !keepsSpots)
            return false;

        // The join stays a miter whatever the line's is: its reach is the safe bound.
        using var paint = new SKPaint { Style = StyleOf(stroke), StrokeWidth = stroke?.Width ?? 1, StrokeMiter = stroke?.MiterLimit ?? 10 };
        var bounds = PageCanvas.PaintBounds(path, paint);
        var onPage = _canvas.TotalMatrix.MapRect(bounds);
        onPage.Inflate(0.5f, 0.5f);
        // On bare paper it is ordinary ink.
        if (!_canvas.Page.HasInkIn(onPage))
            return false;
        _canvas.NeedPicture(bounds);
        return true;
    }

    /// <summary>
    /// A pattern fill on paper: the outline is a shape, and what fills it a picture, finer for a pattern
    /// with edges than for a gradient.
    /// </summary>
    private bool FillPatternOnPaper(SKPath path, bool isTiling, Func<SKPath, bool> fill)
    {
        if (GoesOnPaperAsPicture(path.Bounds, CurrentBlendMode, !_paintsStrokePattern ? CurrentFillAlpha : CurrentStrokeAlpha))
            return true;
        _canvas.Save();
        try
        {
            _canvas.ClipPath(path);
            var bounds = path.Bounds;
            using var everything = new SKPath();
            // Past the outline, so that the clip alone makes the edge.
            everything.AddRect(SKRect.Inflate(bounds, bounds.Width + 1, bounds.Height + 1));
            return _canvas.DrawAsPicture(
                bounds, isTiling ? PaperPage.MaxDpi : PaperPage.SmoothDpi, () => fill(everything));
        }
        finally
        {
            _canvas.Restore();
        }
    }

    private bool FillImageMaskOnPaper(Excise.Objects.Primitives.PdfStream mask, int width, int height)
    {
        using var square = new SKPath();
        square.AddRect(new SKRect(0, 0, 1, 1));
        return FillPatternOnPaper(square, isTiling: true, _ => TryDrawImageMaskWithPattern(mask, width, height));
    }

    // The text of the string being shown, one entry a glyph, while collecting for paper.
    private IReadOnlyList<string>? _shownText;

    internal PlacedGlyph[] Placed(ushort[] ids, SKPoint[]? positions, float[]? scales, SKFont font)
    {
        positions ??= font.GetGlyphPositions(ids);
        var count = Math.Min(ids.Length, positions.Length);
        var glyphs = new PlacedGlyph[count];
        for (var i = 0; i < count; i++)
            glyphs[i] = new PlacedGlyph(ids[i], positions[i], scales?[i] ?? 1, _shownText?.Count == ids.Length ? _shownText[i] : "");
        return glyphs;
    }

    /// <summary>Stroked glyphs on paper are lines around their outlines.</summary>
    internal void StrokeGlyphsOnPaper(PlacedGlyph[] glyphs, SKFont font, SKPaint paint)
    {
        using var outline = new SKPath();
        foreach (var glyph in glyphs)
        {
            using var shape = font.GetGlyphPath(glyph.Id);
            if (shape is not { IsEmpty: false })
                continue;
            shape.Transform(new SKMatrix(glyph.HorizontalScale, 0, glyph.Position.X, 0, 1, glyph.Position.Y, 0, 0, 1));
            outline.AddPath(shape);
        }
        AsGlyphMarks(() => _canvas.DrawPath(outline, paint));
    }

    private void AsGlyphMarks(Action draw)
    {
        if (!_canvas.IsCollecting)
        {
            draw();
            return;
        }
        var page = _canvas.Page;
        var outer = page.IsDrawingGlyph;
        page.IsDrawingGlyph = true;
        try
        {
            draw();
        }
        finally
        {
            page.IsDrawingGlyph = outer;
        }
    }

    /// <summary>What <see cref="RenderWithCurrentSoftMask"/> is about to draw when its caller names no bounds.</summary>
    private SKRect? CurrentInkBounds(SKPaint paint) =>
        _canvas.IsCollecting && _currentPath != null ? PageCanvas.PaintBounds(_currentPath, paint) : null;

    private void DrawImageOnPaper(Excise.Objects.Primitives.PdfStream image, int width, int height, Action draw)
    {
        var unitSquare = new SKRect(0, 0, 1, 1);
        // Its own mask overrides the soft mask in force (§11.6.4.3).
        var ownMask = ImageDictionary.ImageOverridesGraphicsStateSoftMask(image, _page.Document);
        var overprints = _canvas.Page.CompositesInCmyk && CurrentFillOverprint;
        if (overprints || (CurrentSoftMask != null && !ownMask) || CurrentBlendMode != SKBlendMode.SrcOver ||
            (CurrentFillAlpha < 1 && _canvas.Page.CompositesInCmyk))
        {
            _canvas.NeedPicture(unitSquare);
            return;
        }

        // A mask finer than its picture, as in a scan split into layers, sets how sharp the result is.
        if (image.GetOptional("Mask") is { } value && _page.Document.Resolve(value) is Excise.Objects.Primitives.PdfStream mask &&
            (mask.ResolveInt(_page.Document, "Width", 0) > width || mask.ResolveInt(_page.Document, "Height", 0) > height))
        {
            _canvas.DrawAsPicture(unitSquare, PaperPage.MaxDpi, () =>
            {
                draw();
                return true;
            });
            return;
        }

        draw();
    }

    /// <summary>
    /// A transparency group on paper: one opacity for all of it is written as such; a mask, a blend mode
    /// or knockout needs the finished page's pixels.
    /// </summary>
    private void DrawGroupOnPaper(
        Excise.Objects.Primitives.PdfStream form, Excise.Objects.Primitives.PdfDictionary? group,
        InvocationCompositing invocation, SKRect? bounds)
    {
        var isSeeThrough = invocation.FillAlpha < 1f;
        if (invocation.SoftMask != null || invocation.BlendMode != SKBlendMode.SrcOver ||
            IsKnockoutTransparencyGroup(group) || (isSeeThrough && _canvas.Page.CompositesInCmyk))
        {
            _canvas.NeedPicture(bounds);
            return;
        }

        if (!isSeeThrough)
        {
            RenderFormXObjectAsGroup(form);
            return;
        }

        using var opacity = new SKPaint
        {
            Color = SKColors.White.WithAlpha((byte)Math.Clamp(invocation.FillAlpha * 255, 0, 255)),
        };
        _canvas.SaveLayer(opacity);
        try
        {
            RenderFormXObjectAsGroup(form);
        }
        finally
        {
            _canvas.Restore();
        }
    }
}
