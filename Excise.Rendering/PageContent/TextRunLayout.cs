using Excise.Rendering.Fonts;
using SkiaSharp;

namespace Excise.Rendering.PageContent;

/// <summary>
/// Glyph placement of a simple-font text run: PDF /Widths and walked pens. Spacing comes from <see cref="TextRunSpacing"/>.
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
}
