using System.Xml.Linq;
using Excise.Content;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Formats.Shared;

namespace Excise.Formats.Ofd;

/// <summary>What to fill or stroke with: a colour, or a pattern, and how much of it shows.</summary>
/// <param name="Color">The colour; null for a pattern.</param>
/// <param name="Pattern">The pattern; null for a colour.</param>
/// <param name="Alpha">The opacity.</param>
/// <param name="Mask">A graphics state in which the pattern's own opacity counts.</param>
internal sealed record OfdPaint(OfdColor? Color, PdfReference? Pattern, double Alpha, PdfReference? Mask = null);

/// <summary>Something to click.</summary>
/// <param name="Area">Where, in PDF page coordinates.</param>
/// <param name="Action">The Action element.</param>
internal sealed record OfdLink(PageBounds Area, XElement Action);

/// <summary>
/// Draws the objects of a page. Shapes and letters are written in the coordinates of the PDF page, not
/// through its transform, so that the sizes in the PDF are the ones that show.
/// </summary>
internal sealed class OfdPainter(PdfDocument document, OfdPackage package, DrawingBudget budget)
{
    /// <summary>In millimetres.</summary>
    public const double DefaultLineWidth = 0.353;

    /// <summary>The schema's value. A table in the standard says 3.528.</summary>
    private const double DefaultMiterLimit = 4.234;

    /// <summary>The names PDF has for blend modes. OFD itself has none; some programs write PDF's.</summary>
    private static readonly HashSet<string> BlendModes =
    [
        "Multiply", "Screen", "Overlay", "Darken", "Lighten", "ColorDodge", "ColorBurn", "HardLight", "SoftLight",
        "Difference", "Exclusion", "Hue", "Saturation", "Color", "Luminosity",
    ];

    private readonly OfdText _text = new(document, package);
    private readonly OfdPictures _pictures = new(document, package);
    private readonly Dictionary<(double Fill, double Stroke, string? Blend), PdfReference> _states = [];
    private readonly Dictionary<(XElement Pattern, ContentTransform Place), PdfReference> _tiles = [];

    /// <summary>Inside a tile, which is drawn once and shows in many places.</summary>
    private int _tileDepth;

    /// <summary>The links of the page being drawn.</summary>
    public List<OfdLink> Links { get; } = [];

    /// <param name="ToStream">From the coordinates the objects stand in to the stream's.</param>
    /// <param name="Page">From the page's to the stream's.</param>
    /// <param name="Style">The style of what is around them.</param>
    /// <param name="Resources">What they can use.</param>
    public readonly record struct Frame(ContentTransform ToStream, ContentTransform Page, OfdStyle? Style, OfdResources Resources);

    /// <summary>Draw what is in <paramref name="parent"/>: a group's objects or an annotation's.</summary>
    private void DrawChildren(XElement parent, ContentCanvas canvas, Frame frame) => Draw(parent.Elements(), canvas, frame);

    /// <summary>Draw layers, groups and objects.</summary>
    public void Draw(IEnumerable<XElement> elements, ContentCanvas canvas, Frame frame)
    {
        budget.Enter();
        foreach (var child in elements)
        {
            if (!child.Flag("Visible", true))
                continue;
            switch (child.Name.LocalName)
            {
                case "Layer" or "PageBlock":
                    DrawChildren(child, canvas, frame with { Style = new OfdStyle(child, frame.Style, frame.Resources) });
                    break;
                case "PathObject" or "TextObject" or "ImageObject" or "CompositeObject":
                    budget.CountElement();
                    DrawObject(child, canvas, frame);
                    break;
            }
        }
        budget.Leave();
    }

    /// <summary>Write the fonts, once every page is drawn.</summary>
    public void Finish() => _text.Finish();

    // ── Objects ─────────────────────────────────────────────────────────────

    /// <param name="Element">The object.</param>
    /// <param name="Box">Its place, in the coordinates around it; null when it states no usable one.</param>
    /// <param name="ToStream">From inside the box, without the object's transform, to the stream.</param>
    /// <param name="Transform">The object's transform.</param>
    private sealed record Item(XElement Element, PageBounds? Box, ContentTransform ToStream, ContentTransform Transform)
    {
        /// <summary>From the object's data to the stream.</summary>
        public ContentTransform Data => Transform.Multiply(ToStream);

