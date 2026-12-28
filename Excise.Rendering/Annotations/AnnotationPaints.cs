using System.Collections.Concurrent;
using Excise.Core;
using Excise.Core.Document;
using Excise.Core.Primitives;
using SkiaSharp;
using static Excise.Rendering.RenderContext;

namespace Excise.Rendering.Annotations;

/// <summary>The colours, widths and dashes an annotation states for itself (§12.5.2, §12.5.4).</summary>
internal static class AnnotationPaints
{
    private static readonly ConcurrentDictionary<string, SKPathEffect> DashEffects = new();

    /// <summary>
    /// Stroke paint shared by the geometry annotations, built from the
    /// annotation's own /C colour and /BS width.
    /// </summary>
    /// <remarks>
    /// Returns null when /C is absent. That is deliberate: with no colour the
    /// spec gives nothing to draw with, and picking one would be inventing
    /// content — the failure mode #878 exists to prevent. Viewers differ here
    /// and none of the corpus fixtures omit /C.
    /// </remarks>
    internal static SKPaint? StrokePaint(PdfAnnotation annot, bool antiAlias)
    {
        if (annot.Color is not { } color) return null;
        // A zero or missing /BS /W means "no border" for some subtypes, but for
        // Line/Polygon/Ink it is routinely absent and 1.0 is the spec default.
        var width = (float)(annot.BorderWidth ?? 1.0);
        if (width <= 0) width = 1.0f;

        var dash = BorderDash(annot);
        return new SKPaint
        {
            IsAntialias = antiAlias,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = width,
            // A dashed border wants BUTT ends: round caps bleed each dash into
            // the gap either side, which at a 3pt width closes a [6 3] pattern
            // into a solid line and undoes the thing being drawn.
            StrokeCap = dash != null ? SKStrokeCap.Butt : SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            Color = ToColor(color),
            PathEffect = dash,
        };
    }

    /// <summary>
    /// The <c>/BS</c> dash pattern (§12.5.4 Table 166), or null for a solid
    /// border. #1073: <c>/S /D</c> rendered solid — excise honoured <c>/W</c>
    /// and ignored <c>/S</c> and <c>/D</c> entirely, so a dashed callout box
    /// came out as a solid one.
    ///
    /// <para>The array is in POINTS, which is also this canvas's unit, so it
    /// needs no scaling — the canvas carries the dpi transform.</para>
    /// </summary>
    internal static SKPathEffect? BorderDash(PdfAnnotation annot)
    {
        if (!string.Equals(annot.BorderStyle, "D", StringComparison.Ordinal)) return null;

        var pattern = annot.BorderDashPattern;
        // §12.5.4: an omitted /D defaults to [3]. A single value means equal
        // dash and gap, which Skia needs spelled out as two.
        var dashes = pattern is { Count: > 0 }
            ? pattern.Select(d => (float)d).Where(d => d >= 0).ToArray()
            : new[] { 3f };
        if (dashes.Length == 0) return null;
        if (dashes.Length == 1) dashes = new[] { dashes[0], dashes[0] };
        // Skia requires an even count; drop a trailing odd entry rather than
        // throwing on a file that states one.
        if (dashes.Length % 2 != 0) dashes = dashes[..^1];
        if (dashes.Length == 0 || dashes.All(d => d <= 0)) return null;

        // CACHED, not created per call. Callers dispose the SKPaint, and
        // SKPaint.Dispose does NOT dispose its PathEffect — creating one per
        // annotation would leak a native object on every page render. Dash
        // patterns repeat heavily within a document, so the cache stays tiny.
        var key = string.Join(',', dashes);
        return DashEffects.GetOrAdd(key, _ => SKPathEffect.CreateDash(dashes, 0f));
    }

    /// <summary>
    /// A colour array (1, 3 or 4 components: gray, RGB or CMYK), or null when <paramref name="value"/>
    /// isn't an array of numbers. A malformed one means "no colour", the same as an absent one.
    /// </summary>
    internal static SKColor? ColorFromArray(PdfDocument document, PdfObject? value)
    {
        if (value == null || document.Resolve(value) is not PdfArray color)
            return null;
        try
        {
            return color.Count switch
            {
                1 => GrayToColor(color.GetNumber(0)),
                3 => RgbToColor(color.GetNumber(0), color.GetNumber(1), color.GetNumber(2)),
                4 => CmykToColor(
                    color.GetNumber(0), color.GetNumber(1),
                    color.GetNumber(2), color.GetNumber(3)),
                _ => null,
            };
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }

    internal static SKColor ToColor((double R, double G, double B) color) => RgbToColor(color.R, color.G, color.B);

    /// <summary>The rectangle in PDF space, Y up: its Top is the LOW edge.</summary>
    internal static SKRect ToRect(PdfRectangle rect) => new(
        (float)Math.Min(rect.Left, rect.Right), (float)Math.Min(rect.Bottom, rect.Top),
        (float)Math.Max(rect.Left, rect.Right), (float)Math.Max(rect.Bottom, rect.Top));

    /// <summary>Multiply RGB by <paramref name="factor"/> (&lt; 1 darkens): the note icon's outline derives from its fill, so a /C-coloured note still looks coherent.</summary>
    internal static SKColor Darken(SKColor color, float factor) => new(
        (byte)Math.Clamp(color.Red * factor, 0, 255),
        (byte)Math.Clamp(color.Green * factor, 0, 255),
        (byte)Math.Clamp(color.Blue * factor, 0, 255),
        color.Alpha);

    internal static SKColor WithAlpha(SKColor color, byte alpha) =>
        new(color.Red, color.Green, color.Blue, alpha);
}
