using System.Buffers.Binary;
using System.Xml.Linq;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Formats.Shared;

namespace Excise.Formats.Ofd;

/// <summary>
/// An OFD gradient as a PDF shading (ISO 32000-2, 8.7.4.5). Its coordinates are the object's, without
/// the object's own transform.
/// </summary>
internal sealed class OfdShading
{
    /// <summary>The most repeats of a gradient written; more are too fine to see.</summary>
    private const int MaxRepeats = 2000;

    /// <summary>The most corners of a mesh.</summary>
    private const int MaxPoints = 1_000_000;

    private readonly XElement _element;
    private readonly OfdResources _resources;
    private readonly List<(double Position, OfdColor Color)> _stops = [];
    private readonly bool _isMesh;

    private OfdShading(XElement element, OfdResources resources)
    {
        (_element, _resources) = (element, resources);
        _isMesh = element.Name.LocalName is "GouraudShd" or "LaGouraudShd";
        var points = _isMesh ? element.Children("Point") : element.Children("Segment");
        foreach (var point in points)
        {
            if (point.Child("Color") is not { } color)
                continue;
            _stops.Add((point.Number("Position", double.NaN), OfdColor.Read(color, resources)));
            if (_stops.Count > MaxPoints)
                throw new PackageLimitException("a gradient in it has too many colours");
        }
        if (!_isMesh)
            Place();
    }

    /// <summary>The gradient a colour element holds; null when it holds none that can be drawn.</summary>
    public static OfdShading? Read(XElement color, OfdResources resources)
    {
        var element = color.Elements().FirstOrDefault(e => e.Name.LocalName is "AxialShd" or "RadialShd" or "GouraudShd" or "LaGouraudShd");
        if (element == null)
            return null;
        var shading = new OfdShading(element, resources);
        return shading._stops.Count >= (shading._isMesh ? 3 : 1) ? shading : null;
    }

    /// <summary>The first colour, for a gradient without an extent.</summary>
    public OfdColor First => _stops[0].Color;

    public bool HasOneOpacity => _stops.TrueForAll(s => s.Color.Alpha == _stops[0].Color.Alpha);

    /// <summary>Give the stops without a position one, evenly between their neighbours, and put all in order.</summary>
    private void Place()
    {
        if (_stops.Count == 0)
            return;
        if (double.IsNaN(_stops[0].Position))
            _stops[0] = (0, _stops[0].Color);
        if (double.IsNaN(_stops[^1].Position))
            _stops[^1] = (1, _stops[^1].Color);
        for (var i = 1; i < _stops.Count; i++)
        {
            var before = _stops[i - 1].Position;
            if (!double.IsNaN(_stops[i].Position))
            {
                _stops[i] = (Math.Clamp(_stops[i].Position, before, 1), _stops[i].Color);
                continue;
            }
            var next = i;
            while (double.IsNaN(_stops[next].Position))
                next++;
            _stops[i] = (before + (_stops[next].Position - before) / (next - i + 1), _stops[i].Color);
        }
    }

    /// <param name="area">What it has to cover, in the object's coordinates.</param>
    /// <param name="opacity">Shade the opacity, as gray, instead of the colour.</param>
    /// <returns>The shading, and the transform from its space to the object's; null when it has no extent.</returns>
    public (PdfDictionary Shading, ContentTransform Transform)? Build(PageBounds area, bool opacity)
    {
        var components = opacity || _stops.TrueForAll(s => s.Color.Parts.Length == 1) ? 1
            : _stops.TrueForAll(s => s.Color.Parts.Length == 4) ? 4 : 3;
        double[] Parts(OfdColor color) => opacity ? [color.Alpha] : color.Parts.Length == components ? color.Parts : color.ToRgb().Parts;

        (PdfDictionary Shading, ContentTransform Transform)? built = _element.Name.LocalName switch
        {
            "AxialShd" => Axial(area, Parts),
            "RadialShd" => Radial(area, Parts),
            _ => Mesh(components, Parts),
        };
        built?.Shading.SetName("ColorSpace", components switch { 1 => "DeviceGray", 3 => "DeviceRGB", _ => "DeviceCMYK" });
        return built;
    }

    // ── Along a line, and in rings ──────────────────────────────────────────

    private (bool Before, bool After) Extends => ((int)_element.Number("Extend", 0) & 3) switch { 0 => (false, false), 1 => (true, false), 2 => (false, true), _ => (true, true) };

