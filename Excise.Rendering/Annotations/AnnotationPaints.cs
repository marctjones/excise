using Excise.Core;
using Excise.Core.Document;
using Excise.Core.Primitives;
using SkiaSharp;
using static Excise.Rendering.RenderContext;

namespace Excise.Rendering.Annotations;

/// <summary>The colours and rectangles an annotation states for itself (§12.5.2).</summary>
internal static class AnnotationPaints
{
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

    /// <summary>Multiply RGB by <paramref name="factor"/> (&lt; 1 darkens): a popup's outline and text derive from its fill.</summary>
    internal static SKColor Darken(SKColor color, float factor) => new(
        (byte)Math.Clamp(color.Red * factor, 0, 255),
        (byte)Math.Clamp(color.Green * factor, 0, 255),
        (byte)Math.Clamp(color.Blue * factor, 0, 255),
        color.Alpha);
}
