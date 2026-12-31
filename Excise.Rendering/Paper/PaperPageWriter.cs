using System.Globalization;
using System.Text;
using Excise.Authoring;
using Excise.Objects.Primitives;
using Excise.Rendering.Canvas;
using SkiaSharp;

namespace Excise.Rendering.Paper;

/// <summary>Writes a <see cref="PaperPage"/> into the print file.</summary>
internal sealed class PaperPageWriter(DrawnPdfWriter writer, PaperPage page)
{
    private readonly Dictionary<(SKPath? Outline, string Text, float Size), DrawnGlyph> _glyphs = [];

    // Opaque things and where they are in drawing order, for blanking what they hide of a picture.
    private readonly List<(int Order, SKRect Bounds, SKPath Path, PaperClip? Clip)> _covers = [];
    private readonly Dictionary<PaperItem, int> _order = new(ReferenceEqualityComparer.Instance);

    public DrawnContent Write()
    {
        foreach (var item in PaperPage.Flatten(page.Items))
            _order[item] = _order.Count;
        foreach (var item in page.Items)
        {
            if (Opaque(item) is { } path)
                _covers.Add((_order[item], item.Bounds, path, item.Clip));
        }
        foreach (var area in page.PictureAreas)
        {
            _covers.Add((int.MaxValue, area, Rectangle(area), null));
        }

        var content = writer.NewContent();
        Write(content, page.Items);
        return content;
    }

    private SKPath Rectangle(SKRect area)
    {
        var path = page.Own(new SKPath());
        path.AddRect(area);
        return path;
    }

    private SKPath? Opaque(PaperItem item)
    {
        switch (item)
        {
            case PaperShape { Pen: null, Color.Alpha: 255 } shape:
                return shape.Path;
            case PaperPicture { Alpha: 255, Image.AlphaType: SKAlphaType.Opaque } picture:
                var outline = Rectangle(new SKRect(0, 0, picture.Image.Width, picture.Image.Height));
                outline.Transform(picture.ToPage);
                return outline;
            default:
                return null;
        }
    }

    private void Write(DrawnContent content, List<PaperItem> items)
    {
        PaperClip? clip = null;
        SKColor? fill = null, stroke = null;
        foreach (var item in items)
        {
            if (item.IsLeftOut)
                continue;
            if (!ReferenceEquals(item.Clip, clip))
            {
                if (clip != null)
                    content.Op("Q");
                clip = item.Clip;
                fill = stroke = null;
                if (clip != null)
                {
                    content.Op("q");
                    WriteClip(content, clip);
                }
            }

            switch (item)
            {
                case PaperGroup group:
                    var inner = writer.NewContent();
                    Write(inner, group.Items);
                    content.Op("q").Opacity(group.Alpha).Group(inner, page.Width, page.Height).Op("Q");
                    break;
                case PaperPicture picture:
                    WritePicture(content, picture);
                    break;
                case PaperShape { Pen: { } pen } line:
                    WithColor(line.Color, stroke: true, ref stroke, () =>
                    {
                        content.Number(pen.Width).Op("w");
                        content.Number((int)pen.Cap).Op("J");
                        content.Number((int)pen.Join).Op("j");
                        content.Number(pen.Miter).Op("M");
                        WritePath(content, line.Path);
                        content.Op("S");
                    });
                    break;
                case PaperShape shape:
                    WithColor(shape.Color, stroke: false, ref fill, () =>
                    {
                        WritePath(content, shape.Path);
                        content.Op(IsEvenOdd(shape.Path) ? "f*" : "f");
                    });
                    break;
                case PaperText text:
                    WithColor(text.Color, stroke: false, ref fill, () => WriteText(content, text));
                    break;
            }
        }
        if (clip != null)
            content.Op("Q");

        void WithColor(SKColor color, bool stroke, ref SKColor? current, Action write)
        {
            if (color.Alpha != 255)
            {
                content.Op("q").Paint(color.Red, color.Green, color.Blue, color.Alpha, stroke);
                write();
                content.Op("Q");
                return;
            }
            if (current != color)
                content.Paint(color.Red, color.Green, color.Blue, 255, stroke);
            current = color;
            write();
        }
    }

