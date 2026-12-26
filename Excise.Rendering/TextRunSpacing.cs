namespace Excise.Rendering;

/// <summary>
/// Spacing and render mode of one text run, read from walker state while
/// content is walked and from the drawing view of a synthesized appearance.
/// </summary>
internal readonly record struct TextRunSpacing(
    float FontSize,
    float SizeSign,
    float EffectiveSize,
    float YScale,
    float XYRatio,
    float CharSpacing,
    float WordSpacing,
    float HorizontalScale,
    int RenderMode,
    float YSign,
    float HorizontalScaleFactor)
{
    internal bool Fills => RenderContext.TextRenderModeFills(RenderMode);
    internal bool Strokes => RenderContext.TextRenderModeStrokes(RenderMode);
    internal bool Clips => RenderContext.TextRenderModeAddsClip(RenderMode);

    internal static TextRunSpacing Capture(RenderContext context)
    {
        var sizeSign = context.GetFontSizeSign();
        var effectiveSize = Math.Abs(context.GetEffectiveFontSize());
        var ySign = context.DrawingTextMatrixD >= 0 ? -1f : 1f;
        var horizontal = context.DrawingHorizontalScale;
        return new TextRunSpacing(
            context.DrawingFontSize,
            sizeSign,
            effectiveSize,
            context.ComputeTextMatrixYScale(),
            context.GetTextMatrixXYRatio(),
            context.DrawingCharSpacing,
            context.DrawingWordSpacing,
            horizontal,
            context.DrawingRenderMode,
            ySign,
            horizontal / 100.0f);
    }

    internal float SpacingAdvance(byte code) =>
        (CharSpacing + (code == 0x20 ? WordSpacing : 0f)) * YScale;
}
