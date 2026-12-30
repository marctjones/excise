using System.Xml.Linq;
using Excise.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Objects;
using Excise.Objects.Primitives;
using Excise.Formats.Pictures;
using Excise.Formats.Pictures.JpegXr;
using Excise.Formats.Shared;
using SkiaSharp;

namespace Excise.Formats.Xps;

/// <summary>Something on a page that a link or bookmark can go to, or that is a link, in PDF page coordinates.</summary>
internal readonly record struct XpsPlace(string Value, PageBounds Bounds);

/// <summary>
/// Draws the markup of XPS pages as PDF content. Text stays text with its own font, lines and curves stay
/// vectors, and pictures go in as they are.
/// </summary>
internal sealed class XpsPainter
{
    private readonly PdfDocument _document;
    private readonly ZipPackage _package;
    private readonly DrawingBudget _budget;
    private readonly XpsText _text;
    private readonly Dictionary<string, Picture> _pictures = new(StringComparer.OrdinalIgnoreCase);

    public XpsPainter(PdfDocument document, ZipPackage package, DrawingBudget budget)
    {
        (_document, _package, _budget) = (document, package, budget);
        _text = new XpsText(document, package, this);
    }

    /// <summary>The named elements of the page being drawn.</summary>
    public List<XpsPlace> Names { get; } = [];

    /// <summary>The links of the page being drawn.</summary>
    public List<XpsPlace> Links { get; } = [];

    /// <summary>Write the fonts, once every page is drawn.</summary>
    public void Finish() => _text.Finish();

    /// <summary>Draw everything on a FixedPage.</summary>
    public void DrawPage(XElement page, string part, ContentCanvas canvas) =>
        DrawChildren(page, XpsMarkup.Enter(page, new XpsScope(null, part), _package), canvas);

    private PageBounds DrawChildren(XElement parent, XpsScope scope, ContentCanvas canvas)
    {
        var bounds = PageBounds.Empty;
        foreach (var child in XpsMarkup.Children(parent))
        {
            if (child.Name.LocalName is "Canvas" or "Path" or "Glyphs")
                bounds = bounds.Union(DrawElement(child, scope, canvas));
        }
        return bounds;
    }

    /// <returns>Where the element is, in the coordinates around it.</returns>
    private PageBounds DrawElement(XElement element, XpsScope scope, ContentCanvas canvas)
    {
        _budget.CountElement();
        _budget.Enter();
        scope = XpsMarkup.Enter(element, scope, _package);
        var linksBefore = Links.Count;
        var transform = XpsGeometry.Transform(element, "RenderTransform", scope);
        var bounds = PageBounds.Empty;
        // A transform that flattens everything to a line shows nothing.
        if (transform.TryInvert(out _))
        {
            canvas.Save();
            canvas.Concatenate(transform);
            var clipValue = XpsMarkup.Property(element, "Clip", scope);
            var clip = XpsGeometry.Read(clipValue);
            if (clip != null)
                canvas.Clip(clip);
            // A clip with no area leaves nothing.
            if (clip != null || clipValue == null)
                bounds = DrawInside(element, scope, canvas);
            if (clip != null)
                bounds = bounds.Intersect(clip.Bounds);
            Register(element, bounds, canvas, linksBefore);
            canvas.Restore();
        }
        _budget.Leave();
        return bounds.Through(transform);
    }

    private PageBounds DrawInside(XElement element, XpsScope scope, ContentCanvas canvas)
    {
        var opacity = Math.Clamp(MarkupNumbers.Number(element, "Opacity", 1), 0, 1);
        var mask = XpsBrush.Read(XpsMarkup.Property(element, "OpacityMask", scope));
        if (mask is XpsSolidBrush solid)
            (opacity, mask) = (opacity * solid.Color.Alpha, null);

        // One fill or one run of text can carry its opacity itself. What overlaps has to become one first.
        var overlaps = element.Name.LocalName == "Canvas"
            || (element.Name.LocalName == "Path" && XpsMarkup.Property(element, "Stroke", scope) != null && XpsMarkup.Property(element, "Fill", scope) != null);
        if (mask == null && (opacity == 1 || !overlaps))
            return Draw(element, scope, canvas, opacity);

        var group = canvas.NewGroup();
        var bounds = Draw(element, scope, group, 1);
        if (opacity > 0 && !group.VisibleArea.IsEmpty)
        {
            canvas.SetOpacity(opacity);
            if (mask != null)
                SetMask(mask, canvas);
            canvas.WriteRaw(canvas.Name("XObject", group.ToGroup()) + " Do");
        }
        return bounds;
    }