    private static void WriteClip(DrawnContent content, PaperClip clip)
    {
        if (clip.Parent != null)
            WriteClip(content, clip.Parent);
        WritePath(content, clip.Path);
        if (clip.Path.IsEmpty)
            content.Raw(new StringBuilder("0 0 0 0 re\n"));
        content.Op(IsEvenOdd(clip.Path) ? "W* n" : "W n");
    }

    private void WritePicture(DrawnContent content, PaperPicture picture)
    {
        var order = _order[picture];
        var covers = _covers
            .Where(cover => cover.Order > order && cover.Bounds.IntersectsWith(picture.Bounds))
            .Select(cover => (cover.Path, cover.Clip)).ToList();
        if (PaperPictureEncoder.Encode(writer, picture.Image, picture.ToPage, picture.Clip, picture.Bounds, covers) is not { } encoded)
            return;
        content.Op("q").Opacity(picture.Alpha);
        PlaceImage(content, encoded, picture.ToPage);
        content.Op("Q");
    }

    /// <summary>Place a picture of part of the finished page over it.</summary>
    /// <param name="content">The page being written.</param>
    /// <param name="writer">The file being written.</param>
    /// <param name="finished">The finished page, or as much of it as its pictures need.</param>
    /// <param name="area">The part to place, in page pixels.</param>
    /// <param name="corner">Where on the page <paramref name="finished"/> has its top left corner.</param>
    public static void WritePictureArea(
        DrawnContent content, DrawnPdfWriter writer, SKBitmap finished, SKRect area, SKPointI corner)
    {
        var part = new SKRectI(
            (int)area.Left - corner.X, (int)area.Top - corner.Y,
            Math.Min(finished.Width, (int)area.Right - corner.X), Math.Min(finished.Height, (int)area.Bottom - corner.Y));
        if (part.Width <= 0 || part.Height <= 0)
            return;
        content.Op("q");
        PlaceImage(
            content, new EncodedPicture(PaperPictureEncoder.EncodePart(writer, finished, part), part),
            SKMatrix.CreateTranslation(corner.X, corner.Y));
        content.Op("Q");
    }

    private static void PlaceImage(DrawnContent content, EncodedPicture picture, SKMatrix toPage)
    {
        // An image fills the unit square with its first row at the top (§8.9.5.1); the page counts down.
        var m = toPage
            .PreConcat(SKMatrix.CreateTranslation(picture.Part.Left, picture.Part.Bottom))
            .PreConcat(SKMatrix.CreateScale(picture.Part.Width, -picture.Part.Height));
        content.Matrix(m.ScaleX, m.SkewY, m.SkewX, m.ScaleY, m.TransX, m.TransY).Op("cm");
        content.Do(picture.Image);
    }

    private void WriteText(DrawnContent content, PaperText text)
    {
        content.Op("BT");
        var font = -1;
        var pen = double.NaN;
        (float Y, float Scale) line = default;
        var show = new StringBuilder();
        var codes = new StringBuilder();
        foreach (var glyph in text.Glyphs)
        {
            if (glyph.IsLeftOut)
                continue;
            var drawn = Glyph(glyph, text.FontSize);
            var (_, at, scale, _) = glyph.Placed;
            var unit = text.FontSize * scale;
            if (double.IsNaN(pen) || line != (at.Y, scale))
            {
                Show();
                var m = text.Matrix
                    .PreConcat(SKMatrix.CreateTranslation(at.X, at.Y))
                    .PreConcat(SKMatrix.CreateScale(unit, -text.FontSize));
                content.Matrix(m.ScaleX, m.SkewY, m.SkewX, m.ScaleY, m.TransX, m.TransY).Op("Tm");
                line = (at.Y, scale);
                pen = at.X;
            }
            if (drawn.Font != font)
            {
                Show();
                content.Font(font = drawn.Font);
            }

            var adjustment = Math.Round((pen - at.X) / unit * 1000, 1);
            if (adjustment != 0)
            {
                EndCodes();
                DrawnContent.AppendNumber(show, adjustment, 1);
                show.Append(' ');
            }
            codes.Append(CultureInfo.InvariantCulture, $"{drawn.Code:X2}");
            pen += (drawn.Advance - adjustment) / 1000 * unit;
        }
        Show();
        content.Op("ET");

        void EndCodes()
        {
            if (codes.Length > 0)
                show.Append('<').Append(codes).Append("> ");
            codes.Clear();
        }

        void Show()
        {
            EndCodes();
            if (show.Length > 0)
                content.Raw(new StringBuilder("[").Append(show).Append("] TJ\n"));
            show.Clear();
        }
    }

