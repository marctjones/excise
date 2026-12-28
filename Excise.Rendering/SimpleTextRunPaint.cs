using Excise.Rendering.Fonts;
using Excise.Rendering.Paper;
using SkiaSharp;

namespace Excise.Rendering;

/// <summary>
/// Paint of one simple-font text run: PDF-/Widths glyphs, glyph-id blobs,
/// and the Unicode fallback. Setup of the canvas and the pen advance stay
/// on <see cref="TextRunPaint"/>.
/// </summary>
internal static class SimpleTextRunPaint
{
    internal static void Draw(
        RenderContext ctx,
        string text,
        byte[]? sourceBytes,
        ResolvedRenderFont currentFont,
        SKFont font,
        SKPaint fillPaint,
        SKPaint strokePaint,
        SKPaint measurePaint,
        TextRunSpacing run,
        SKPath? localFillPatternPath,
        SKPath? localStrokePatternPath,
        float x,
        float y,
        float th,
        float ySign)
    {
        bool drawWithPdfWidths =
            !currentFont.HasEmbeddedProgram &&
            currentFont.Widths != null &&
            sourceBytes != null &&
            text.Length == sourceBytes.Length;
        // Embedded and looked up by Unicode, with /Widths: glyph ids to place at /Widths (#2195).
        var unicodeGidsAtPdfWidths = drawWithPdfWidths || currentFont.ByteToGlyph != null
            ? null
            : RenderContext.TryGetGlyphIdsForPdfWidths(text, sourceBytes, currentFont, font);
        // A font with no /Widths drew the string at its own advances. When the walker laid
        // it out glyph for glyph, draw the glyphs at the walker's pens instead (#2386).
        if (!drawWithPdfWidths && unicodeGidsAtPdfWidths == null && currentFont.ByteToGlyph == null
            && sourceBytes != null && ctx.WalkedOffsets?.Length == text.Length
            && text.Length == sourceBytes.Length)
        {
            unicodeGidsAtPdfWidths = font.GetGlyphs(text);
        }

        if (drawWithPdfWidths)
            PaintPdfWidths(ctx, text, sourceBytes!, currentFont, font, fillPaint, strokePaint, measurePaint, run,
                localFillPatternPath, localStrokePatternPath, x, y, th, ySign);
        else if ((currentFont.ByteToGlyph != null && sourceBytes != null) || unicodeGidsAtPdfWidths != null)
            PaintGlyphIds(ctx, sourceBytes, currentFont, font, fillPaint, strokePaint, measurePaint, run,
                unicodeGidsAtPdfWidths, localFillPatternPath, localStrokePatternPath, x, y, th, ySign);
        else
            PaintUnicode(ctx, text, font, fillPaint, strokePaint, run, localFillPatternPath, localStrokePatternPath, x, y, th, ySign);
    }

    private static void PaintPdfWidths(
        RenderContext ctx, string text, byte[] sourceBytes, ResolvedRenderFont currentFont,
        SKFont font, SKPaint fillPaint, SKPaint strokePaint, SKPaint measurePaint, TextRunSpacing run,
        SKPath? localFillPatternPath, SKPath? localStrokePatternPath,
        float x, float y, float th, float ySign)
    {
        // Walk the bytes in lock-step with the decoded characters,
        // drawing each glyph at the cumulative PDF-/Widths position
        // *plus* the character/word spacing the PDF asked for.
        float cursor = 0f;
        var sizeSign = run.SizeSign;
        var effectiveSize = run.EffectiveSize;
        var fillText = run.Fills;
        var strokeText = run.Strokes;
        var clipText = run.Clips;
        var fillWithPattern = fillText && ctx.DrawFillPatternName != null;
#pragma warning disable CA2000 // #2363: disposed at the end of the run
        SKPath? localClipPath = clipText ? new SKPath() : null;
#pragma warning restore CA2000
        for (int i = 0; i < sourceBytes.Length; i++)
        {
            if (ctx.TryWalkedCursor(i, sourceBytes.Length, sizeSign, out var walkedCursor))
                cursor = walkedCursor;
            var glyphText = text[i].ToString();
            var glyphIndex = i;
            float w = TextRunLayout.PdfWidthThousandths(currentFont, sourceBytes[i]);
            // #2208: a code that names no glyph decodes to a control
            // character or U+FFFD. It is .notdef, and the substitute's
            // .notdef (a box in macOS Times) is not the PDF's: mutool,
            // Ghostscript and pdftocairo draw nothing. Advance only.
            if (RenderContext.IsNotdefText(text[i]))
            {
                cursor = TextRunLayout.AdvancePdfWidthCursor(cursor, w, sourceBytes[i], run);
                continue;
            }
            var pdfGlyphWidth = Math.Max(0f, (w / 1000f) * effectiveSize);
            var naturalAdvanceWidth = font.MeasureText(glyphText, measurePaint);
            var glyphOutlineForWidth = ctx.GetCachedGlyphOutline(font, currentFont.Typeface!, glyphText);
            // #2196: never the WIDER of the two.
            var naturalGlyphWidth = glyphOutlineForWidth is { IsEmpty: false } outline
                ? Math.Min(outline.TightBounds.Width, naturalAdvanceWidth > 0f ? naturalAdvanceWidth : float.MaxValue)
                : naturalAdvanceWidth;
            var fallbackGlyphScale = RenderContext.SubstituteGlyphScale(
                pdfGlyphWidth, naturalAdvanceWidth, naturalGlyphWidth, currentFont.FitGlyphsToWidths);

            PlacedGlyph[] OneGlyph() => [new PlacedGlyph(
                font.GetGlyphs(glyphText)[0], new SKPoint(cursor, 0), fallbackGlyphScale,
                ctx.ShownGlyphText?.Count == sourceBytes.Length ? ctx.ShownGlyphText[glyphIndex] : glyphText)];

            PaintPdfWidthGlyph(ctx, font, currentFont, glyphText, cursor, fallbackGlyphScale,
                fillText, strokeText, fillWithPattern, fillPaint, strokePaint,
                localFillPatternPath, localStrokePatternPath, localClipPath, OneGlyph);

            cursor = TextRunLayout.AdvancePdfWidthCursor(cursor, w, sourceBytes[i], run);
        }
        ctx.AddPendingTextClipPath(localClipPath, x, y, th, ySign);
        localClipPath?.Dispose();
    }