    private (PdfDictionary, ContentTransform)? Axial(PageBounds area, Func<OfdColor, double[]> parts)
    {
        if (MarkupNumbers.Point(_element.Text("StartPoint")) is not { } from || MarkupNumbers.Point(_element.Text("EndPoint")) is not { } to)
            return null;
        double dx = to.X - from.X, dy = to.Y - from.Y, length = Math.Sqrt(dx * dx + dy * dy);
        if (length == 0)
            return null;
        double least = 0, most = 1;
        foreach (var (x, y) in area.IsEmpty ? [] : area.Corners)
        {
            var t = ((x - from.X) * dx + (y - from.Y) * dy) / (length * length);
            (least, most) = (Math.Min(least, t), Math.Max(most, t));
        }
        var shading = Along(length, least, most, parts, out var first, out var last);
        shading.SetInt("ShadingType", 2);
        shading["Coords"] = Numbers(from.X + dx * first, from.Y + dy * first, from.X + dx * last, from.Y + dy * last);
        return (shading, ContentTransform.Identity);
    }

    private (PdfDictionary, ContentTransform)? Radial(PageBounds area, Func<OfdColor, double[]> parts)
    {
        if (MarkupNumbers.Point(_element.Text("StartPoint")) is not { } from || MarkupNumbers.Point(_element.Text("EndPoint")) is not { } to)
            return null;
        double r0 = Math.Max(0, _element.Number("StartRadius", 0)), r1 = Math.Max(0, _element.Number("EndRadius", 0));
        if (r0 == r1 && from == to)
            return null;
        // The ellipses are circles in a space that is turned and squeezed.
        var eccentricity = Math.Clamp(_element.Number("Eccentricity", 0), 0, 0.9999);
        var (sin, cos) = Math.SinCos(_element.Number("Angle", 0) * Math.PI / 180);
        var squeeze = Math.Sqrt(1 - eccentricity * eccentricity);
        var transform = new ContentTransform(cos, sin, -sin * squeeze, cos * squeeze, 0, 0);
        transform.TryInvert(out var inverse);
        (from, to) = (inverse.TransformPoint(from.X, from.Y), inverse.TransformPoint(to.X, to.Y));
        double dx = to.X - from.X, dy = to.Y - from.Y, shift = Math.Sqrt(dx * dx + dy * dy), growth = r1 - r0;

        // As far as a ring still has a size, and at most as far as the rings have to reach.
        double least = 0, most = 1;
        if (!area.IsEmpty)
        {
            var farthest = area.Through(inverse).Corners.Max(c => Math.Sqrt(Math.Pow(c.X - from.X, 2) + Math.Pow(c.Y - from.Y, 2)));
            var reach = (farthest + Math.Max(r0, r1)) / Math.Max(Math.Abs(growth) - shift, Math.Max(Math.Abs(growth), shift) / 100) + 1;
            (least, most) = (-reach, reach);
            if (growth > 0)
                least = Math.Max(least, -r0 / growth);
            else if (growth < 0)
                most = Math.Min(most, -r0 / growth);
        }
        var shading = Along(Math.Max(shift, Math.Abs(growth)), Math.Min(0, least), Math.Max(1, most), parts, out var first, out var last);
        shading.SetInt("ShadingType", 3);
        shading["Coords"] = Numbers(from.X + dx * first, from.Y + dy * first, Math.Max(0, r0 + growth * first),
            from.X + dx * last, from.Y + dy * last, Math.Max(0, r0 + growth * last));
        return (shading, transform);
    }

    /// <summary>The parts that axial and radial gradients share: colours, repeats, and what is beyond the ends.</summary>
    /// <param name="length">From start to end.</param>
    /// <param name="least">The least place on it that shows, where 0 is the start and 1 the end.</param>
    /// <param name="most">The greatest.</param>
    /// <param name="parts">What of a colour is shaded.</param>
    /// <param name="first">The place where the written gradient starts.</param>
    /// <param name="last">The place where it ends.</param>
    private PdfDictionary Along(double length, double least, double most, Func<OfdColor, double[]> parts, out double first, out double last)
    {
        var (before, after) = Extends;
        var shading = new PdfDictionary();
        shading["Extend"] = new PdfArray(PdfBoolean.Get(before), PdfBoolean.Get(after));
        var period = Stitched(parts);
        (first, last) = (0, 1);
        var type = _element.Text("MapType");
        if (type is not ("Repeat" or "Reflect"))
        {
            shading["Function"] = period;
            return shading;
        }

        var unit = _element.Number("MapUnit", length) / length;
        unit = Math.Max(unit > 0 ? unit : 1, 1.0 / MaxRepeats);
        // Whole repeats beyond the ends, where the gradient goes on there.
        (first, last) = (before ? Math.Max(least, -unit * MaxRepeats) : 0, after ? Math.Min(most, 1 + unit * MaxRepeats) : 1);
        int start = (int)Math.Floor(first / unit), end = Math.Max(start + 1, (int)Math.Ceiling(last / unit - 1e-9));
        shading["Domain"] = Numbers(first / unit, last / unit);
        shading["Function"] = Stitch(Enumerable.Repeat(period, end - start).ToList(), start, end,
            Enumerable.Range(start + 1, end - start - 1).Select(i => (double)i), i => type == "Reflect" && (start + i) % 2 != 0);
        return shading;
    }

