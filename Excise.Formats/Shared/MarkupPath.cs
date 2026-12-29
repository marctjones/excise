using System.Xml.Linq;
using Excise.Core.Graphics;
using Excise.Formats.Xps;

namespace Excise.Formats.Shared;

/// <summary>A move, line, curve or close of a path.</summary>
/// <param name="Points">None, one or three points as x, y pairs.</param>
/// <param name="IsStroked">False for a part the outline leaves out.</param>
internal readonly record struct PathSegment(char Kind, double[] Points, bool IsStroked = true);

/// <summary>A geometry as lines and cubic curves, read from abbreviated syntax or from PathGeometry elements.</summary>
internal sealed class MarkupPath
{
    private readonly List<PathSegment> _segments = [];

    /// <summary>Where the figures that are drawn but not filled are: ranges of segments.</summary>
    private readonly List<(int Start, int End)> _unfilled = [];
    private (double X, double Y) _start, _at;

    public bool IsNonZero { get; private set; }
    public PageBounds Bounds { get; private set; } = PageBounds.Empty;

    public IEnumerable<PathSegment> Stroked => _segments;

    public IEnumerable<PathSegment> Filled => _unfilled.Count == 0
        ? _segments
        : _segments.Where((_, i) => !_unfilled.Exists(range => i >= range.Start && i < range.End));

    public bool IsEmpty => _segments.Count == 0;

    /// <summary>The geometry a property says; null when it is missing or has nothing to draw.</summary>
    public static MarkupPath? Read(XpsValue? value)
    {
        var geometry = new MarkupPath();
        if (value?.Text is { } text)
            geometry.ReadAbbreviated(text);
        else if (value?.Element is { Name.LocalName: "PathGeometry" } element)
            geometry.ReadElement(element, value.Value.Scope);
        return geometry.IsEmpty ? null : geometry;
    }

    public static MarkupPath Rectangle(PageBounds bounds)
    {
        var geometry = new MarkupPath();
        geometry.Move(bounds.Left, bounds.Top);
        geometry.Line(bounds.Right, bounds.Top);
        geometry.Line(bounds.Right, bounds.Bottom);
        geometry.Line(bounds.Left, bounds.Bottom);
        geometry.Close();
        return geometry;
    }

    private void ReadElement(XElement element, XpsScope scope)
    {
        IsNonZero = (string?)element.Attribute("FillRule") == "NonZero";
        if ((string?)element.Attribute("Figures") is { } figures)
            ReadAbbreviated(figures, readsFillRule: false);
        foreach (var figure in XpsMarkup.Children(element).Where(e => e.Name.LocalName == "PathFigure"))
            ReadFigure(figure);
        var transform = MarkupNumbers.Transform(XpsMarkup.Property(element, "Transform", scope));
        if (transform != ContentTransform.Identity)
            Apply(transform);
    }

