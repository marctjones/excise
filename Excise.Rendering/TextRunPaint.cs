using Excise.Rendering.Fonts;
using SkiaSharp;

namespace Excise.Rendering;

/// <summary>
/// Paint of a laid-out text run: fill, stroke, clip and pattern. Layout and
/// spacing are owned by <see cref="TextRunLayout"/>, <see cref="CidRunLayout"/>
/// and <see cref="TextRunSpacing"/>. Simple-font glyph paint is
/// <see cref="SimpleTextRunPaint"/>; CID glyph paint is
/// <see cref="CidTextRunPaint"/>. This type sets the canvas, chooses the
/// run, and advances the pen.
/// </summary>
internal static class TextRunPaint
{
    internal static void PaintSimple(RenderContext ctx, string text, byte[]? sourceBytes = null)
    {
        if (!ctx.InTextBlock || ctx.DrawFont?.Typeface == null)
            return;
        var currentFont = ctx.DrawFont!;

        // GLYPH FRAME from here down: everything below draws inside the matrix
        // CreateTextRenderingMatrix builds, and that matrix already carries the
        // sign of a negative Tf size as a basis flip (#970).
        var run = TextRunSpacing.Capture(ctx);
        var fillText = run.Fills;
        var strokeText = run.Strokes;
        var fillWithPattern = fillText && ctx.DrawFillPatternName != null;
#pragma warning disable CA2000 // #2363: disposed at the end of the run
        SKPath? localFillPatternPath = fillWithPattern ? new SKPath() : null;
#pragma warning restore CA2000
        // #2229: a pattern stroke collects the glyph outlines and strokes them
        // through the pattern after the run, as a pattern fill does.
#pragma warning disable CA2000 // #2363: disposed at the end of the run
        SKPath? localStrokePatternPath = strokeText && ctx.DrawStrokePatternName != null ? new SKPath() : null;
#pragma warning restore CA2000

        using var font = RenderContext.CreateTextFont(currentFont.Typeface!, run.EffectiveSize);
        using var fillPaint = ctx.CreateTextPaint(SKPaintStyle.Fill, ctx.DrawFillColor, ctx.DrawFillAlpha);
        using var strokePaint = ctx.CreateTextPaint(SKPaintStyle.Stroke, ctx.DrawStrokeColor, ctx.DrawStrokeAlpha);
        using var measurePaint = new SKPaint { IsAntialias = ctx.DrawOptions.AntiAlias };
        using var strokeDash = ctx.DrawDashEffect();
        if (strokeDash != null)
            strokePaint.PathEffect = strokeDash;

        var (x, y) = ctx.PenOriginWithRise();
        float ySign = run.YSign;
        float th = run.HorizontalScaleFactor;
        // A clip-only Type 3 glyph pass (Tr 7, #514) executes the CharProc
        // for coverage only — nested text it shows must not mark the page.
        if (ctx.DrawTextMarksPage)
        {
            ctx.DrawCanvas.Save();
            var textMatrix = ctx.CreateTextRenderingMatrix(x, y, th, ySign);
            ctx.DrawCanvas.Concat(in textMatrix);
            SimpleTextRunPaint.Draw(ctx, text, sourceBytes, currentFont, font, fillPaint, strokePaint, measurePaint, run,
                localFillPatternPath, localStrokePatternPath, x, y, th, ySign);
            ctx.DrawCanvas.Restore();
            ctx.RenderTextPatternFill(localFillPatternPath, x, y, th, ySign);
            ctx.RenderTextPatternStroke(localStrokePatternPath, x, y, th, ySign);
        }

        localFillPatternPath?.Dispose();
        localStrokePatternPath?.Dispose();

        ctx.AdvanceSimpleTextMatrix(text, sourceBytes, currentFont, font, measurePaint,
            new RenderContext.SimpleTextLayoutFrame(run.EffectiveSize, run.SizeSign, run.XYRatio));
    }

    internal static void PaintCid(RenderContext ctx, byte[] bytes)
    {
        if (!ctx.InTextBlock || ctx.DrawFont?.Typeface == null || bytes.Length == 0)
            return;
        var currentFont = ctx.DrawFont!;

        var cids = RenderContext.DecodeCidRun(bytes, currentFont, out var decoded);
        if (cids.Length == 0)
            return;

        var run = TextRunSpacing.Capture(ctx);
        var isVertical = currentFont.CidIsVertical;
        using var font = RenderContext.CreateTextFont(currentFont.Typeface!, run.EffectiveSize);
        var placed = CidRunLayout.Place(ctx, cids, decoded, currentFont, font, run);
        var gids = placed.GlyphIds;
        var positions = placed.Positions;
        var fallbackGlyphScales = placed.FallbackScales;
        var cursor = placed.Cursor;

        var fillText = run.Fills;
        var strokeText = run.Strokes;
        var fillWithPattern = fillText && ctx.DrawFillPatternName != null;
#pragma warning disable CA2000 // #2363: disposed at the end of the run
        SKPath? localFillPatternPath = fillWithPattern ? new SKPath() : null;
#pragma warning restore CA2000
#pragma warning disable CA2000 // #2363: disposed at the end of the run
        SKPath? localStrokePatternPath = strokeText && ctx.DrawStrokePatternName != null ? new SKPath() : null;
#pragma warning restore CA2000

        using var fillPaint = ctx.CreateTextPaint(SKPaintStyle.Fill, ctx.DrawFillColor, ctx.DrawFillAlpha);
        using var strokePaint = ctx.CreateTextPaint(SKPaintStyle.Stroke, ctx.DrawStrokeColor, ctx.DrawStrokeAlpha);
        using var strokeDash = ctx.DrawDashEffect();
        if (strokeDash != null)
            strokePaint.PathEffect = strokeDash;

        float ySign = run.YSign;
        float drawHScale = isVertical ? 1f : run.HorizontalScaleFactor;
        var (x, y) = ctx.PenOriginWithRise();
        if (ctx.DrawTextMarksPage)
        {
            ctx.DrawCanvas.Save();
            var textMatrix = ctx.CreateTextRenderingMatrix(x, y, drawHScale, ySign);
            ctx.DrawCanvas.Concat(in textMatrix);
            CidTextRunPaint.Draw(ctx, currentFont, font, fillPaint, strokePaint, run, gids, positions, fallbackGlyphScales,
                localFillPatternPath, localStrokePatternPath, x, y, drawHScale, ySign);
            ctx.DrawCanvas.Restore();
            ctx.RenderTextPatternFill(localFillPatternPath, x, y, drawHScale, ySign);
            ctx.RenderTextPatternStroke(localStrokePatternPath, x, y, drawHScale, ySign);
        }

        localFillPatternPath?.Dispose();
        localStrokePatternPath?.Dispose();

        if (isVertical)
        {
            ctx.AdvanceTextMatrixY(-cursor * run.SizeSign);
        }
        else
        {
            var width = cursor * run.XYRatio * run.SizeSign;
            width *= run.HorizontalScale;
            ctx.AdvanceTextMatrixX(width);
        }
    }
}