        /// <summary>The box in the object's own coordinates.</summary>
        public PageBounds? Own => Box is { } box ? new PageBounds(0, 0, box.Width, box.Height) : null;

        public double Alpha { get; } = Math.Clamp(Element.Number("Alpha", 255) / 255, 0, 1);

        public string? Blend { get; } = Element.Text("BlendMode") is { } mode && BlendModes.Contains(mode) ? mode : null;
    }

    private static Item Place(XElement element, ContentTransform around)
    {
        // A box with a negative side, which some programs write, still says where the object starts.
        var corner = MarkupNumbers.List(element.Text("Boundary"), 4) is [var x, var y, _, _] ? new ContentTransform(1, 0, 0, 1, x, y) : ContentTransform.Identity;
        return new Item(element, OfdXml.Box(element.Text("Boundary")), corner.Multiply(around),
            element.Matrix("CTM") ?? ContentTransform.Identity);
    }

    private void DrawObject(XElement element, ContentCanvas canvas, Frame frame)
    {
        var item = Place(element, frame.ToStream);
        var style = new OfdStyle(element, frame.Style, frame.Resources);
        AddLinks(item);
        canvas.Save();
        if (Clip(item, style, canvas))
        {
            switch (element.Name.LocalName)
            {
                case "PathObject": DrawPath(item, style, canvas, frame); break;
                case "TextObject": DrawText(item, style, canvas, frame); break;
                case "ImageObject": DrawImage(item, style, canvas); break;
                default: DrawComposite(item, style, canvas, frame); break;
            }
        }
        canvas.Restore();
    }

    private void DrawPath(Item item, OfdStyle style, ContentCanvas canvas, Frame frame)
    {
        var element = item.Element;
        if (OfdXml.Path(element.ChildText("AbbreviatedData"), element.IsNonZero()) is not { } geometry)
            return;
        var width = Math.Max(0, style.Number("LineWidth", DefaultLineWidth));
        var strokes = element.Flag("Stroke", true);
        var area = geometry.Bounds.Through(item.Transform);
        var reach = strokes ? width * Math.Max(1, Scale(item.Transform)) / 2 : 0;
        if (item.Own is { } own)
        {
            // Most shapes stay in their box, and a clip that cuts nothing only costs time.
            if (!own.Grow(reach + 0.01).Contains(area))
                Clip(canvas, own.Grow(reach), item.ToStream);
            area = area.Intersect(own);
        }
        area = area.Grow(reach);

        var fill = element.Flag("Fill", false) && style.Color("FillColor") is { } color ? ReadPaint(color, item, style, canvas, frame, area) : null;
        var stroke = strokes ? ReadPaint(style.Color("StrokeColor"), item, style, canvas, frame, area) : null;
        if (fill == null && stroke == null)
            return;

        // A line in a stretched space has no one width, so then the space is stretched in the PDF too.
        var data = item.Data;
        var isEven = IsEven(data);
        var scale = isEven ? Scale(data) : 1;
        if (!isEven)
            canvas.Concatenate(data);
        Paint(canvas, fill, stroke, item.Blend, (fills, lines) =>
        {
            if (lines)
                SetLine(canvas, style, width * scale, scale);
            foreach (var segment in geometry.Filled)
                canvas.Write(segment.Kind.ToString(), isEven ? Through(segment.Points, data) : segment.Points);
            var rule = geometry.IsNonZero ? "" : "*";
            canvas.Write(fills && lines ? "B" + rule : fills ? "f" + rule : "S");
        });
    }

    private static void SetLine(ContentCanvas canvas, OfdStyle style, double width, double scale)
    {
        canvas.Write("w", Math.Round(width, 4));
        if (style.Text("Cap") is "Round" or "Square")
            canvas.Write("J", style.Text("Cap") == "Round" ? 1 : 2);
        if (style.Text("Join") is "Round" or "Bevel")
            canvas.Write("j", style.Text("Join") == "Round" ? 1 : 2);
        else
            canvas.Write("M", Math.Max(1, style.Number("MiterLimit", DefaultMiterLimit)));
        var dashes = MarkupNumbers.Dashes(style.Text("DashPattern"));
        if (dashes.Length > 0)
            canvas.WriteRaw($"[{string.Join(' ', dashes.Select(d => ContentCanvas.Text(Math.Round(d * scale, 4))))}] {ContentCanvas.Text(Math.Round(Math.Max(0, style.Number("DashOffset", 0)) * scale, 4))} d");
    }

