using SkiaSharp;

namespace Excise.Rendering.Skia;

/// <summary>
/// How a line is drawn (ISO 32000-2 §8.4.3). Where a routine paints both ways, a null
/// <see cref="StrokeSettings"/> means a fill. <paramref name="Dash"/> stays its creator's to dispose.
/// </summary>
internal readonly record struct StrokeSettings(
    float Width, SKStrokeCap Cap, SKStrokeJoin Join, float MiterLimit, SKPathEffect? Dash)
{
    /// <summary>Takes the cap and join as the numbers of the J and j operators.</summary>
    public static StrokeSettings FromPdf(float width, int lineCap, int lineJoin, float miterLimit, SKPathEffect? dash)
        => new(
            width,
            lineCap switch
            {
                1 => SKStrokeCap.Round,
                2 => SKStrokeCap.Square,
                _ => SKStrokeCap.Butt
            },
            lineJoin switch
            {
                1 => SKStrokeJoin.Round,
                2 => SKStrokeJoin.Bevel,
                _ => SKStrokeJoin.Miter
            },
            miterLimit,
            dash);

    /// <summary>A paint with this geometry; the caller sets color, blend mode and antialiasing.</summary>
    public SKPaint CreatePaint() => new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeWidth = Width,
        StrokeCap = Cap,
        StrokeJoin = Join,
        StrokeMiter = MiterLimit,
        PathEffect = Dash
    };
}