    private static void PaintPdfWidthGlyph(
        RenderContext ctx, SKFont font, ResolvedRenderFont currentFont, string glyphText,
        float cursor, float fallbackGlyphScale, bool fillText, bool strokeText, bool fillWithPattern,
        SKPaint fillPaint, SKPaint strokePaint, SKPath? localFillPatternPath, SKPath? localStrokePatternPath,
        SKPath? localClipPath, Func<PlacedGlyph[]> oneGlyph)
    {
        if (fillText)
        {
            if (fillWithPattern)
            {
                var glyphPath = ctx.GetCachedGlyphOutline(font, currentFont.Typeface!, glyphText);
                RenderContext.AddScaledGlyphPath(localFillPatternPath, glyphPath, cursor, fallbackGlyphScale);
            }
            else
            {
                using var fillGlyphPath = ctx.BuildScaledGlyphPath(font, currentFont.Typeface!, glyphText, cursor, fallbackGlyphScale);
                ctx.FillTextUsingGlyphPath(
                    fillGlyphPath, fillPaint,
                    () => ctx.DrawFallbackGlyph(glyphText, cursor, fallbackGlyphScale, font, fillPaint),
                    font, oneGlyph);
            }
        }
        if (strokeText && localStrokePatternPath != null)
            RenderContext.AddScaledGlyphPath(localStrokePatternPath, ctx.GetCachedGlyphOutline(font, currentFont.Typeface!, glyphText), cursor, fallbackGlyphScale);
        else if (strokeText && ctx.DrawCanvas.IsCollecting)
            ctx.StrokeGlyphsOnPaper(oneGlyph(), font, strokePaint);
        else if (strokeText)
        {
            using var strokeGlyphPath = ctx.BuildScaledGlyphPath(font, currentFont.Typeface!, glyphText, cursor, fallbackGlyphScale);
            ctx.StrokeTextUsingGlyphPath(
                strokeGlyphPath, strokePaint,
                () => ctx.DrawFallbackGlyph(glyphText, cursor, fallbackGlyphScale, font, strokePaint));
        }
        if (localClipPath != null)
        {
            var glyphPath = ctx.GetCachedGlyphOutline(font, currentFont.Typeface!, glyphText);
            if (glyphPath != null && !glyphPath.IsEmpty)
            {
                using var transformedGlyphPath = new SKPath();
                var glyphMatrix = new SKMatrix(
                    fallbackGlyphScale, 0, cursor,
                    0, 1, 0,
                    0, 0, 1);
                glyphPath.Transform(glyphMatrix, transformedGlyphPath);
                localClipPath.AddPath(transformedGlyphPath, SKPathAddMode.Append);
            }
        }
    }