    private void DrawText(Item item, OfdStyle style, ContentCanvas canvas, Frame frame)
    {
        var area = item.Own ?? PageBounds.Empty;
        var fill = item.Element.Flag("Fill", true) ? ReadPaint(style.Color("FillColor"), item, style, canvas, frame, area) : null;
        var stroke = item.Element.Flag("Stroke", false) && style.Color("StrokeColor") is { } color ? ReadPaint(color, item, style, canvas, frame, area) : null;
        PageBounds? box = item.Own is { Width: > 0, Height: > 0 } own ? own.Through(item.ToStream) : null;
        _text.Draw(item.Element, style, canvas, item.Data, box, fill, stroke, (f, s, draw) => Paint(canvas, f, s, item.Blend, draw));
    }

    private void DrawImage(Item item, OfdStyle style, ContentCanvas canvas)
    {
        // The picture is one unit wide and high, with its first row at the top. Without a transform it fills its box.
        var transform = item.Transform;
        if (item.Element.Text("CTM") == null && item.Own is { } size)
            transform = new ContentTransform(size.Width, 0, 0, size.Height, 0, 0);
        var square = new PageBounds(0, 0, 1, 1);
        var place = transform.Multiply(item.ToStream);
        var image = item.Element.Text("ResourceID") == null ? null
            : _pictures.Find(style.Resources, item.Element.Text("ResourceID")) ?? _pictures.Find(style.Resources, item.Element.Text("Substitution"));
        if (image == null)
        {
            if (item.Element.Text("ResourceID") != null)
                Note(canvas, square.Through(place), "This picture can't be shown.");
            return;
        }
        if (item.Alpha <= 0)
            return;
        if (item.Own is { } own && !own.Grow(0.01).Contains(square.Through(transform)))
            Clip(canvas, own, item.ToStream);
        SetState(canvas, item.Alpha, 1, item.Blend);
        canvas.Save();
        canvas.Concatenate(new ContentTransform(1, 0, 0, -1, 0, 1).Multiply(place));
        canvas.WriteRaw(canvas.Name("XObject", image) + " Do");
        canvas.Restore();

        if (item.Element.Child("Border") is { } border)
        {
            var color = border.Child("BorderColor") is { } own2 ? OfdColor.Read(own2, style.Resources) : OfdColor.Black;
            Paint(canvas, null, new OfdPaint(color, null, color.Alpha * item.Alpha), null, (_, _) =>
            {
                canvas.Write("w", Math.Round(border.Number("LineWidth", DefaultLineWidth) * Scale(item.ToStream), 4));
                WriteBox(canvas, square, place);
                canvas.Write("S");
            });
        }
    }

    private void DrawComposite(Item item, OfdStyle style, ContentCanvas canvas, Frame frame)
    {
        if (item.Alpha <= 0 || style.Resources.Find("CompositeGraphicUnit", item.Element.Text("ResourceID"))?.Element is not { } unit
            || unit.Child("Content") is not { } content)
            return;
        var inner = frame with { ToStream = item.Data, Style = style };
        if (item.Own is { Width: > 0, Height: > 0 } own)
            Clip(canvas, own, item.ToStream);
        DrawGroup(canvas, item.Alpha, item.Blend, target => DrawChildren(content, target, inner));
    }

    /// <summary>Draw as one thing, with one opacity.</summary>
    private void DrawGroup(ContentCanvas canvas, double alpha, string? blend, Action<ContentCanvas> draw)
    {
        if (alpha >= 1 && blend == null)
        {
            draw(canvas);
            return;
        }
        var group = canvas.NewGroup();
        draw(group);
        if (group.VisibleArea.IsEmpty)
            return;
        SetState(canvas, alpha, 1, blend);
        canvas.WriteRaw(canvas.Name("XObject", group.ToGroup()) + " Do");
    }

    /// <summary>An annotation's appearance, in its box.</summary>
    public void DrawAppearance(XElement appearance, ContentCanvas canvas, Frame frame)
    {
        var item = Place(appearance, frame.ToStream);
        canvas.Save();
        DrawChildren(appearance, canvas, frame with { ToStream = item.ToStream });
        canvas.Restore();
    }

    // ── Clips ───────────────────────────────────────────────────────────────