    private PageBounds Draw(XElement element, XpsScope scope, ContentCanvas canvas, double opacity) => element.Name.LocalName switch
    {
        "Canvas" => DrawChildren(element, scope, canvas),
        "Path" => DrawPath(element, scope, canvas, opacity),
        _ => _text.Draw(element, scope, canvas, opacity),
    };

    /// <param name="element">What was drawn.</param>
    /// <param name="bounds">Where, in the canvas's coordinates.</param>
    /// <param name="canvas">What it was drawn on.</param>
    /// <param name="linkIndex">Below the links inside the element, which win over its own.</param>
    private void Register(XElement element, PageBounds bounds, ContentCanvas canvas, int linkIndex)
    {
        if (bounds.IsEmpty || canvas.ToPage is not { } toPage)
            return;
        var place = bounds.Through(toPage);
        if ((string?)element.Attribute("Name") is { Length: > 0 } name)
            Names.Add(new XpsPlace(name, place));
        if ((string?)element.Attribute("FixedPage.NavigateUri") is { Length: > 0 } uri)
            Links.Insert(linkIndex, new XpsPlace(uri, place));
    }

    // ── Paths ───────────────────────────────────────────────────────────────

    private PageBounds DrawPath(XElement element, XpsScope scope, ContentCanvas canvas, double opacity)
    {
        if (XpsGeometry.Read(XpsMarkup.Property(element, "Data", scope)) is not { } geometry)
            return PageBounds.Empty;
        if (XpsBrush.Read(XpsMarkup.Property(element, "Fill", scope)) is { } fill)
            Fill(geometry, fill, canvas, opacity);

        var bounds = geometry.Bounds;
        var thickness = Math.Abs(MarkupNumbers.Number(element, "StrokeThickness", 1));
        if (thickness > 0 && XpsBrush.Read(XpsMarkup.Property(element, "Stroke", scope)) is { } stroke)
        {
            bounds = bounds.Grow(thickness / 2);
            Paint(stroke, canvas, bounds, opacity, fills: false, strokes: true, target =>
            {
                SetPen(element, target, thickness);
                target.Outline(geometry);
                target.Write("S");
            });
        }
        return bounds;
    }

    private static void SetPen(XElement element, ContentCanvas canvas, double thickness)
    {
        canvas.Write("w", thickness);
        var dashes = MarkupNumbers.Dashes((string?)element.Attribute("StrokeDashArray"));
        // A PDF line has one kind of end. That of the dashes shows most, and triangles become round.
        canvas.Write("J", (string?)element.Attribute(dashes.Length > 0 ? "StrokeDashCap" : "StrokeStartLineCap") switch
        {
            "Round" or "Triangle" => 1,
            "Square" => 2,
            _ => 0,
        });
        canvas.Write("j", (string?)element.Attribute("StrokeLineJoin") switch { "Round" => 1, "Bevel" => 2, _ => 0 });
        canvas.Write("M", Math.Max(1, MarkupNumbers.Number(element, "StrokeMiterLimit", 10)));
        if (dashes.Length > 0)
        {
            var phase = MarkupNumbers.Number(element, "StrokeDashOffset", 0) * thickness;
            var length = dashes.Sum() * thickness;
            canvas.WriteRaw($"[{string.Join(' ', dashes.Select(d => ContentCanvas.Text(d * thickness)))}] {ContentCanvas.Text(((phase % length) + length) % length)} d");
        }
    }

    private void Fill(MarkupPath geometry, XpsBrush brush, ContentCanvas canvas, double opacity)
    {
        if (brush is XpsTileBrush tile && (tile.Mode == XpsTileMode.None || IsOneTile(tile, geometry.Bounds)))
        {
            // Drawn once, the picture is a picture on the page and not a pattern.
            canvas.Save();
            canvas.Clip(geometry);
            canvas.Concatenate(tile.Transform);
            DrawTile(tile, canvas, opacity);
            canvas.Restore();
            return;
        }
        Paint(brush, canvas, geometry.Bounds, opacity, fills: true, strokes: false, target =>
        {
            target.Path(geometry.Filled);
            target.Write(geometry.IsNonZero ? "f" : "f*");
        });
    }