    private void ReadFigure(XElement figure)
    {
        if (MarkupNumbers.Point((string?)figure.Attribute("StartPoint")) is not { } start)
            return;
        var first = _segments.Count;
        Move(start.X, start.Y);
        foreach (var segment in XpsMarkup.Children(figure))
        {
            var stroked = !IsFalse(segment, "IsStroked");
            switch (segment.Name.LocalName)
            {
                case "PolyLineSegment":
                    foreach (var p in Groups(segment, 1))
                        Line(p[0], p[1], stroked);
                    break;
                case "PolyBezierSegment":
                    foreach (var p in Groups(segment, 3))
                        Curve(p[0], p[1], p[2], p[3], p[4], p[5], stroked);
                    break;
                case "PolyQuadraticBezierSegment":
                    foreach (var p in Groups(segment, 2))
                        Quadratic(p[0], p[1], p[2], p[3], stroked);
                    break;
                case "ArcSegment":
                    if (MarkupNumbers.Point((string?)segment.Attribute("Point")) is { } end
                        && MarkupNumbers.Point((string?)segment.Attribute("Size")) is { } size)
                    {
                        Arc(size.X, size.Y, MarkupNumbers.Number(segment, "RotationAngle", 0), IsTrue(segment, "IsLargeArc"),
                            (string?)segment.Attribute("SweepDirection") == "Clockwise", end.X, end.Y, stroked);
                    }
                    break;
            }
        }
        if (IsTrue(figure, "IsClosed"))
            Close();
        if (IsFalse(figure, "IsFilled"))
            _unfilled.Add((first, _segments.Count));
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

    /// <summary>Path data such as "F1 M 0,0 L 10,0 10,10 z". It is read up to the first error, as far as it makes sense.</summary>
    private void ReadAbbreviated(string text, bool readsFillRule = true)
    {
        var data = new PathText(text);
        var command = '\0';
        var previous = '\0';
        (double X, double Y) control = default;
        while (true)
        {
            if (data.Command() is { } next)
                command = next;
            else if (data.AtEnd || command is '\0' or 'Z' or 'z' or 'F')
                return;

            if (command is 'F' or 'f')
            {
                if (data.Number() is not { } rule)
                    return;
                if (readsFillRule)
                    IsNonZero = rule == 1;
                command = 'F';
                continue;
            }
            if (command is 'Z' or 'z')
            {
                Close();
                previous = command;
                continue;
            }

            var kind = char.ToUpperInvariant(command);
            var count = kind switch { 'M' or 'L' or 'T' => 2, 'H' or 'V' => 1, 'S' or 'Q' => 4, 'C' => 6, 'A' => 7, _ => 0 };
            if (count == 0 || data.Numbers(count) is not { } n || (_segments.Count == 0 && kind != 'M'))
                return;
            if (char.IsLower(command))
                MakeAbsolute(kind, n);

            var last = char.ToUpperInvariant(previous);
            switch (kind)
            {
                case 'M':
                    Move(n[0], n[1]);
                    // More points after a move are lines.
                    command = command == 'm' ? 'l' : 'L';
                    break;
                case 'L':
                    Line(n[0], n[1]);
                    break;
                case 'H':
                    Line(n[0], _at.Y);
                    break;
                case 'V':
                    Line(_at.X, n[0]);
                    break;
                case 'C':
                    control = (n[2], n[3]);
                    Curve(n[0], n[1], n[2], n[3], n[4], n[5]);
                    break;
                case 'S':
                    var smooth = last is 'C' or 'S' ? Mirror(control) : _at;
                    control = (n[0], n[1]);
                    Curve(smooth.X, smooth.Y, n[0], n[1], n[2], n[3]);
                    break;
                case 'Q':
                    control = (n[0], n[1]);
                    Quadratic(n[0], n[1], n[2], n[3]);
                    break;
                case 'T':
                    control = last is 'Q' or 'T' ? Mirror(control) : _at;
                    Quadratic(control.X, control.Y, n[0], n[1]);
                    break;
                case 'A':
                    Arc(n[0], n[1], n[2], n[3] != 0, n[4] != 0, n[5], n[6]);
                    break;
            }
            previous = kind;
        }
    }

    private (double X, double Y) Mirror((double X, double Y) control) => (2 * _at.X - control.X, 2 * _at.Y - control.Y);

    private void MakeAbsolute(char kind, double[] n)
    {
        if (kind == 'V')
        {
            n[0] += _at.Y;
            return;
        }
        if (kind == 'H')
        {
            n[0] += _at.X;
            return;
        }
        for (var i = kind == 'A' ? 5 : 0; i < n.Length; i += 2)
        {
            n[i] += _at.X;
            n[i + 1] += _at.Y;
        }
    }

    private void Append(char kind, double[] points, bool stroked = true)
    {
        _segments.Add(new PathSegment(kind, points, stroked));
        for (var i = 0; i + 1 < points.Length; i += 2)
            Bounds = Bounds.Add(points[i], points[i + 1]);
        if (points.Length > 0)
            _at = (points[^2], points[^1]);
    }

    private void Move(double x, double y)
    {
        Append('m', [x, y]);
        _start = _at;
    }

    private void Line(double x, double y, bool stroked = true) => Append('l', [x, y], stroked);

    private void Curve(double x1, double y1, double x2, double y2, double x, double y, bool stroked = true) =>
        Append('c', [x1, y1, x2, y2, x, y], stroked);

    private void Quadratic(double cx, double cy, double x, double y, bool stroked = true)
    {
        var (ax, ay) = _at;
        Curve(ax + (cx - ax) * 2 / 3, ay + (cy - ay) * 2 / 3, x + (cx - x) * 2 / 3, y + (cy - y) * 2 / 3, x, y, stroked);
    }

    private void Close()
    {
        if (_segments.Count == 0)
            return;
        Append('h', []);
        _at = _start;
    }

    /// <summary>
    /// An elliptical arc from the current point, as curves of at most a quarter turn. The centre is found
    /// where the ellipse, scaled to a unit circle, passes through both ends.
    /// </summary>
    private void Arc(double rx, double ry, double degrees, bool isLarge, bool isClockwise, double x, double y, bool stroked = true)
    {
        (rx, ry) = (Math.Abs(rx), Math.Abs(ry));
        var (x0, y0) = _at;
        if (x0 == x && y0 == y)
            return;
        if (rx == 0 || ry == 0)
        {
            Line(x, y, stroked);
            return;
        }

        var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
        // Ends of the chord on the unit circle.
        double ux = (cos * x0 + sin * y0) / rx, uy = (cos * y0 - sin * x0) / ry;
        double vx = (cos * x + sin * y) / rx, vy = (cos * y - sin * x) / ry;
        double dx = vx - ux, dy = vy - uy;
        var half = Math.Sqrt(dx * dx + dy * dy) / 2;
        // An ellipse too small to reach both ends grows until it does.
        var scale = Math.Max(1, half);
        (rx, ry, ux, uy, vx, vy, dx, dy) = (rx * scale, ry * scale, ux / scale, uy / scale, vx / scale, vy / scale, dx / scale, dy / scale);
        half /= scale;
        var away = Math.Sqrt(Math.Max(0, 1 - half * half)) / half / 2 * (isLarge == isClockwise ? 1 : -1);
        double centerX = (ux + vx) / 2 + dy * away, centerY = (uy + vy) / 2 - dx * away;

        var from = Math.Atan2(uy - centerY, ux - centerX);
        var sweep = Math.Atan2(vy - centerY, vx - centerX) - from;
        // With y down, clockwise is the way angles grow.
        if (isClockwise && sweep < 0)
            sweep += 2 * Math.PI;
        else if (!isClockwise && sweep > 0)
            sweep -= 2 * Math.PI;

        var parts = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 2) - 1e-9));
        var step = sweep / parts;
        var k = 4.0 / 3 * Math.Tan(step / 4);
        for (var i = 0; i < parts; i++)
        {
            var (s1, c1) = Math.SinCos(from + step * i);
            var (s2, c2) = Math.SinCos(from + step * (i + 1));
            var a = OnPage(c1 - k * s1, s1 + k * c1);
            var b = OnPage(c2 + k * s2, s2 - k * c2);
            var end = i == parts - 1 ? (x, y) : OnPage(c2, s2);
            Curve(a.X, a.Y, b.X, b.Y, end.Item1, end.Item2, stroked);
        }

        (double X, double Y) OnPage(double cx, double cy)
        {
            var (ex, ey) = ((cx + centerX) * rx, (cy + centerY) * ry);
            return (cos * ex - sin * ey, sin * ex + cos * ey);
        }
    }

    private void Apply(ContentTransform transform)
    {
        Bounds = PageBounds.Empty;
        foreach (var segment in _segments)
        {
            var points = segment.Points;
            for (var i = 0; i + 1 < points.Length; i += 2)
            {
                (points[i], points[i + 1]) = transform.TransformPoint(points[i], points[i + 1]);
                Bounds = Bounds.Add(points[i], points[i + 1]);
            }
        }
    }
}