    /// <summary>Draw next only where all of the object's clips let it.</summary>
    /// <returns>False when that is nowhere.</returns>
    private bool Clip(Item item, OfdStyle style, ContentCanvas canvas)
    {
        if (item.Element.Child("Clips") is not { } clips)
            return true;
        var around = IsInObject(clips, item) ? item.Data : item.ToStream;
        // Some programs leave out the level between.
        foreach (var clip in clips.Children("Clip").DefaultIfEmpty(clips))
        {
            var shapes = new List<(MarkupPath Shape, ContentTransform Place)>();
            foreach (var area in clip.Children("Area"))
            {
                budget.CountElement();
                var outer = (area.Matrix("CTM") ?? ContentTransform.Identity).Multiply(around);
                if (area.Child("Path") is { } path)
                {
                    if (OfdXml.Path(path.ChildText("AbbreviatedData"), path.IsNonZero()) is { } shape)
                        shapes.Add((shape, Place(path, outer).Data));
                }
                else if (area.Child("Text") is { } text)
                {
                    // Letters are a clip of their own; no file was found that joins them with a shape.
                    _text.Clip(text, style, canvas, Place(text, outer).Data);
                }
            }
            if (shapes.Count == 0)
                continue;
            foreach (var (shape, place) in shapes)
            {
                foreach (var segment in shape.Filled)
                    canvas.Write(segment.Kind.ToString(), Through(segment.Points, place));
            }
            // Areas are joined. One alone keeps its own rule.
            canvas.Write(shapes.Count > 1 || shapes[0].Shape.IsNonZero ? "W" : "W*");
            canvas.Write("n");
        }
        return true;
    }

    /// <summary>
    /// Whether the object's transform counts for its clips. It does only where the file says so, but Foxit's
    /// programs clip pictures that way without saying it. There the path of the clip has a transform that
    /// undoes the picture's.
    /// </summary>
    private static bool IsInObject(XElement clips, Item item)
    {
        if (clips.Text("TransFlag") != null || item.Element.Name.LocalName != "ImageObject" || item.Element.Text("CTM") == null)
            return clips.Flag("TransFlag", false);
        return clips.Children("Clip").DefaultIfEmpty(clips).SelectMany(c => c.Children("Area"))
            .Select(area => area.Child("Path")?.Matrix("CTM")).Any(m => m is { } matrix && Undoes(matrix.Multiply(item.Transform)));

        // The files round to five decimals.
        static bool Undoes(ContentTransform m) =>
            Math.Abs(m.A - 1) < 0.05 && Math.Abs(m.D - 1) < 0.05 && Math.Abs(m.B) < 0.05 && Math.Abs(m.C) < 0.05;
    }

    internal static void Clip(ContentCanvas canvas, PageBounds box, ContentTransform toStream)
    {
        WriteBox(canvas, box, toStream);
        canvas.Write("W");
        canvas.Write("n");
    }

    private static void WriteBox(ContentCanvas canvas, PageBounds box, ContentTransform toStream)
    {
        foreach (var segment in MarkupPath.Rectangle(box).Filled)
            canvas.Write(segment.Kind.ToString(), Through(segment.Points, toStream));
    }

    // ── Paint ───────────────────────────────────────────────────────────────

    /// <summary>Run <paramref name="draw"/> with the paints set, telling it whether to fill and whether to stroke.</summary>
    private void Paint(ContentCanvas canvas, OfdPaint? fill, OfdPaint? stroke, string? blend, Action<bool, bool> draw)
    {
        if (fill != null && stroke != null && (fill.Mask ?? stroke.Mask) != null)
        {
            // Each has its own mask, and a graphics state holds one.
            canvas.Save();
            Paint(canvas, fill, null, blend, draw);
            canvas.Restore();
            canvas.Save();
            Paint(canvas, null, stroke, blend, draw);
            canvas.Restore();
            return;
        }
        if ((fill?.Mask ?? stroke?.Mask) is { } mask)
            canvas.WriteRaw(canvas.Name("ExtGState", mask) + " gs");
        SetState(canvas, fill?.Alpha ?? 1, stroke?.Alpha ?? 1, blend);
        if (fill != null)
            Set(fill, false);
        if (stroke != null)
            Set(stroke, true);
        draw(fill != null, stroke != null);

        void Set(OfdPaint paint, bool isLine)
        {
            if (paint.Color is { } color)
                canvas.Write(isLine ? color.Operator.ToUpperInvariant() : color.Operator, [.. color.Parts.Select(p => Math.Round(p, 4))]);
            else if (isLine)
                canvas.WriteRaw($"/Pattern CS {canvas.Name("Pattern", paint.Pattern!)} SCN");
            else
                canvas.WriteRaw($"/Pattern cs {canvas.Name("Pattern", paint.Pattern!)} scn");
        }
    }