    private static bool IsOneTile(XpsTileBrush tile, PageBounds shape) =>
        tile.Transform.TryInvert(out var inverse)
        && tile.Viewport.Grow(Math.Max(tile.Viewport.Width, tile.Viewport.Height) * 1e-3).Contains(shape.Through(inverse));

    // ── Brushes ─────────────────────────────────────────────────────────────

    /// <summary>Run <paramref name="draw"/> with <paramref name="brush"/> as its colour, unless that shows nothing.</summary>
    /// <param name="brush">What to paint with.</param>
    /// <param name="canvas">Where.</param>
    /// <param name="area">What is painted at most, in the current coordinates.</param>
    /// <param name="opacity">The element's own opacity.</param>
    /// <param name="fills">It fills.</param>
    /// <param name="strokes">It draws lines.</param>
    /// <param name="draw">Fills or strokes on the canvas it is given.</param>
    public void Paint(XpsBrush brush, ContentCanvas canvas, PageBounds area, double opacity, bool fills, bool strokes, Action<ContentCanvas> draw)
    {
        if (opacity <= 0)
            return;
        canvas.Save();
        if (brush is XpsGradientBrush { HasOneOpacity: false } fading)
        {
            // Drawn opaque, and shown as far as the gradient's own opacity goes.
            var group = canvas.NewGroup();
            Paint(fading.Opaque(), group, area, 1, fills, strokes, draw);
            if (!group.VisibleArea.IsEmpty)
            {
                SetMask(fading, canvas);
                canvas.SetOpacity(opacity);
                canvas.WriteRaw(canvas.Name("XObject", group.ToGroup()) + " Do");
            }
        }
        else if (brush is XpsGradientBrush { LeavesArea: true } cone)
        {
            // A PDF gradient paints nothing where no ring reaches, and XPS one colour (ECMA-388, 18.3.3).
            var alpha = opacity * cone.Stops[0].Color.Alpha;
            var target = alpha < 1 ? canvas.NewGroup() : canvas;
            Paint(new XpsSolidBrush(cone.Beyond with { Alpha = 1 }), target, area, 1, fills, strokes, draw);
            target.Save();
            if (SetPaint(cone.Opaque(), target, area, 1, fills, strokes))
                draw(target);
            target.Restore();
            if (target != canvas && !target.VisibleArea.IsEmpty)
            {
                canvas.SetOpacity(alpha);
                canvas.WriteRaw(canvas.Name("XObject", target.ToGroup()) + " Do");
            }
        }
        else if (SetPaint(brush, canvas, area, opacity, fills, strokes))
        {
            draw(canvas);
        }
        canvas.Restore();
    }

    /// <summary>Make <paramref name="brush"/> the colour of what is filled or stroked next; false when it shows nothing.</summary>
    private bool SetPaint(XpsBrush brush, ContentCanvas canvas, PageBounds area, double opacity, bool fills, bool strokes)
    {
        switch (brush)
        {
            case XpsSolidBrush { Color: var color }:
                opacity *= color.Alpha;
                if (opacity <= 0)
                    return false;
                canvas.SetOpacity(opacity);
                if (fills)
                    canvas.Write("rg", color.R, color.G, color.B);
                if (strokes)
                    canvas.Write("RG", color.R, color.G, color.B);
                return true;

            case XpsGradientBrush gradient:
                area = area.Intersect(canvas.VisibleArea);
                if (area.IsEmpty)
                    return false;
                opacity *= gradient.Stops[0].Color.Alpha;
                if (opacity <= 0)
                    return false;
                canvas.SetOpacity(opacity);
                var (shading, transform) = XpsShading.Build(gradient, area, opacity: false);
                var pattern = new PdfDictionary();
                pattern.SetName("Type", "Pattern");
                pattern.SetInt("PatternType", 2);
                pattern["Shading"] = _document.AddIndirectObject(shading);
                pattern["Matrix"] = Matrix(transform.Multiply(canvas.Transform));
                UsePattern(canvas, _document.AddIndirectObject(pattern), fills, strokes);
                return true;

            case XpsTileBrush tile when tile.Transform.TryInvert(out var inverse):
                canvas.SetOpacity(opacity);
                UsePattern(canvas, TilingPattern(tile, canvas, area.Through(inverse)), fills, strokes);
                return true;

            default:
                return false;
        }
    }