    private PdfDictionary Stitched(Func<OfdColor, double[]> parts)
    {
        var functions = new List<PdfDictionary>();
        var bounds = new List<double>();
        void Add(double from, OfdColor a, OfdColor b)
        {
            var part = new PdfDictionary();
            part.SetInt("FunctionType", 2);
            part["Domain"] = Numbers(0, 1);
            part["C0"] = Numbers(parts(a));
            part["C1"] = Numbers(parts(b));
            part.SetInt("N", 1);
            if (functions.Count > 0)
                bounds.Add(from);
            functions.Add(part);
        }

        if (_stops[0].Position > 0)
            Add(0, _stops[0].Color, _stops[0].Color);
        for (var i = 1; i < _stops.Count; i++)
        {
            // Two colours in one place are a sharp edge.
            if (_stops[i].Position > _stops[i - 1].Position)
                Add(_stops[i - 1].Position, _stops[i - 1].Color, _stops[i].Color);
        }
        if (_stops[^1].Position < 1 || functions.Count == 0)
            Add(_stops[^1].Position, _stops[^1].Color, _stops[^1].Color);
        return functions.Count == 1 ? functions[0] : Stitch(functions, 0, 1, bounds, _ => false);
    }

    private static PdfDictionary Stitch(IReadOnlyList<PdfDictionary> functions, double from, double to, IEnumerable<double> bounds, Func<int, bool> runsBack)
    {
        var stitched = new PdfDictionary();
        stitched.SetInt("FunctionType", 3);
        stitched["Domain"] = Numbers(from, to);
        stitched["Functions"] = new PdfArray(functions);
        stitched["Bounds"] = Numbers([.. bounds]);
        stitched["Encode"] = Numbers([.. Enumerable.Range(0, functions.Count).SelectMany(i => runsBack(i) ? new double[] { 1, 0 } : [0, 1])]);
        return stitched;
    }

    // ── Triangles ───────────────────────────────────────────────────────────

    /// <summary>A mesh of triangles, free (type 4) or in rows (type 5).</summary>
    private (PdfDictionary, ContentTransform)? Mesh(int components, Func<OfdColor, double[]> parts)
    {
        var isFree = _element.Name.LocalName == "GouraudShd";
        var points = _element.Children("Point").Where(p => p.Child("Color") != null)
            .Select((p, i) => (X: p.Number("X", 0), Y: p.Number("Y", 0), Flag: (byte)((int)p.Number("EdgeFlag", 0) & 3), _stops[i].Color)).ToList();
        var bounds = points.Aggregate(PageBounds.Empty, (box, p) => box.Add(p.X, p.Y));
        if (!(bounds.Width > 0 && bounds.Height > 0))
            return null;
        var columns = (int)_element.Number("VerticesPerRow", 0);
        if (!isFree && (columns < 2 || points.Count < 2 * columns))
            return null;

        using var data = new MemoryStream();
        Span<byte> number = stackalloc byte[4];
        foreach (var (x, y, flag, color) in points)
        {
            if (isFree)
                data.WriteByte(flag);
            BinaryPrimitives.WriteUInt32BigEndian(number, (uint)((x - bounds.Left) / bounds.Width * uint.MaxValue));
            data.Write(number);
            BinaryPrimitives.WriteUInt32BigEndian(number, (uint)((y - bounds.Top) / bounds.Height * uint.MaxValue));
            data.Write(number);
            foreach (var part in parts(color))
                data.WriteByte((byte)Math.Round(part * 255));
        }

        var shading = PdfStream.CreateCompressed(data.ToArray());
        shading.SetInt("ShadingType", isFree ? 4 : 5);
        shading.SetInt("BitsPerCoordinate", 32);
        shading.SetInt("BitsPerComponent", 8);
        if (isFree)
            shading.SetInt("BitsPerFlag", 8);
        else
            shading.SetInt("VerticesPerRow", columns);
        shading["Decode"] = Numbers([bounds.Left, bounds.Right, bounds.Top, bounds.Bottom, .. Enumerable.Repeat(new double[] { 0, 1 }, components).SelectMany(d => d)]);
        if (_element.Number("Extend", 0) != 0 && _element.Child("BackColor") is { } background)
        {
            var color = OfdColor.Read(background, _resources);
            if (parts(color) is { } back && back.Length == components)
                shading["Background"] = Numbers(back);
        }
        return (shading, ContentTransform.Identity);
    }

    private static PdfArray Numbers(params double[] numbers) => new(numbers.Select(n => new PdfReal(Math.Round(n, 6))));
}