    private static void PaintGlyphIds(
        RenderContext ctx, byte[]? sourceBytes, ResolvedRenderFont currentFont,
        SKFont font, SKPaint fillPaint, SKPaint strokePaint, SKPaint measurePaint, TextRunSpacing run,
        ushort[]? unicodeGidsAtPdfWidths, SKPath? localFillPatternPath, SKPath? localStrokePatternPath,
        float x, float y, float th, float ySign)
    {
        var gids = currentFont.ByteToGlyph != null && sourceBytes != null
            ? RenderContext.BuildGlyphIds(sourceBytes, currentFont.ByteToGlyph)
            : unicodeGidsAtPdfWidths!;
        var fillText = run.Fills;
        var strokeText = run.Strokes;
        var clipText = run.Clips;
        var fillWithPattern = fillText && ctx.DrawFillPatternName != null;

        var positions = ctx.BuildSimpleGlyphPositions(sourceBytes!, gids.Length, currentFont,
            new RenderContext.SimpleTextLayoutFrame(run.EffectiveSize, run.SizeSign, run.XYRatio));
        using var blob = positions != null
            ? RenderContext.BuildPositionedGlyphBlob(gids, positions, font)
            : RenderContext.BuildGlyphBlob(gids, font);
        if (blob != null)
        {
            if (fillText && fillWithPattern)
            {
                using var localPath = positions != null
                    ? ctx.BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font)
                    : ctx.BuildGlyphIdTextPath(gids, currentFont.Typeface!, font, measurePaint);
                if (localPath != null && !localPath.IsEmpty)
                    localFillPatternPath!.AddPath(localPath, SKPathAddMode.Append);
            }
            else if (fillText)
            {
                using var fillGlyphPath = positions != null
                    ? ctx.BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font)
                    : ctx.BuildGlyphIdTextPath(gids, currentFont.Typeface!, font, measurePaint);
                var blobToFill = blob;
                ctx.FillTextUsingGlyphPath(
                    fillGlyphPath, fillPaint,
                    () => ctx.DrawCanvas.DrawText(blobToFill, 0, 0, fillPaint),
                    font, () => ctx.Placed(gids, positions, null, font));
            }
            if (strokeText && localStrokePatternPath != null)
            {
                using var localPath = positions != null
                    ? ctx.BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font)
                    : ctx.BuildGlyphIdTextPath(gids, currentFont.Typeface!, font, measurePaint);
                if (localPath != null && !localPath.IsEmpty)
                    localStrokePatternPath.AddPath(localPath, SKPathAddMode.Append);
            }
            else if (strokeText && ctx.DrawCanvas.IsCollecting)
                ctx.StrokeGlyphsOnPaper(ctx.Placed(gids, positions, null, font), font, strokePaint);
            else if (strokeText)
            {
                using var strokeGlyphPath = positions != null
                    ? ctx.BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font)
                    : ctx.BuildGlyphIdTextPath(gids, currentFont.Typeface!, font, measurePaint);
                ctx.StrokeTextUsingGlyphPath(
                    strokeGlyphPath, strokePaint, () => ctx.DrawCanvas.DrawText(blob, 0, 0, strokePaint));
            }
        }

        if (clipText)
        {
            using var localClipPath = positions != null
                ? ctx.BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font)
                : ctx.BuildGlyphIdTextPath(gids, currentFont.Typeface!, font, measurePaint);
            ctx.AddPendingTextClipPath(localClipPath, x, y, th, ySign);
        }
    }

    private static void PaintUnicode(
        RenderContext ctx, string text, SKFont font, SKPaint fillPaint, SKPaint strokePaint, TextRunSpacing run,
        SKPath? localFillPatternPath, SKPath? localStrokePatternPath,
        float x, float y, float th, float ySign)
    {
        var currentFont = ctx.DrawFont!;
        var fillText = run.Fills;
        var strokeText = run.Strokes;
        var clipText = run.Clips;
        var fillWithPattern = fillText && ctx.DrawFillPatternName != null;
        if (fillText && fillWithPattern)
        {
            var localPath = ctx.GetCachedGlyphOutline(font, currentFont.Typeface!, text);
            if (localPath != null && !localPath.IsEmpty)
                localFillPatternPath!.AddPath(localPath, SKPathAddMode.Append);
        }
        else if (fillText)
        {
            var fillGlyphPath = ctx.GetCachedGlyphOutline(font, currentFont.Typeface!, text);
            ctx.FillTextUsingGlyphPath(
                fillGlyphPath, fillPaint,
                () => ctx.DrawCanvas.DrawText(text, 0, 0, font, fillPaint),
                font, () => PageCanvas.Place(text, font));
        }
        if (strokeText && localStrokePatternPath != null)
        {
            var localPath = ctx.GetCachedGlyphOutline(font, currentFont.Typeface!, text);
            if (localPath != null && !localPath.IsEmpty)
                localStrokePatternPath.AddPath(localPath, SKPathAddMode.Append);
        }
        else if (strokeText && ctx.DrawCanvas.IsCollecting)
            ctx.StrokeGlyphsOnPaper(PageCanvas.Place(text, font), font, strokePaint);
        else if (strokeText)
            ctx.StrokeTextUsingGlyphPath(
                ctx.GetCachedGlyphOutline(font, currentFont.Typeface!, text), strokePaint,
                () => ctx.DrawCanvas.DrawText(text, 0, 0, font, strokePaint));
        if (clipText)
        {
            var localClipPath = ctx.GetCachedGlyphOutline(font, currentFont.Typeface!, text);
            ctx.AddPendingTextClipPath(localClipPath, x, y, th, ySign);
        }
    }
}