/// <summary>Splits path data into commands and numbers.</summary>
internal sealed class PathText(string text)
{
    private readonly string _text = text;
    private int _at;

    public bool AtEnd
    {
        get
        {
            Skip();
            return _at >= _text.Length;
        }
    }

    public char? Command()
    {
        Skip();
        return _at < _text.Length && char.IsAsciiLetter(_text[_at]) ? _text[_at++] : null;
    }

    public double? Number()
    {
        Skip();
        var from = _at;
        if (_at < _text.Length && _text[_at] is '+' or '-')
            _at++;
        while (_at < _text.Length && (char.IsAsciiDigit(_text[_at]) || _text[_at] == '.'
            || (_text[_at] is 'e' or 'E' && _at > from)
            || (_text[_at] is '+' or '-' && _text[_at - 1] is 'e' or 'E')))
            _at++;
        if (_at > from && double.TryParse(_text.AsSpan(from, _at - from), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var value) && double.IsFinite(value))
            return value;
        _at = from;
        return null;
    }

    public double[]? Numbers(int count)
    {
        var numbers = new double[count];
        for (var i = 0; i < count; i++)
        {
            if (Number() is not { } number)
                return null;
            numbers[i] = number;
        }
        return numbers;
    }

    private void Skip()
    {
        while (_at < _text.Length && (char.IsWhiteSpace(_text[_at]) || _text[_at] == ','))
            _at++;
    }
}