    private DrawnGlyph Glyph(PaperGlyph glyph, float size)
    {
        var key = (glyph.Outline, glyph.Placed.Text, glyph.Outline == null ? glyph.Advance / size : size);
        if (_glyphs.TryGetValue(key, out var known))
            return known;

        var scale = 1000 / size;
        var outline = new StringBuilder();
        var bounds = new PdfRectangle(0, 0, 0, 0);
        if (glyph.Outline is { } path)
        {
            AppendPath(outline, path, new SKMatrix(scale, 0, 0, 0, -scale, 0, 0, 0, 1), 1);
            outline.Append(IsEvenOdd(path) ? "f*" : "f");
            var box = path.TightBounds;
            bounds = new PdfRectangle(box.Left * scale, -box.Bottom * scale, box.Right * scale, -box.Top * scale);
        }
        return _glyphs[key] = writer.Glyph(outline.ToString(), glyph.Placed.Text, glyph.Advance * scale, bounds);
    }

    private static bool IsEvenOdd(SKPath path) => path.FillType is SKPathFillType.EvenOdd or SKPathFillType.InverseEvenOdd;

    private static void WritePath(DrawnContent content, SKPath path)
    {
        var operators = new StringBuilder();
        AppendPath(operators, path, SKMatrix.Identity, 2);
        content.Raw(operators);
    }

    private static void AppendPath(StringBuilder text, SKPath path, SKMatrix matrix, int decimals)
    {
        var points = new SKPoint[4];
        using var iterator = path.CreateRawIterator();
        while (true)
        {
            var verb = iterator.Next(points);
            switch (verb)
            {
                case SKPathVerb.Move:
                    Append("m", points[0]);
                    break;
                case SKPathVerb.Line:
                    Append("l", points[1]);
                    break;
                case SKPathVerb.Quad:
                    Quad(points[0], points[1], points[2]);
                    break;
                case SKPathVerb.Conic:
                    var quads = SKPath.ConvertConicToQuads(points[0], points[1], points[2], iterator.ConicWeight(), 2);
                    for (var i = 0; i + 2 < quads.Length; i += 2)
                        Quad(quads[i], quads[i + 1], quads[i + 2]);
                    break;
                case SKPathVerb.Cubic:
                    Append("c", points[1], points[2], points[3]);
                    break;
                case SKPathVerb.Close:
                    text.Append("h\n");
                    break;
                case SKPathVerb.Done:
                    return;
            }
        }

        void Quad(SKPoint start, SKPoint control, SKPoint end) => Append(
            "c",
            new SKPoint(start.X + ((control.X - start.X) * 2 / 3), start.Y + ((control.Y - start.Y) * 2 / 3)),
            new SKPoint(end.X + ((control.X - end.X) * 2 / 3), end.Y + ((control.Y - end.Y) * 2 / 3)),
            end);

        void Append(string op, params ReadOnlySpan<SKPoint> to)
        {
            foreach (var point in to)
            {
                var mapped = matrix.MapPoint(point);
                DrawnContent.AppendNumber(text, mapped.X, decimals);
                text.Append(' ');
                DrawnContent.AppendNumber(text, mapped.Y, decimals);
                text.Append(' ');
            }
            text.Append(op).Append('\n');
        }
    }
}
