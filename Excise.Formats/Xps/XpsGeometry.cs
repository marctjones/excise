using System.Xml.Linq;
using Excise.Core.Graphics;
using Excise.Formats.Shared;

namespace Excise.Formats.Xps;

/// <summary>Reads the geometries and transforms that XPS properties hold.</summary>
internal static class XpsGeometry
{
    /// <summary>The geometry a property says; null when it is missing or has nothing to draw.</summary>
    public static MarkupPath? Read(XpsValue? value)
    {
        if (value?.Text is { } text)
            return MarkupPath.Read(text);
        if (value?.Element is not { Name.LocalName: "PathGeometry" } element)
            return null;
        var path = new MarkupPath();
        ReadElement(path, element, value.Value.Scope);
        return path.IsEmpty ? null : path;
    }

    /// <summary>A transform property; the identity when it is missing or unreadable.</summary>
    public static ContentTransform Transform(XElement owner, string property, XpsScope scope)
    {
        var value = XpsMarkup.Property(owner, property, scope);
        var text = value?.Element is { Name.LocalName: "MatrixTransform" } element ? (string?)element.Attribute("Matrix") : value?.Text;
        return MarkupNumbers.List(text, 6) is [var a, var b, var c, var d, var e, var f]
            ? new ContentTransform(a, b, c, d, e, f)
            : ContentTransform.Identity;
    }

    private static void ReadElement(MarkupPath path, XElement element, XpsScope scope)
    {
        path.IsNonZero = (string?)element.Attribute("FillRule") == "NonZero";
        if ((string?)element.Attribute("Figures") is { } figures)
            path.ReadAbbreviated(figures, readsFillRule: false);
        foreach (var figure in XpsMarkup.Children(element).Where(e => e.Name.LocalName == "PathFigure"))
            ReadFigure(path, figure);
        var transform = Transform(element, "Transform", scope);
        if (transform != ContentTransform.Identity)
            path.Apply(transform);
    }

    private static void ReadFigure(MarkupPath path, XElement figure)
    {
        if (MarkupNumbers.Point((string?)figure.Attribute("StartPoint")) is not { } start)
            return;
        var first = path.Count;
        path.Move(start.X, start.Y);
        foreach (var segment in XpsMarkup.Children(figure))
        {
            var stroked = !IsFalse(segment, "IsStroked");
            switch (segment.Name.LocalName)
            {
                case "PolyLineSegment":
                    foreach (var p in Groups(segment, 1))
                        path.Line(p[0], p[1], stroked);
                    break;
                case "PolyBezierSegment":
                    foreach (var p in Groups(segment, 3))
                        path.Curve(p[0], p[1], p[2], p[3], p[4], p[5], stroked);
                    break;
                case "PolyQuadraticBezierSegment":
                    foreach (var p in Groups(segment, 2))
                        path.Quadratic(p[0], p[1], p[2], p[3], stroked);
                    break;
                case "ArcSegment":
                    if (MarkupNumbers.Point((string?)segment.Attribute("Point")) is { } end
                        && MarkupNumbers.Point((string?)segment.Attribute("Size")) is { } size)
                    {
                        path.Arc(size.X, size.Y, MarkupNumbers.Number(segment, "RotationAngle", 0), IsTrue(segment, "IsLargeArc"),
                            (string?)segment.Attribute("SweepDirection") == "Clockwise", end.X, end.Y, stroked);
                    }
                    break;
            }
        }
        if (IsTrue(figure, "IsClosed"))
            path.Close();
        if (IsFalse(figure, "IsFilled"))
            path.LeaveUnfilled(first);
    }

    private static bool IsTrue(XElement element, string attribute) =>
        ((string?)element.Attribute(attribute))?.Trim() is "true" or "1" or "True";

    private static bool IsFalse(XElement element, string attribute) =>
        ((string?)element.Attribute(attribute))?.Trim() is "false" or "0" or "False";

    /// <summary>The Points attribute in groups of <paramref name="size"/> points; a last, incomplete group is left out.</summary>
    private static IEnumerable<double[]> Groups(XElement segment, int size)
    {
        var numbers = new PathText((string?)segment.Attribute("Points") ?? "");
        while (true)
        {
            var group = new double[size * 2];
            for (var i = 0; i < group.Length; i++)
            {
                if (numbers.Number() is not { } number)
                    yield break;
                group[i] = number;
            }
            yield return group;
        }
    }
}
