using Excise.Core.Content;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Redaction.Recovery;

namespace Excise.Core.HiddenContent;

/// <summary>
/// A path in page space that can say whether a point is inside it: filled (either winding rule) or stroked.
/// Curves are followed with short lines.
/// </summary>
internal sealed class PagePath
{
    private const int CurveSteps = 8;

    // One closed ring per subpath, as x, y pairs. Null when the path is one upright rectangle, the usual case,
    // which Bounds describes exactly.
    private readonly List<double[]>? _rings;
    private readonly bool _evenOdd;
    private readonly double _halfWidth; // of a stroke; 0 for a fill

    private PagePath(PdfRectangle bounds, List<double[]>? rings, bool evenOdd, double halfWidth)
    {
        Bounds = bounds;
        _rings = rings;
        _evenOdd = evenOdd;
        _halfWidth = halfWidth;
    }

    public PdfRectangle Bounds { get; }

    /// <summary>Points; 0 for a fill.</summary>
    public double StrokeWidth => 2 * _halfWidth;

    /// <summary>The path is exactly its bounds.</summary>
    public bool IsRectangle => _rings == null;

    public static PagePath Rectangle(PdfRectangle bounds) => new(bounds.Normalize(), null, false, 0);

    /// <summary>The unit square through <paramref name="ctm"/>, where §8.9.5 puts an image.</summary>
    public static PagePath Quad(PdfRectangle box, ContentTransform ctm) =>
        Create([PathVerb.MoveTo, PathVerb.LineTo, PathVerb.LineTo, PathVerb.LineTo, PathVerb.Close],
            [box.Left, box.Bottom, box.Right, box.Bottom, box.Right, box.Top, box.Left, box.Top], ctm, false)!;

    /// <param name="strokeWidth">In user space; null for a fill or a clip.</param>
    /// <returns>Null when the path has no points.</returns>
    public static PagePath? Create(
        IReadOnlyList<PathVerb> verbs, IReadOnlyList<double> points, ContentTransform ctm, bool evenOdd, double? strokeWidth = null)
    {
        var rings = new List<double[]>();
        var ring = new List<double>();
        double left = double.MaxValue, bottom = double.MaxValue, right = double.MinValue, top = double.MinValue;
        var p = 0;

        void Add(double x, double y)
        {
            var (px, py) = ctm.TransformPoint(x, y);
            ring.Add(px);
            ring.Add(py);
            left = Math.Min(left, px);
            right = Math.Max(right, px);
            bottom = Math.Min(bottom, py);
            top = Math.Max(top, py);
        }

        void End()
        {
            if (ring.Count >= 4)
                rings.Add([.. ring]);
            ring.Clear();
        }

        double x0 = 0, y0 = 0, startX = 0, startY = 0;
        foreach (var verb in verbs)
        {
            switch (verb)
            {
                case PathVerb.MoveTo:
                    End();
                    (x0, y0) = (startX, startY) = (points[p], points[p + 1]);
                    Add(x0, y0);
                    p += 2;
                    break;

                case PathVerb.LineTo:
                    if (ring.Count == 0) Add(x0, y0);
                    (x0, y0) = (points[p], points[p + 1]);
                    Add(x0, y0);
                    p += 2;
                    break;

                case PathVerb.CurveTo:
                    if (ring.Count == 0) Add(x0, y0);
                    for (var i = 1; i <= CurveSteps; i++)
                    {
                        double t = (double)i / CurveSteps, u = 1 - t;
                        double a = u * u * u, b = 3 * u * u * t, c = 3 * u * t * t, d = t * t * t;
                        Add(a * x0 + b * points[p] + c * points[p + 2] + d * points[p + 4],
                            a * y0 + b * points[p + 1] + c * points[p + 3] + d * points[p + 5]);
                    }
                    (x0, y0) = (points[p + 4], points[p + 5]);
                    p += 6;
                    break;

                case PathVerb.Close:
                    if (strokeWidth != null && ring.Count > 0)
                        Add(startX, startY);
                    End();
                    (x0, y0) = (startX, startY);
                    break;
            }
        }
        End();
        if (rings.Count == 0)
            return null;

        var bounds = new PdfRectangle(left, bottom, right, top);
        if (strokeWidth is { } width)
        {
            // The width is a user-space length; the scale is exact for a uniform CTM.
            var half = width * Math.Sqrt(Math.Abs(ctm.A * ctm.D - ctm.B * ctm.C)) / 2;
            return new PagePath(
                new PdfRectangle(left - half, bottom - half, right + half, top + half), rings, false, Math.Max(half, 1e-6));
        }
        return new PagePath(bounds, rings.Count == 1 && IsUpright(rings[0], bounds) ? null : rings, evenOdd, 0);
    }

