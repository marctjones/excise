using Excise.Rendering.Fonts;
using SkiaSharp;

namespace Excise.Rendering;

/// <summary>
/// Glyph placement of a simple-font text run: PDF /Widths, walked pens, and
/// the post-paint advance. Spacing comes from <see cref="TextRunSpacing"/>.
/// </summary>
internal static class TextRunLayout
{
    internal static SKPoint[]? BuildSimpleGlyphPositions(
        RenderContext context,
        byte[] sourceBytes,
        int glyphCount,
        ResolvedRenderFont currentFont,
        TextRunSpacing spacing)
    {
        bool needsExplicitSpacing = currentFont.Widths != null;

        SKPoint[]? positions = null;
        if (needsExplicitSpacing)
        {
            positions = new SKPoint[glyphCount];
            float cursor = 0f;
            for (int i = 0; i < sourceBytes.Length; i++)
            {
                positions[i] = new SKPoint(cursor, 0);
                int idx = sourceBytes[i] - currentFont.FirstChar;
                float w = idx >= 0 && idx < currentFont.Widths!.Length
                    ? currentFont.Widths[idx]
                    : currentFont.MissingWidth;
                cursor += (w / 1000f) * spacing.EffectiveSize
                    + spacing.SpacingAdvance(sourceBytes[i]) * spacing.SizeSign;
            }
        }

        if (context.WalkedOffsets?.Length == glyphCount)
        {
            positions ??= new SKPoint[glyphCount];
            for (int i = 0; i < glyphCount; i++)
            {
                context.TryWalkedCursor(i, glyphCount, spacing.SizeSign, out var walkedCursor);
                positions[i] = new SKPoint(walkedCursor, 0);
            }
        }

        return positions;
    }

    internal static float PdfWidthThousandths(ResolvedRenderFont font, byte code)
    {
        int idx = code - font.FirstChar;
        return idx >= 0 && font.Widths != null && idx < font.Widths.Length
            ? font.Widths[idx]
            : font.MissingWidth;
    }

    internal static float AdvancePdfWidthCursor(
        float cursor, float widthThousandths, byte code, TextRunSpacing spacing) =>
        cursor + (widthThousandths / 1000f) * spacing.EffectiveSize
            + spacing.SpacingAdvance(code) * spacing.SizeSign;

    internal static void AdvanceSimpleTextMatrix(
        RenderContext context,
        string text,
        byte[]? sourceBytes,
        ResolvedRenderFont currentFont,
        SKFont font,
        SKPaint measurePaint,
        RenderContext.SimpleTextLayoutFrame frame)
    {
        var effectiveSize = frame.EffectiveSize;
        var sizeSign = frame.SizeSign;
        var xyRatio = frame.XYRatio;
        float widthInFontUnits;
        bool advanceFromPdfWidths =
            currentFont.Widths != null &&
            sourceBytes != null;

        if (advanceFromPdfWidths)
        {
            widthInFontUnits = context.SumPdfWidths(sourceBytes!) * effectiveSize;
        }
        else if (currentFont.ByteToGlyph != null && sourceBytes != null)
        {
            var gids = RenderContext.BuildGlyphIds(sourceBytes, currentFont.ByteToGlyph);
            widthInFontUnits = font.MeasureText(new ReadOnlySpan<ushort>(gids), measurePaint);
        }
        else
        {
            widthInFontUnits = font.MeasureText(text, measurePaint);
        }

        var width = widthInFontUnits * xyRatio * sizeSign;
        var charCount = sourceBytes?.Length ?? text.Length;
        var spaceCount = sourceBytes != null
            ? sourceBytes.Count(b => b == 0x20)
            : text.Count(c => c == ' ');

        var tmA = context.DrawingTextMatrixA;
        var tmB = context.DrawingTextMatrixB;
        var xScale = (float)Math.Sqrt(tmA * tmA + tmB * tmB);
        if (xScale < 1e-6f) xScale = 1f;
        width += charCount * context.DrawingCharSpacing * xScale;
        width += spaceCount * context.DrawingWordSpacing * xScale;
        width *= context.DrawingHorizontalScale / 100.0f;

        context.AdvanceTextMatrixX(width);
    }
}
