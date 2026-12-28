using Excise.Rendering.Fonts;
using SkiaSharp;

namespace Excise.Rendering;

/// <summary>
/// Paint of one CID text run after <see cref="CidRunLayout"/> has placed the
/// glyphs. Setup of the canvas and the pen advance stay on
/// <see cref="TextRunPaint"/>.
/// </summary>
internal static class CidTextRunPaint
{
    internal static void Draw(
        RenderContext ctx,
        ResolvedRenderFont currentFont,
        SKFont font,
        SKPaint fillPaint,
        SKPaint strokePaint,
        TextRunSpacing run,
        ushort[] gids,
        SKPoint[] positions,
        float[]? fallbackGlyphScales,
        SKPath? localFillPatternPath,
        SKPath? localStrokePatternPath,
        float x,
        float y,
        float drawHScale,
        float ySign)
    {
        var fillText = run.Fills;
        var strokeText = run.Strokes;
        var clipText = run.Clips;
        var fillWithPattern = fillText && ctx.DrawFillPatternName != null;

        if (fallbackGlyphScales != null)
            PaintScaled(ctx, currentFont, font, fillPaint, strokePaint, gids, positions, fallbackGlyphScales,
                fillText, strokeText, fillWithPattern, localFillPatternPath, localStrokePatternPath);
        else
            PaintBlob(ctx, currentFont, font, fillPaint, strokePaint, gids, positions,
                fillText, strokeText, fillWithPattern, localFillPatternPath, localStrokePatternPath);

        if (clipText)
        {
            using var localClipPath = fallbackGlyphScales != null
                ? ctx.BuildGlyphIdTextPath(gids, positions, fallbackGlyphScales, currentFont.Typeface!, font)
                : ctx.BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font);
            ctx.AddPendingTextClipPath(localClipPath, x, y, drawHScale, ySign);
        }
    }

    private static void PaintScaled(
        RenderContext ctx, ResolvedRenderFont currentFont, SKFont font, SKPaint fillPaint, SKPaint strokePaint,
        ushort[] gids, SKPoint[] positions, float[] fallbackGlyphScales,
        bool fillText, bool strokeText, bool fillWithPattern,
        SKPath? localFillPatternPath, SKPath? localStrokePatternPath)
    {
        if (fillText && fillWithPattern)
        {
            using var localPath = ctx.BuildGlyphIdTextPath(gids, positions, fallbackGlyphScales, currentFont.Typeface!, font);
            if (localPath != null && !localPath.IsEmpty)
                localFillPatternPath!.AddPath(localPath, SKPathAddMode.Append);
        }
        else if (fillText)
        {
            using var fillGlyphPath = ctx.BuildGlyphIdTextPath(gids, positions, fallbackGlyphScales, currentFont.Typeface!, font);
            ctx.FillTextUsingGlyphPath(
                fillGlyphPath, fillPaint,
                () => ctx.DrawPositionedGlyphIds(gids, positions, fallbackGlyphScales, font, fillPaint),
                font, () => ctx.Placed(gids, positions, fallbackGlyphScales, font));
        }
        if (strokeText && localStrokePatternPath != null)
        {
            using var localPath = ctx.BuildGlyphIdTextPath(gids, positions, fallbackGlyphScales, currentFont.Typeface!, font);
            if (localPath != null && !localPath.IsEmpty)
                localStrokePatternPath.AddPath(localPath, SKPathAddMode.Append);
        }
        else if (strokeText && ctx.DrawCanvas.IsCollecting)
            ctx.StrokeGlyphsOnPaper(ctx.Placed(gids, positions, fallbackGlyphScales, font), font, strokePaint);
        else if (strokeText)
        {
            using var strokeGlyphPath = ctx.BuildGlyphIdTextPath(gids, positions, fallbackGlyphScales, currentFont.Typeface!, font);
            ctx.StrokeTextUsingGlyphPath(
                strokeGlyphPath, strokePaint,
                () => ctx.DrawPositionedGlyphIds(gids, positions, fallbackGlyphScales, font, strokePaint));
        }
    }

    private static void PaintBlob(
        RenderContext ctx, ResolvedRenderFont currentFont, SKFont font, SKPaint fillPaint, SKPaint strokePaint,
        ushort[] gids, SKPoint[] positions,
        bool fillText, bool strokeText, bool fillWithPattern,
        SKPath? localFillPatternPath, SKPath? localStrokePatternPath)
    {
        using var blob = RenderContext.BuildPositionedGlyphBlob(gids, positions, font);
        if (blob == null) return;
        if (fillText && fillWithPattern)
        {
            using var localPath = ctx.BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font);
            if (localPath != null && !localPath.IsEmpty)
                localFillPatternPath!.AddPath(localPath, SKPathAddMode.Append);
        }
        else if (fillText)
        {
            using var fillGlyphPath = ctx.BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font);
            var blobToFill = blob;
            ctx.FillTextUsingGlyphPath(
                fillGlyphPath, fillPaint,
                () => ctx.DrawCanvas.DrawText(blobToFill, 0, 0, fillPaint),
                font, () => ctx.Placed(gids, positions, null, font));
        }
        if (strokeText && localStrokePatternPath != null)
        {
            using var localPath = ctx.BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font);
            if (localPath != null && !localPath.IsEmpty)
                localStrokePatternPath.AddPath(localPath, SKPathAddMode.Append);
        }
        else if (strokeText && ctx.DrawCanvas.IsCollecting)
            ctx.StrokeGlyphsOnPaper(ctx.Placed(gids, positions, null, font), font, strokePaint);
        else if (strokeText)
        {
            using var strokeGlyphPath = ctx.BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font);
            ctx.StrokeTextUsingGlyphPath(
                strokeGlyphPath, strokePaint, () => ctx.DrawCanvas.DrawText(blob, 0, 0, strokePaint));
        }
    }
}
