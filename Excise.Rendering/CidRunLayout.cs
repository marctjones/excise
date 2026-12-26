using Excise.Core.Fonts;
using Excise.Rendering.Fonts;
using SkiaSharp;

namespace Excise.Rendering;

/// <summary>
/// CID glyph ids, positions and substitute scales for one Type 0 show.
/// </summary>
internal static class CidRunLayout
{
    internal readonly record struct CidRun(
        ushort[] GlyphIds,
        SKPoint[] Positions,
        float[]? FallbackScales,
        float Cursor,
        bool Vertical);

    internal static CidRun Place(
        RenderContext context,
        int[] cids,
        IReadOnlyList<(int Code, int Cid, int ByteLength)>? decoded,
        ResolvedRenderFont currentFont,
        SKFont font,
        TextRunSpacing spacing)
    {
        var count = cids.Length;
        var isVertical = currentFont.CidIsVertical;
        var absFontSize = Math.Abs(spacing.FontSize);
        var spacingScale = absFontSize != 0f ? spacing.EffectiveSize / absFontSize : 1f;
        var gids = new ushort[count];
        var positions = new SKPoint[count];
        float[]? fallbackGlyphScales = !currentFont.HasEmbeddedProgram
            ? new float[count]
            : null;
        var cursor = 0f;
        for (int i = 0; i < count; i++)
        {
            var cid = cids[i];
            var gid = RenderContext.ResolveCidGlyphId(
                cid, decoded != null ? decoded[i].Code : cid, currentFont, font);
            gids[i] = gid;

            var pdfGlyphWidth = context.GetCidWidthThousandths(cid) * spacing.EffectiveSize / 1000f;
            if (isVertical)
            {
                var vm = context.GetCidVerticalMetrics(cid);
                var vxScaled = (float)(vm.Vx * spacing.EffectiveSize / 1000.0);
                var vyScaled = (float)(vm.Vy * spacing.EffectiveSize / 1000.0);
                positions[i] = new SKPoint(-vxScaled, cursor + vyScaled);

                var ty = (float)(vm.W1Y * spacing.EffectiveSize / 1000.0);
                var glyphSpacing = spacing.CharSpacing;
                if (decoded![i].ByteLength == 1 && decoded[i].Code == 32)
                    glyphSpacing += spacing.WordSpacing;
                cursor += -(ty + glyphSpacing * spacingScale * spacing.SizeSign);
            }
            else
            {
                if (context.TryWalkedCursor(i, count, spacing.SizeSign, out var walkedCursor))
                    cursor = walkedCursor;
                positions[i] = new SKPoint(cursor, 0);
            }

            if (fallbackGlyphScales != null)
            {
                using var glyphPath = font.GetGlyphPath(gid);
                var boundsWidth = glyphPath != null && !glyphPath.IsEmpty
                    ? glyphPath.Bounds.Width
                    : 0f;
                fallbackGlyphScales[i] = pdfGlyphWidth > 0f && boundsWidth > 0f
                    ? Math.Min(1f, pdfGlyphWidth / boundsWidth)
                    : 1f;
            }

            if (!isVertical)
            {
                var glyphSpacing = spacing.CharSpacing;
                if (decoded != null && decoded[i].ByteLength == 1 && decoded[i].Code == 32)
                    glyphSpacing += spacing.WordSpacing;
                cursor += pdfGlyphWidth + glyphSpacing * spacingScale * spacing.SizeSign;
            }
        }

        return new CidRun(gids, positions, fallbackGlyphScales, cursor, isVertical);
    }
}
