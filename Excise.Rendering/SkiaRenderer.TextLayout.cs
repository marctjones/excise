using Excise.Rendering.Fonts;
using SkiaSharp;

namespace Excise.Rendering;

internal partial class RenderContext
{
    // Immutable conversion between glyph and text-matrix frames; owns no native resources (#1963).
    internal readonly record struct SimpleTextLayoutFrame(float EffectiveSize, float SizeSign, float XYRatio);

    internal SKPoint[]? BuildSimpleGlyphPositions(byte[] sourceBytes, int glyphCount,
        ResolvedRenderFont currentFont, SimpleTextLayoutFrame frame)
        => TextRunLayout.BuildSimpleGlyphPositions(
            this, sourceBytes, glyphCount, currentFont,
            TextRunSpacing.Capture(this) with
            {
                EffectiveSize = frame.EffectiveSize,
                SizeSign = frame.SizeSign,
                XYRatio = frame.XYRatio,
            });

    // Called AFTER painting, as before: state reads and font/resource lifetimes are unchanged.
    internal void AdvanceSimpleTextMatrix(string text, byte[]? sourceBytes, ResolvedRenderFont currentFont,
        SKFont font, SKPaint measurePaint, SimpleTextLayoutFrame frame)
        => TextRunLayout.AdvanceSimpleTextMatrix(
            this, text, sourceBytes, currentFont, font, measurePaint, frame);
}
