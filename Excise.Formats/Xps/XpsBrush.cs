using System.Xml.Linq;
using Excise.Core.Graphics;
using Excise.Formats.Shared;

namespace Excise.Formats.Xps;

/// <summary>What fills a shape, a line or text.</summary>
internal abstract record XpsBrush
{
    /// <summary>The brush a property says; null when it is missing or a kind XPS does not have.</summary>
    public static XpsBrush? Read(XpsValue? value)
    {
        if (value is not { } found)
            return null;
        if (found.Text != null)
            return XpsColor.Read(found.Text) is { } plain ? new XpsSolidBrush(plain) : null;
        if (found.Element is not { } element)
            return null;

        var opacity = Math.Clamp(MarkupNumbers.Number(element, "Opacity", 1), 0, 1);
        return element.Name.LocalName switch
        {
            "SolidColorBrush" => XpsColor.Read((string?)element.Attribute("Color")) is { } color
                ? new XpsSolidBrush(color.WithOpacity(opacity)) : null,
            "LinearGradientBrush" or "RadialGradientBrush" => XpsGradientBrush.Read(element, found.Scope, opacity),
            "ImageBrush" or "VisualBrush" => XpsTileBrush.Read(element, found.Scope, opacity),
            _ => null,
        };
    }
}

internal sealed record XpsSolidBrush(XpsColor Color) : XpsBrush;

internal enum XpsSpread { Pad, Reflect, Repeat }

/// <summary>A linear gradient from Start to End, or a radial one from Start, the origin, to the ellipse around End.</summary>
/// <param name="Stops">In order, the first at 0 and the last at 1.</param>
internal sealed record XpsGradientBrush(
    bool IsRadial, (double X, double Y) Start, (double X, double Y) End, double RadiusX, double RadiusY,
    IReadOnlyList<(double Offset, XpsColor Color)> Stops, XpsSpread Spread, ContentTransform Transform) : XpsBrush
{
    public bool HasOneOpacity => Stops.All(s => s.Color.Alpha == Stops[0].Color.Alpha);

    /// <summary>Whether its origin is on or outside the ellipse, so that its rings leave part of the page out.</summary>
    public bool LeavesArea => IsRadial && Math.Pow((Start.X - End.X) / RadiusX, 2) + Math.Pow((Start.Y - End.Y) / RadiusY, 2) >= 1;

    /// <summary>The colour of what the rings leave out.</summary>
    public XpsColor Beyond => Stops[Spread == XpsSpread.Reflect ? 0 : ^1].Color;

    /// <summary>The same colours without their opacity.</summary>
    public XpsGradientBrush Opaque() => this with { Stops = [.. Stops.Select(s => (s.Offset, s.Color with { Alpha = 1 }))] };

    /// <summary>Steps between two stops that are mixed as light, which a PDF gradient does not do by itself.</summary>
    private const int LinearLightSteps = 16;

    public static XpsBrush? Read(XElement element, XpsScope scope, double opacity)
    {
        var linear = (string?)element.Attribute("ColorInterpolationMode") == "ScRgbLinearInterpolation";
        var holder = XpsMarkup.Children(element).FirstOrDefault(e => e.Name.LocalName.EndsWith(".GradientStops", StringComparison.Ordinal));
        var stops = (holder == null ? [] : XpsMarkup.Children(holder))
            .Where(e => e.Name.LocalName == "GradientStop")
            .Select(e => (Offset: MarkupNumbers.Number(e, "Offset", 0), Color: XpsColor.Read((string?)e.Attribute("Color"))))
            .Where(s => s.Color != null)
            .Select(s => (s.Offset, Color: s.Color!.Value.WithOpacity(opacity)))
            .OrderBy(s => s.Offset)
            .ToList();
        if (stops.Count == 0)
            return null;
        stops = Within(stops, linear);

        var isRadial = element.Name.LocalName == "RadialGradientBrush";
        double radiusX = Math.Abs(MarkupNumbers.Number(element, "RadiusX", 0)), radiusY = Math.Abs(MarkupNumbers.Number(element, "RadiusY", 0));
        var start = MarkupNumbers.Point((string?)element.Attribute(isRadial ? "GradientOrigin" : "StartPoint")) ?? (0, 0);
        var end = MarkupNumbers.Point((string?)element.Attribute(isRadial ? "Center" : "EndPoint")) ?? (0, 0);
        // A gradient without extent is its last colour.
        if (isRadial ? radiusX == 0 || radiusY == 0 : start == end)
            return new XpsSolidBrush(stops[^1].Color);
        return new XpsGradientBrush(isRadial, start, end, radiusX, radiusY, stops,
            (string?)element.Attribute("SpreadMethod") switch { "Reflect" => XpsSpread.Reflect, "Repeat" => XpsSpread.Repeat, _ => XpsSpread.Pad },
            MarkupNumbers.Transform(XpsMarkup.Property(element, "Transform", scope)));
    }

    /// <summary>The stops cut or extended to run from 0 to 1.</summary>
    private static List<(double Offset, XpsColor Color)> Within(List<(double Offset, XpsColor Color)> stops, bool linear)
    {
        XpsColor At(double offset)
        {
            var after = stops.FindIndex(s => s.Offset > offset);
            if (after <= 0)
                return after == 0 ? stops[0].Color : stops[^1].Color;
            var (from, to) = (stops[after - 1], stops[after]);
            return XpsColor.Mix(from.Color, to.Color, (offset - from.Offset) / (to.Offset - from.Offset), linear);
        }

        List<(double Offset, XpsColor Color)> inside = [.. stops.Where(s => s.Offset is >= 0 and <= 1)];
        if (inside.Count == 0 || inside[0].Offset > 0)
            inside.Insert(0, (0, At(0)));
        if (inside[^1].Offset < 1)
            inside.Add((1, At(1)));
        // Of two colours at one end the outer one goes on beyond it, so it gets a sliver of its own.
        const double Sliver = 1e-4;
        if (inside[1].Offset <= 0)
        {
            var inner = inside.FindLast(s => s.Offset <= 0).Color;
            inside = [inside[0], (Sliver, inside[0].Color), (Sliver, inner), .. inside.Where(s => s.Offset > Sliver)];
        }
        if (inside[^2].Offset >= 1)
        {
            var inner = inside.Find(s => s.Offset >= 1).Color;
            inside = [.. inside.Where(s => s.Offset < 1 - Sliver), (1 - Sliver, inner), (1 - Sliver, inside[^1].Color), inside[^1]];
        }
        if (!linear)
            return inside;

        List<(double Offset, XpsColor Color)> fine = [inside[0]];
        foreach (var (from, to) in inside.Zip(inside.Skip(1)))
        {
            for (var i = 1; i < LinearLightSteps && to.Offset > from.Offset; i++)
            {
                var t = (double)i / LinearLightSteps;
                fine.Add((from.Offset + (to.Offset - from.Offset) * t, XpsColor.Mix(from.Color, to.Color, t, linear)));
            }
            fine.Add(to);
        }
        return fine;
    }
}