    private static PdfArray Matrix(ContentTransform m) => PdfArray.FromMatrix(m.A, m.B, m.C, m.D, m.E, m.F);

    private static void UsePattern(ContentCanvas canvas, PdfReference pattern, bool fills, bool strokes)
    {
        var name = canvas.Name("Pattern", pattern);
        if (fills)
            canvas.WriteRaw($"/Pattern cs {name} scn");
        if (strokes)
            canvas.WriteRaw($"/Pattern CS {name} SCN");
    }

    private PdfReference TilingPattern(XpsTileBrush brush, ContentCanvas canvas, PageBounds area)
    {
        var port = brush.Viewport;
        var flipsX = brush.Mode is XpsTileMode.FlipX or XpsTileMode.FlipXY;
        var flipsY = brush.Mode is XpsTileMode.FlipY or XpsTileMode.FlipXY;
        // A flipped tile and its neighbour repeat together.
        var cell = new PageBounds(port.Left, port.Top, port.Right + (flipsX ? port.Width : 0), port.Bottom + (flipsY ? port.Height : 0));
        var content = canvas.NewTile(cell);
        for (var column = 0; column <= (flipsX ? 1 : 0); column++)
        {
            for (var row = 0; row <= (flipsY ? 1 : 0); row++)
            {
                content.Save();
                content.Concatenate(new ContentTransform(column == 0 ? 1 : -1, 0, 0, row == 0 ? 1 : -1,
                    column == 0 ? 0 : 2 * port.Right, row == 0 ? 0 : 2 * port.Bottom));
                DrawTile(brush, content, 1);
                content.Restore();
            }
        }

        var pattern = PdfStream.CreateCompressed(content.Content);
        pattern.SetName("Type", "Pattern");
        pattern.SetInt("PatternType", 1);
        pattern.SetInt("PaintType", 1);
        pattern.SetInt("TilingType", 1);
        pattern["BBox"] = PdfArray.FromRectangle(cell.Left, cell.Top, cell.Right, cell.Bottom);
        // Shown once, the next one is beyond the shape.
        var reach = area.IsEmpty ? cell : cell.Union(area);
        pattern.SetNumber("XStep", brush.Mode == XpsTileMode.None ? 2 * reach.Width : cell.Width);
        pattern.SetNumber("YStep", brush.Mode == XpsTileMode.None ? 2 * reach.Height : cell.Height);
        pattern["Resources"] = content.Resources;
        pattern["Matrix"] = Matrix(brush.Transform.Multiply(canvas.Transform));
        return _document.AddIndirectObject(pattern);
    }

    /// <summary>Draw one tile in its viewport.</summary>
    private void DrawTile(XpsTileBrush brush, ContentCanvas canvas, double opacity)
    {
        opacity *= brush.Opacity;
        if (opacity <= 0)
            return;
        if (brush.Element.Name.LocalName == "ImageBrush")
        {
            DrawPicture(brush, canvas, opacity);
            return;
        }

        if (XpsMarkup.Property(brush.Element, "Visual", brush.Scope) is not { Element: { } visual } value
            || visual.Name.LocalName is not ("Canvas" or "Path" or "Glyphs"))
            return;
        canvas.Clip(brush.Viewport);
        canvas.Concatenate(brush.BoxToPort);
        if (opacity >= 1)
        {
            DrawElement(visual, value.Scope, canvas);
            return;
        }
        var group = canvas.NewGroup();
        DrawElement(visual, value.Scope, group);
        if (group.VisibleArea.IsEmpty)
            return;
        canvas.SetOpacity(opacity);
        canvas.WriteRaw(canvas.Name("XObject", group.ToGroup()) + " Do");
    }

