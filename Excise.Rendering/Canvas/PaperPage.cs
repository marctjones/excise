using SkiaSharp;

namespace Excise.Rendering.Canvas;

/// <summary>A clip, inside its parent's clip. Paths are in page pixels.</summary>
internal sealed record PaperClip(PaperClip? Parent, SKPath Path, SKRect Bounds)
{
    public bool IsRect { get; } = Path.IsRect;
}

/// <summary>Something drawn on a paper page. Bounds are the visible part's, in page pixels.</summary>
internal abstract class PaperItem
{
    public required PaperClip? Clip { get; init; }
    public required SKRect Bounds { get; init; }

    /// <summary>Marks a Type 3 glyph makes, which is text to the reader.</summary>
    public bool IsGlyphMark { get; init; }

    /// <summary>Hidden, or inside an area that goes in as a picture.</summary>
    public bool IsLeftOut { get; set; }
}

internal sealed class PaperShape : PaperItem
{
    public required SKPath Path { get; init; }
    public required SKColor Color { get; init; }

    /// <summary>Set for a line; null for a filled shape.</summary>
    public PaperPen? Pen { get; init; }
}

internal readonly record struct PaperPen(float Width, SKStrokeCap Cap, SKStrokeJoin Join, float Miter);

internal sealed class PaperText : PaperItem
{
    public required PaperGlyph[] Glyphs { get; init; }
    public required SKColor Color { get; init; }
    public required float FontSize { get; init; }
    public required SKMatrix Matrix { get; init; }
}

/// <summary>A glyph; <see cref="Outline"/> is at the origin in the text's own frame, null for a space.</summary>
internal sealed class PaperGlyph(PlacedGlyph placed, SKPath? outline, float advance, SKRect bounds)
{
    public PlacedGlyph Placed { get; } = placed;
    public SKPath? Outline { get; } = outline;
    public float Advance { get; } = advance;
    public SKRect Bounds { get; } = bounds;
    public bool IsLeftOut { get; set; }
}

internal sealed class PaperPicture : PaperItem
{
    public required SKImage Image { get; init; }

    /// <summary>From the picture's pixels to the page's.</summary>
    public required SKMatrix ToPage { get; init; }
    public required byte Alpha { get; init; }
}

/// <summary>Items composited together at one opacity (§11.6.6).</summary>
internal sealed class PaperGroup : PaperItem
{
    public List<PaperItem> Items { get; } = [];
    public required byte Alpha { get; init; }
    public required PaperGroup? Parent { get; init; }
}

/// <summary>
/// A page as finished shapes, collected by <see cref="PageCanvas"/> at the printer's resolution.
/// <see cref="PaperPageFilter"/> takes out what cannot be seen, and <see cref="PaperPageWriter"/> writes
/// the rest.
/// </summary>
internal sealed class PaperPage(float width, float height, int dpi, bool compositesInCmyk) : IDisposable
{
    /// <summary>For pictures of anything with edges.</summary>
    public const int MaxDpi = 600;

    /// <summary>For colour gradients. Their outlines are clipped as shapes.</summary>
    public const int SmoothDpi = 300;

    private readonly Dictionary<(IntPtr Face, float Size, ushort Id), (SKPath? Outline, float Advance)> _outlines = [];
    private readonly List<IDisposable> _owned = [];
    private PaperGroup? _group;

    public float Width { get; } = width;
    public float Height { get; } = height;
    public int Dpi { get; } = dpi;

    /// <summary>The page blends in DeviceCMYK, so anything see-through has colours only the renderer knows.</summary>
    public bool CompositesInCmyk { get; } = compositesInCmyk;

    /// <summary>A spot ink is on the page, so process ink may have to overprint it.</summary>
    public bool HasSpotInk { get; set; }

    /// <summary>A Type 3 glyph is being drawn.</summary>
    public bool IsDrawingGlyph { get; set; }

    public List<PaperItem> Items { get; } = [];

    /// <summary>Areas to replace by a picture of the finished page, in page pixels.</summary>
    public List<SKRect> PictureAreas { get; } = [];

    private SKRect Page => SKRect.Create(0, 0, Width, Height);

    public void NeedPicture(SKRect area)
    {
        var whole = WholePixels(area);
        if (!whole.IsEmpty)
            PictureAreas.Add(whole);
    }

    /// <summary>The whole pixels around an area, with one more for smoothed edges, on the page.</summary>
    public SKRect WholePixels(SKRect area)
    {
        var whole = new SKRect(
            Math.Max(0, MathF.Floor(area.Left) - 1), Math.Max(0, MathF.Floor(area.Top) - 1),
            Math.Min(MathF.Ceiling(Width), MathF.Ceiling(area.Right) + 1),
            Math.Min(MathF.Ceiling(Height), MathF.Ceiling(area.Bottom) + 1));
        return whole.Right > whole.Left && whole.Bottom > whole.Top ? whole : SKRect.Empty;
    }

    /// <summary>Whether anything collected so far touches this area.</summary>
    public bool HasInkIn(SKRect area) =>
        Flatten(Items).Any(item => item.Bounds.IntersectsWithInclusive(area)) ||
        PictureAreas.Any(picture => picture.IntersectsWithInclusive(area));