internal enum XpsTileMode { None, Tile, FlipX, FlipY, FlipXY }

/// <summary>A picture or a drawing: its Viewbox is shown in the Viewport, once or repeated.</summary>
internal sealed record XpsTileBrush(
    XElement Element, XpsScope Scope, PageBounds Viewbox, PageBounds Viewport, XpsTileMode Mode,
    ContentTransform Transform, double Opacity) : XpsBrush
{
    public static XpsBrush? Read(XElement element, XpsScope scope, double opacity)
    {
        if (Box(element, "Viewbox") is not { } viewbox || Box(element, "Viewport") is not { } viewport)
            return null;
        return new XpsTileBrush(element, scope, viewbox, viewport,
            Enum.TryParse<XpsTileMode>((string?)element.Attribute("TileMode"), out var mode) ? mode : XpsTileMode.None,
            MarkupNumbers.Transform(XpsMarkup.Property(element, "Transform", scope)), opacity);
    }

    private static PageBounds? Box(XElement element, string attribute) =>
        MarkupNumbers.List((string?)element.Attribute(attribute), 4) is [var x, var y, var width and > 0, var height and > 0]
            ? new PageBounds(x, y, x + width, y + height)
            : null;

    /// <summary>From the Viewbox to the Viewport.</summary>
    public ContentTransform BoxToPort
    {
        get
        {
            double sx = Viewport.Width / Viewbox.Width, sy = Viewport.Height / Viewbox.Height;
            return new ContentTransform(sx, 0, 0, sy, Viewport.Left - Viewbox.Left * sx, Viewport.Top - Viewbox.Top * sy);
        }
    }
}