    private void SetState(ContentCanvas canvas, double fill, double stroke, string? blend)
    {
        (fill, stroke) = (Math.Round(fill, 4), Math.Round(stroke, 4));
        if (fill >= 1 && stroke >= 1 && blend == null)
            return;
        if (!_states.TryGetValue((fill, stroke, blend), out var state))
        {
            var dictionary = new PdfDictionary();
            dictionary.SetNumber("ca", fill);
            dictionary.SetNumber("CA", stroke);
            if (blend != null)
                dictionary.SetName("BM", blend);
            _states[(fill, stroke, blend)] = state = document.AddIndirectObject(dictionary);
        }
        canvas.WriteRaw(canvas.Name("ExtGState", state) + " gs");
    }

    /// <param name="color">The colour element; null for black.</param>
    /// <param name="item">The object.</param>
    /// <param name="style">Its style.</param>
    /// <param name="canvas">Where it is drawn.</param>
    /// <param name="frame">What is around it.</param>
    /// <param name="area">What is painted at most, in the object's own coordinates.</param>
    /// <returns>Null when nothing would show.</returns>
    private OfdPaint? ReadPaint(XElement? color, Item item, OfdStyle style, ContentCanvas canvas, Frame frame, PageBounds area)
    {
        if (color == null)
            return item.Alpha > 0 ? new OfdPaint(OfdColor.Black, null, item.Alpha) : null;
        var alpha = item.Alpha * Math.Clamp(color.Number("Alpha", 255) / 255, 0, 1);
        if (alpha <= 0)
            return null;

        if (color.Child("Pattern") is { } pattern)
            return Tile(pattern, item, canvas, frame) is { } tile ? new OfdPaint(null, tile, alpha) : null;

        if (OfdShading.Read(color, style.Resources) is { } gradient)
        {
            if (area.IsEmpty)
                area = Visible(canvas, item.ToStream);
            if (gradient.Build(area, opacity: false) is not var (shading, transform))
                return new OfdPaint(gradient.First, null, alpha * gradient.First.Alpha);
            var place = transform.Multiply(item.ToStream);
            var dictionary = new PdfDictionary();
            dictionary.SetName("Type", "Pattern");
            dictionary.SetInt("PatternType", 2);
            dictionary["Shading"] = document.AddIndirectObject(shading);
            dictionary["Matrix"] = Matrix(place);
            var reference = document.AddIndirectObject(dictionary);
            return gradient.HasOneOpacity
                ? new OfdPaint(null, reference, alpha * gradient.First.Alpha)
                : new OfdPaint(null, reference, alpha, Mask(gradient, area, item.ToStream, canvas));
        }
        return new OfdPaint(OfdColor.Read(color, style.Resources), null, alpha);
    }

    private static PageBounds Visible(ContentCanvas canvas, ContentTransform toStream) =>
        toStream.TryInvert(out var inverse) ? canvas.VisibleArea.Through(inverse) : PageBounds.Empty;

    /// <summary>A graphics state in which a gradient shows as far as its colours are opaque.</summary>
    private PdfReference? Mask(OfdShading gradient, PageBounds area, ContentTransform toStream, ContentCanvas canvas)
    {
        if (canvas.VisibleArea.IsEmpty || gradient.Build(area, opacity: true) is not var (shading, transform))
            return null;
        var group = canvas.NewGroup();
        group.Concatenate(transform.Multiply(toStream));
        group.WriteRaw(group.Name("Shading", document.AddIndirectObject(shading)) + " sh");
        var mask = new PdfDictionary();
        mask.SetName("Type", "Mask");
        mask.SetName("S", "Luminosity");
        mask["G"] = group.ToGroup("DeviceGray");
        var state = new PdfDictionary();
        state["SMask"] = mask;
        return document.AddIndirectObject(state);
    }