    public static IEnumerable<PaperItem> Flatten(IEnumerable<PaperItem> items)
    {
        foreach (var item in items)
        {
            if (item is not PaperGroup group)
            {
                yield return item;
                continue;
            }
            foreach (var inner in Flatten(group.Items))
                yield return inner;
        }
    }

    public PaperGroup BeginGroup(byte alpha)
    {
        var group = new PaperGroup { Alpha = alpha, Parent = _group, Clip = null, Bounds = Page };
        Add(group);
        return _group = group;
    }

    public void EndGroup(PaperGroup group) => _group = group.Parent;

    public PaperClip? Clip(PaperClip? parent, SKPath path, SKMatrix toPage)
    {
        var onPage = Own(new SKPath(path));
        onPage.Transform(toPage);
        var bounds = onPage.Bounds;
        // A rectangle around everything visible clips nothing.
        return onPage.IsRect && bounds.Contains(parent?.Bounds ?? Page)
            ? parent
            : new PaperClip(parent, onPage, SKRect.Intersect(bounds, parent?.Bounds ?? Page));
    }

    public void AddShape(SKPath path, SKPaint paint, SKMatrix toPage, PaperClip? clip, SKRect bounds)
    {
        var shape = Own(new SKPath());
        PaperPen? pen = null;
        if (paint.Style == SKPaintStyle.Stroke && paint.PathEffect == null && UniformScale(toPage) is { } scale)
        {
            shape.AddPath(path);
            // Zero is Skia's thinnest line, one pixel.
            pen = new PaperPen(Math.Max(1, paint.StrokeWidth * scale), paint.StrokeCap, paint.StrokeJoin, Math.Max(1, paint.StrokeMiter));
        }
        else if (paint.Style == SKPaintStyle.Fill || !paint.GetFillPath(path, shape))
        {
            shape.Reset();
            shape.AddPath(path);
            shape.FillType = path.FillType;
        }
        shape.Transform(toPage);
        Add(new PaperShape { Path = shape, Pen = pen, Color = paint.Color, Clip = clip, Bounds = bounds, IsGlyphMark = IsDrawingGlyph });
    }

    public void AddText(PlacedGlyph[] placed, SKFont font, SKColor color, SKMatrix toPage, PaperClip? clip, SKRect visible)
    {
        var glyphs = new PaperGlyph[placed.Length];
        var bounds = SKRect.Empty;
        for (var i = 0; i < placed.Length; i++)
        {
            var (outline, advance) = Outline(font, placed[i].Id);
            var at = placed[i].Position;
            var glyphBounds = SKRect.Empty;
            if (outline != null)
            {
                var box = outline.TightBounds;
                var scale = placed[i].HorizontalScale;
                glyphBounds = toPage.MapRect(new SKRect(
                    at.X + (box.Left * scale), at.Y + box.Top, at.X + (box.Right * scale), at.Y + box.Bottom));
                bounds = bounds.IsEmpty ? glyphBounds : SKRect.Union(bounds, glyphBounds);
            }
            glyphs[i] = new PaperGlyph(placed[i], outline, advance, glyphBounds)
            {
                IsLeftOut = outline != null && !glyphBounds.IntersectsWithInclusive(visible),
            };
        }
        if (glyphs.All(g => g.Outline == null || g.IsLeftOut))
            return;
        Add(new PaperText
        {
            Glyphs = glyphs, Color = color, FontSize = font.Size, Matrix = toPage, Clip = clip, Bounds = bounds,
            IsGlyphMark = IsDrawingGlyph,
        });
    }

    public void AddPicture(SKImage image, SKMatrix toPage, byte alpha, PaperClip? clip, SKRect bounds) =>
        Add(new PaperPicture
        {
            Image = Own(image), ToPage = toPage, Alpha = alpha, Clip = clip, Bounds = bounds, IsGlyphMark = IsDrawingGlyph,
        });

    public void Dispose()
    {
        foreach (var owned in _owned)
            owned.Dispose();
        _owned.Clear();
    }

    /// <summary>The scale of a matrix that turns and scales but does not stretch; otherwise null.</summary>
    private static float? UniformScale(SKMatrix m)
    {
        var x = MathF.Sqrt((m.ScaleX * m.ScaleX) + (m.SkewY * m.SkewY));
        var y = MathF.Sqrt((m.SkewX * m.SkewX) + (m.ScaleY * m.ScaleY));
        var slant = (m.ScaleX * m.SkewX) + (m.SkewY * m.ScaleY);
        return x > 0 && Math.Abs(x - y) <= 0.001f * x && Math.Abs(slant) <= 0.001f * x * x ? x : null;
    }

    private (SKPath? Outline, float Advance) Outline(SKFont font, ushort id)
    {
        var key = (font.Typeface.Handle, font.Size, id);
        if (_outlines.TryGetValue(key, out var known))
            return known;
        var outline = font.GetGlyphPath(id);
        if (outline is { IsEmpty: true })
        {
            outline.Dispose();
            outline = null;
        }
        if (outline != null)
            Own(outline);
        return _outlines[key] = (outline, font.GetGlyphWidths([id])[0]);
    }

    private void Add(PaperItem item) => (_group?.Items ?? Items).Add(item);

    /// <summary>Keep something as long as the page.</summary>
    public T Own<T>(T owned)
        where T : IDisposable
    {
        _owned.Add(owned);
        return owned;
    }
}