    /// <summary>
    /// Draw next only as far as <paramref name="mask"/> is opaque. A gradient's opacity is shaded as gray;
    /// anything else is drawn, and its own opacity counts.
    /// </summary>
    private void SetMask(XpsBrush mask, ContentCanvas canvas)
    {
        var group = canvas.NewGroup();
        var area = group.VisibleArea;
        if (area.IsEmpty)
            return;
        var shades = mask is XpsGradientBrush;
        if (mask is XpsGradientBrush gradient)
        {
            if (gradient.LeavesArea)
            {
                group.Write("g", gradient.Beyond.Alpha);
                group.Path(MarkupPath.Rectangle(area).Filled);
                group.Write("f");
            }
            var (shading, transform) = XpsShading.Build(gradient, area, opacity: true);
            group.Concatenate(transform);
            group.WriteRaw(group.Name("Shading", _document.AddIndirectObject(shading)) + " sh");
        }
        else
        {
            Fill(MarkupPath.Rectangle(area), mask, group, 1);
        }

        var softMask = new PdfDictionary();
        softMask.SetName("Type", "Mask");
        softMask.SetName("S", shades ? "Luminosity" : "Alpha");
        softMask["G"] = group.ToGroup(shades ? "DeviceGray" : "DeviceRGB");
        var state = new PdfDictionary();
        state["SMask"] = softMask;
        canvas.SetState(state);
    }

    // ── Pictures ────────────────────────────────────────────────────────────

    private void DrawPicture(XpsTileBrush brush, ContentCanvas canvas, double opacity)
    {
        var picture = ReadPicture(brush);
        if (picture.Image == null)
        {
            PageNote.Draw(canvas, _document, brush.Viewport, picture.Problem);
            return;
        }
        // A whole picture needs no clip, which would show as a seam between turned tiles.
        if (!brush.Viewbox.Grow(0.01).Contains(new PageBounds(0, 0, picture.Width, picture.Height)))
            canvas.Clip(brush.Viewport);
        canvas.Concatenate(brush.BoxToPort);
        // An image fills the unit square with its first row at the top, where y is 1.
        canvas.Concatenate(new ContentTransform(picture.Width, 0, 0, -picture.Height, 0, picture.Height));
        canvas.SetOpacity(opacity);
        canvas.WriteRaw(canvas.Name("XObject", picture.Image) + " Do");
    }

    /// <summary>A picture in the PDF, with its size in XPS units of 1/96 inch; or no image, and why.</summary>
    private sealed record Picture(PdfReference? Image, double Width, double Height, string Problem)
    {
        public static Picture Unreadable { get; } = new(null, 0, 0, "Excise can't show this picture.");
    }

    private Picture ReadPicture(XpsTileBrush brush)
    {
        var source = ((string?)brush.Element.Attribute("ImageSource") ?? "").Trim();
        // {ColorConvertedBitmap picture profile}: the picture without its separate colour profile.
        const string Converted = "{ColorConvertedBitmap ";
        if (source.StartsWith(Converted, StringComparison.Ordinal))
            source = source[Converted.Length..].TrimStart().Split([' ', '}'], 2)[0];
        if (ZipPackage.Resolve(brush.Scope.Part, source) is not { } part)
            return Picture.Unreadable;
        if (_pictures.TryGetValue(part, out var known))
            return known;

        var result = Picture.Unreadable;
        try
        {
            var file = _package.Read(part);
            // The markup places the stored pixels, so a turn in the file's EXIF does not count.
            var (image, _, dpi) = JpegXrFile.IsJpegXr(file) ? ReadJpegXr(file) : ImagePages.ReadFirst(file, part);
            var (x, y) = dpi is { X: > 0, Y: > 0 } stated ? stated : (96, 96);
            result = new Picture(_document.GetOrAddDrawnImage(image), image.Width * 96 / x, image.Height * 96 / y, "");
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not PackageLimitException)
        {
            // Shown as a note in its place.
        }
        return _pictures[part] = result;
    }

    private (PdfImage Image, SKEncodedOrigin Origin, (double X, double Y)? Dpi) ReadJpegXr(byte[] file)
    {
        var picture = JpegXrPicture.Read(file, _budget.Cancellation);
        return (picture.ToImage(_document), SKEncodedOrigin.TopLeft, picture.Dpi);
    }
}