    /// <summary>A repeated drawing as a tiling pattern; null when it has no size.</summary>
    private PdfReference? Tile(XElement pattern, Item item, ContentCanvas canvas, Frame frame)
    {
        double width = pattern.Number("Width", 0), height = pattern.Number("Height", 0);
        if (!(width > 0 && height > 0) || pattern.Child("CellContent") is not { } content)
            return null;
        var place = (pattern.Matrix("CTM") ?? ContentTransform.Identity).Multiply(pattern.Text("RelativeTo") == "Page" ? frame.Page : item.ToStream);
        if (!place.TryInvert(out _))
            return null;
        if (_tiles.TryGetValue((pattern, place), out var known))
            return known;

        double stepX = Math.Max(width, pattern.Number("XStep", width)), stepY = Math.Max(height, pattern.Number("YStep", height));
        var reflects = pattern.Text("ReflectMethod");
        int columns = reflects is "Column" or "RowAndColumn" ? 2 : 1, rows = reflects is "Row" or "RowAndColumn" ? 2 : 1;
        // A mirrored tile and its neighbour repeat together.
        var cell = new PageBounds(0, 0, stepX * (columns - 1) + width, stepY * (rows - 1) + height);
        var tile = canvas.NewTile(cell);
        _tileDepth++;
        for (var column = 0; column < columns; column++)
        {
            for (var row = 0; row < rows; row++)
            {
                var turn = new ContentTransform(column == 0 ? 1 : -1, 0, 0, row == 0 ? 1 : -1, column == 0 ? 0 : stepX + width, row == 0 ? 0 : stepY + height);
                tile.Save();
                Clip(tile, new PageBounds(0, 0, width, height), turn);
                DrawChildren(content, tile, new Frame(turn, turn, null, frame.Resources));
                tile.Restore();
            }
        }
        _tileDepth--;

        var stream = PdfStream.CreateCompressed(tile.Content);
        stream.SetName("Type", "Pattern");
        stream.SetInt("PatternType", 1);
        stream.SetInt("PaintType", 1);
        stream.SetInt("TilingType", 1);
        stream["BBox"] = PdfArray.FromRectangle(cell.Left, cell.Top, cell.Right, cell.Bottom);
        stream.SetNumber("XStep", stepX * columns);
        stream.SetNumber("YStep", stepY * rows);
        stream["Resources"] = tile.Resources;
        stream["Matrix"] = Matrix(place);
        return _tiles[(pattern, place)] = document.AddIndirectObject(stream);
    }

    // ── Around the objects ──────────────────────────────────────────────────

    private void AddLinks(Item item)
    {
        if (_tileDepth > 0 || item.Element.Child("Actions") is not { } actions || item.Own is not { Width: > 0, Height: > 0 } own)
            return;
        foreach (var action in actions.Children("Action").Where(a => a.Text("Event") is null or "CLICK"))
            Links.Add(new OfdLink(own.Through(item.ToStream), action));
    }

    /// <summary>Say in <paramref name="box"/>, in the stream's coordinates, what can't be shown there.</summary>
    public void Note(ContentCanvas canvas, PageBounds box, string text)
    {
        // A note is written with y down, in units of 1/96 inch.
        const double Unit = 0.75;
        if (_tileDepth > 0 || !(box.Width > 0 && box.Height > 0))
            return;
        canvas.Save();
        canvas.Concatenate(new ContentTransform(Unit, 0, 0, -Unit, box.Left, box.Bottom));
        PageNote.Draw(canvas, document, new PageBounds(0, 0, box.Width / Unit, box.Height / Unit), text);
        canvas.Restore();
    }

    private static PdfArray Matrix(ContentTransform m) => PdfArray.FromMatrix(m.A, m.B, m.C, m.D, m.E, m.F);

    private static double Scale(ContentTransform m) => Math.Sqrt(Math.Abs(m.A * m.D - m.B * m.C));

    /// <summary>Lengths grow by the same factor in every direction.</summary>
    private static bool IsEven(ContentTransform m)
    {
        double x = Math.Sqrt(m.A * m.A + m.B * m.B), y = Math.Sqrt(m.C * m.C + m.D * m.D), most = Math.Max(x, y);
        return Math.Abs(x - y) <= most * 0.001 && Math.Abs(m.A * m.C + m.B * m.D) <= most * most * 0.001;
    }

    private static double[] Through(double[] points, ContentTransform transform)
    {
        var moved = new double[points.Length];
        for (var i = 0; i + 1 < points.Length; i += 2)
        {
            var (x, y) = transform.TransformPoint(points[i], points[i + 1]);
            (moved[i], moved[i + 1]) = (Math.Round(x, 4), Math.Round(y, 4));
        }
        return moved;
    }
}
