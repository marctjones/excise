using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Formats.Shared;

namespace Excise.Formats.Xps;

/// <summary>An XPS gradient as a PDF axial or radial shading (ISO 32000-2, 8.7.4.5.3 and 8.7.4.5.4).</summary>
internal static class XpsShading
{
    /// <summary>The most repeats of a gradient written; more are too fine to see.</summary>
    private const int MaxRepeats = 2000;

    /// <param name="brush">The gradient.</param>
    /// <param name="area">What it has to cover, in the coordinates of the shape.</param>
    /// <param name="opacity">Shade the opacity, as gray, instead of the colour.</param>
    /// <returns>The shading, and the transform from its space to the shape's.</returns>
    public static (PdfDictionary Shading, ContentTransform Transform) Build(XpsGradientBrush brush, PageBounds area, bool opacity)
    {
        var transform = brush.Transform;
        if (brush.IsRadial)
        {
            // The ellipse as a circle, squeezed around its centre.
            var squeeze = brush.RadiusY / brush.RadiusX;
            transform = new ContentTransform(1, 0, 0, squeeze, 0, brush.End.Y - brush.End.Y * squeeze).Multiply(transform);
        }
        var shape = transform.TryInvert(out var inverse) ? area.Through(inverse) : PageBounds.Empty;
        var (first, last) = brush.Spread == XpsSpread.Pad || shape.IsEmpty ? (0, 1) : Periods(brush, shape);

        var shading = new PdfDictionary();
        shading.SetInt("ShadingType", brush.IsRadial ? 3 : 2);
        shading.SetName("ColorSpace", opacity ? "DeviceGray" : "DeviceRGB");
        shading["Coords"] = Coordinates(brush, first, last);
        shading["Extend"] = new PdfArray(PdfBoolean.True, PdfBoolean.True);
        var period = Stitched(brush.Stops, opacity);
        shading["Function"] = first == 0 && last == 1 ? period : Repeated(period, first, last, brush.Spread == XpsSpread.Reflect);
        return (shading, transform);
    }

    /// <summary>The origin of a radial gradient, in the space where its ellipse is a circle.</summary>
    private static (double X, double Y) Origin(XpsGradientBrush brush) =>
        (brush.Start.X, brush.End.Y + (brush.Start.Y - brush.End.Y) * brush.RadiusX / brush.RadiusY);

    private static PdfArray Coordinates(XpsGradientBrush brush, int first, int last)
    {
        if (brush.IsRadial)
        {
            var (ox, oy) = Origin(brush);
            return Numbers(ox, oy, 0, ox + (brush.End.X - ox) * last, oy + (brush.End.Y - oy) * last, brush.RadiusX * last);
        }
        double dx = brush.End.X - brush.Start.X, dy = brush.End.Y - brush.Start.Y;
        return Numbers(brush.Start.X + dx * first, brush.Start.Y + dy * first, brush.Start.X + dx * last, brush.Start.Y + dy * last);
    }

    /// <summary>The whole repeats, counted from the gradient itself at 0 to 1, that cover the shape.</summary>
    private static (int First, int Last) Periods(XpsGradientBrush brush, PageBounds shape)
    {
        double least = 0, most = 1;
        if (brush.IsRadial)
        {
            var (ox, oy) = Origin(brush);
            var shift = Math.Sqrt(Math.Pow(brush.End.X - ox, 2) + Math.Pow(brush.End.Y - oy, 2));
            var farthest = shape.Corners.Max(c => Math.Sqrt(Math.Pow(c.X - ox, 2) + Math.Pow(c.Y - oy, 2)));
            // Each ring reaches at least this much farther than the one before; with the origin outside, some never do.
            var growth = Math.Max(brush.RadiusX - shift, brush.RadiusX / 100);
            most = Math.Max(1, farthest / growth);
        }
        else
        {
            double dx = brush.End.X - brush.Start.X, dy = brush.End.Y - brush.Start.Y;
            foreach (var (x, y) in shape.Corners)
            {
                var t = ((x - brush.Start.X) * dx + (y - brush.Start.Y) * dy) / (dx * dx + dy * dy);
                (least, most) = (Math.Min(least, t), Math.Max(most, t));
            }
        }
        return ((int)Math.Floor(Math.Max(least, -MaxRepeats / 2)), (int)Math.Ceiling(Math.Min(most, MaxRepeats / 2)));
    }

    private static PdfDictionary Stitched(IReadOnlyList<(double Offset, XpsColor Color)> stops, bool opacity)
    {
        PdfArray Color(XpsColor c) => opacity ? Numbers(c.Alpha) : Numbers(c.R, c.G, c.B);
        var functions = new List<PdfDictionary>();
        var bounds = new List<double>();
        for (var i = 1; i < stops.Count; i++)
        {
            // Two stops in one place are a sharp edge between their neighbours.
            if (stops[i].Offset <= stops[i - 1].Offset)
                continue;
            var part = new PdfDictionary();
            part.SetInt("FunctionType", 2);
            part["Domain"] = Numbers(0, 1);
            part["C0"] = Color(stops[i - 1].Color);
            part["C1"] = Color(stops[i].Color);
            part.SetInt("N", 1);
            if (functions.Count > 0)
                bounds.Add(stops[i - 1].Offset);
            functions.Add(part);
        }
        return functions.Count == 1 ? functions[0] : Stitch(functions, bounds, _ => false);
    }

    private static PdfDictionary Repeated(PdfDictionary period, int first, int last, bool reflects)
    {
        var count = last - first;
        return Stitch(Enumerable.Repeat(period, count).ToList(),
            Enumerable.Range(1, count - 1).Select(i => (double)i / count),
            i => reflects && (first + i) % 2 != 0);
    }

    private static PdfDictionary Stitch(IReadOnlyList<PdfDictionary> functions, IEnumerable<double> bounds, Func<int, bool> runsBack)
    {
        var stitched = new PdfDictionary();
        stitched.SetInt("FunctionType", 3);
        stitched["Domain"] = Numbers(0, 1);
        stitched["Functions"] = new PdfArray(functions);
        stitched["Bounds"] = Numbers([.. bounds]);
        stitched["Encode"] = Numbers([.. Enumerable.Range(0, functions.Count).SelectMany(i => runsBack(i) ? new double[] { 1, 0 } : [0, 1])]);
        return stitched;
    }

    private static PdfArray Numbers(params double[] numbers) => new(numbers.Select(n => new PdfReal(Math.Round(n, 6))));
}