    /// <summary>Four corners (the first perhaps repeated) going around <paramref name="bounds"/>.</summary>
    private static bool IsUpright(double[] ring, PdfRectangle bounds)
    {
        const double e = 0.01;
        if (ring.Length is not (8 or 10))
            return false;
        for (var i = 0; i < ring.Length; i += 2)
        {
            var next = (i + 2) % ring.Length;
            var onX = Math.Abs(ring[i] - bounds.Left) < e || Math.Abs(ring[i] - bounds.Right) < e;
            var onY = Math.Abs(ring[i + 1] - bounds.Bottom) < e || Math.Abs(ring[i + 1] - bounds.Top) < e;
            var straight = Math.Abs(ring[i] - ring[next]) < e || Math.Abs(ring[i + 1] - ring[next + 1]) < e;
            if (!onX || !onY || !straight)
                return false;
        }
        return Math.Abs(ring[0] - ring[4]) >= e && Math.Abs(ring[1] - ring[5]) >= e;
    }

    public bool Contains(double x, double y)
    {
        if (x < Bounds.Left || x > Bounds.Right || y < Bounds.Bottom || y > Bounds.Top)
            return false;
        if (_rings == null)
            return true;
        return _halfWidth > 0 ? IsNearALine(x, y) : IsInside(x, y);
    }

    private bool IsInside(double x, double y)
    {
        var winding = 0;
        var crossings = 0;
        foreach (var ring in _rings!)
        {
            for (int i = 0, j = ring.Length - 2; i < ring.Length; j = i, i += 2)
            {
                double y1 = ring[j + 1], y2 = ring[i + 1];
                if (y1 > y == y2 > y)
                    continue;
                if (x >= ring[j] + (y - y1) / (y2 - y1) * (ring[i] - ring[j]))
                    continue;
                crossings++;
                winding += y2 > y1 ? 1 : -1;
            }
        }
        return _evenOdd ? (crossings & 1) != 0 : winding != 0;
    }

    private bool IsNearALine(double x, double y)
    {
        foreach (var line in _rings!)
        {
            for (var i = 2; i < line.Length; i += 2)
            {
                double dx = line[i] - line[i - 2], dy = line[i + 1] - line[i - 1];
                var length = dx * dx + dy * dy;
                var t = length < 1e-12 ? 0 : Math.Clamp(((x - line[i - 2]) * dx + (y - line[i - 1]) * dy) / length, 0, 1);
                double ex = x - (line[i - 2] + t * dx), ey = y - (line[i - 1] + t * dy);
                if (ex * ex + ey * ey <= _halfWidth * _halfWidth)
                    return true;
            }
        }
        return false;
    }
}

/// <summary>The area painting is confined to: a chain of clipping paths, or a form's /BBox. Null chains are the whole page.</summary>
internal sealed class ClipArea
{
    private readonly ClipArea? _outer; // the nearest one with a path that is not a rectangle
    private readonly PagePath? _path;  // null when Bounds says it all

    public ClipArea(PagePath? path, ClipArea? outer)
    {
        // A clip path without area lets nothing through.
        var own = path?.Bounds ?? new PdfRectangle(0, 0, -1, -1);
        Bounds = outer == null ? own : new PdfRectangle(
            Math.Max(own.Left, outer.Bounds.Left), Math.Max(own.Bottom, outer.Bounds.Bottom),
            Math.Min(own.Right, outer.Bounds.Right), Math.Min(own.Top, outer.Bounds.Top));
        _path = path is { IsRectangle: false } ? path : null;
        _outer = outer?._path == null ? outer?._outer : outer;
    }

    /// <summary>Not normalized: right below left, or top below bottom, when nothing shows.</summary>
    public PdfRectangle Bounds { get; }

    public bool IsEmpty => Bounds.Right <= Bounds.Left || Bounds.Top <= Bounds.Bottom;

    public bool Contains(double x, double y)
    {
        if (x < Bounds.Left || x > Bounds.Right || y < Bounds.Bottom || y > Bounds.Top)
            return false;
        for (var area = this; area != null; area = area._outer)
            if (area._path is { } path && !path.Contains(x, y))
                return false;
        return true;
    }
}

/// <summary>One thing a page painted, as far as it matters for the text above or below it.</summary>
/// <param name="Order">Its place in the drawing order.</param>
/// <param name="Color">What it paints everywhere inside it; null when that is not one known colour (a picture, a blend, a pattern).</param>
/// <param name="Hides">Nothing below it shows through.</param>
/// <param name="Name">What to call it: "a black shape", "a picture".</param>
internal sealed record PageShape(
    int Order, PagePath Path, ClipArea? Clip, ClipArea? FormBox, FillColour? Color, bool Hides, string Name, bool IsPicture = false,
    string? AuditName = null)
{
    public bool Contains(double x, double y) =>
        Path.Contains(x, y) && Clip?.Contains(x, y) != false && FormBox?.Contains(x, y) != false;
}
