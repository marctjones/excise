using Excise.Rendering.Canvas;
using SkiaSharp;

namespace Excise.Rendering.Paper;

/// <summary>
/// Takes out of a paper page what a reader of the page could not see (#2685), and settles which areas go
/// in as a picture of the finished page.
/// </summary>
/// <remarks>
/// Text is judged by looking: the page drawn with and without its text differs where text can be seen,
/// whatever hides it. A glyph that is not seen, or less than half, goes in as a picture of what shows.
/// Not taken out: the hidden part of a line drawing only partly covered, and a shape in the colour of
/// what is under it. <see cref="PaperPictureEncoder"/> blanks the hidden parts of pictures.
/// </remarks>
internal static class PaperPageFilter
{
    /// <summary>Enough to tell whether a glyph can be seen.</summary>
    public const int LookDpi = 150;

    // Summed over red, green and blue, out of 765.
    private const int VisibleDifference = 8;
    private const int InkAlpha = 32;
    private const int DarkText = 510;
    private const int MaxPictureAreas = 2000;
    private const long MaxComparisons = 20_000_000;

    /// <summary>
    /// Whether any text might be hidden, so that <see cref="HideUnseenText"/> has to look. Not on most
    /// pages: opaque, dark text that nothing else touches can be seen, and the two drawings that looking
    /// takes would be most of the page's time.
    /// </summary>
    public static bool MayHideText(PaperPage page)
    {
        var others = new List<SKRect>(page.PictureAreas);
        var glyphs = 0L;
        foreach (var item in page.Items)
        {
            if (item is PaperText { IsGlyphMark: false } run)
            {
                if (run.Color.Alpha != 255 || run.Color.Red + run.Color.Green + run.Color.Blue > DarkText)
                    return true;
                glyphs += run.Glyphs.Length;
            }
            else if (item.IsGlyphMark || (item is PaperGroup group && PaperPage.Flatten(group.Items).Any(inner => inner is PaperText || inner.IsGlyphMark)))
            {
                return true;
            }
            else
            {
                others.Add(item is PaperGroup ? SKRect.Create(0, 0, page.Width, page.Height) : item.Bounds);
            }
        }
        if (glyphs * others.Count > MaxComparisons)
            return true;

        var paper = SKRect.Create(0, 0, page.Width, page.Height);
        return page.Items.OfType<PaperText>().Any(run =>
        {
            var visible = paper;
            for (var clip = run.Clip; clip != null; clip = clip.Parent)
            {
                if (!clip.IsRect)
                    return true;
                visible = SKRect.Intersect(visible, clip.Bounds);
            }
            return run.Glyphs.Any(glyph => glyph.Outline != null && !IsClear(glyph.Bounds, visible, others));
        });
    }

    /// <summary>Inside its clip, and touched by no more than a thin line such as an underline.</summary>
    private static bool IsClear(SKRect glyph, SKRect visible, List<SKRect> others)
    {
        if (!visible.Contains(glyph))
            return false;
        float touched = 0;
        foreach (var other in others)
        {
            if (!other.IntersectsWith(glyph))
                continue;
            var shared = SKRect.Intersect(other, glyph);
            touched += shared.Width * shared.Height;
        }
        return touched <= glyph.Width * glyph.Height / 4;
    }

    /// <summary>Compare the page as drawn with the page without its text, both at the same size.</summary>
    public static void HideUnseenText(PaperPage page, SKBitmap drawn, SKBitmap withoutText)
    {
        var scale = drawn.Width / page.Width;
        using var ink = new SKBitmap(drawn.Width, drawn.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        ink.Erase(SKColors.Transparent);
        var text = PaperPage.Flatten(page.Items).Where(item => item is PaperText || item.IsGlyphMark).ToList();
        using (var canvas = new SKCanvas(ink))
        {
            canvas.Scale(scale);
            foreach (var item in text)
                DrawInk(canvas, item);
        }

        var look = new Look(drawn, withoutText, ink, scale);
        foreach (var item in text)
        {
            if (item is not PaperText run)
            {
                if (!look.CanSee(item.Bounds))
                    page.NeedPicture(item.Bounds);
                continue;
            }
            foreach (var glyph in run.Glyphs)
            {
                if (glyph is { Outline: not null, IsLeftOut: false } && !look.CanSee(glyph.Bounds))
                    page.NeedPicture(glyph.Bounds);
            }
        }
    }

    /// <summary>Leave out what is covered completely, and what an area's picture already shows.</summary>
    public static void LeaveOutHidden(PaperPage page)
    {
        LeaveOutCovered(page);
        MergePictureAreas(page);
        foreach (var item in PaperPage.Flatten(page.Items))
        {
            if (item is PaperText run)
            {
                foreach (var glyph in run.Glyphs)
                    glyph.IsLeftOut |= glyph.Outline != null && page.PictureAreas.Any(area => area.Contains(glyph.Bounds));
                LeaveOutLooseSpaces(run.Glyphs);
                item.IsLeftOut |= run.Glyphs.All(glyph => glyph.IsLeftOut);
            }
            else
            {
                item.IsLeftOut |= page.PictureAreas.Any(area => area.Contains(item.Bounds));
            }
        }
    }

    private readonly ref struct Look(SKBitmap drawn, SKBitmap withoutText, SKBitmap ink, float scale)
    {
        private readonly ReadOnlySpan<byte> _drawn = drawn.GetPixelSpan();
        private readonly ReadOnlySpan<byte> _without = withoutText.GetPixelSpan();
        private readonly ReadOnlySpan<byte> _ink = ink.GetPixelSpan();
        private readonly int _rowBytes = drawn.RowBytes;
        private readonly int _width = drawn.Width;
        private readonly int _height = drawn.Height;

        public bool CanSee(SKRect bounds)
        {
            var left = Math.Max(0, (int)(bounds.Left * scale));
            var top = Math.Max(0, (int)(bounds.Top * scale));
            var right = Math.Min(_width, (int)Math.Ceiling(bounds.Right * scale));
            var bottom = Math.Min(_height, (int)Math.Ceiling(bounds.Bottom * scale));
            int inked = 0, seen = 0;
            for (var y = top; y < bottom; y++)
            {
                for (var x = left; x < right; x++)
                {
                    var i = (y * _rowBytes) + (x * 4);
                    if (_ink[i + 3] >= InkAlpha)
                        inked++;
                    var difference = Math.Abs(_drawn[i] - _without[i]) + Math.Abs(_drawn[i + 1] - _without[i + 1]) +
                        Math.Abs(_drawn[i + 2] - _without[i + 2]);
                    if (difference > VisibleDifference)
                        seen++;
                }
            }
            return seen > 0 && seen * 2 >= inked;
        }
    }

    private static void DrawInk(SKCanvas canvas, PaperItem item)
    {
        canvas.Save();
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        switch (item)
        {
            case PaperText run:
                canvas.Concat(run.Matrix);
                foreach (var glyph in run.Glyphs.Where(g => g.Outline != null))
                {
                    canvas.Save();
                    canvas.Translate(glyph.Placed.Position.X, glyph.Placed.Position.Y);
                    canvas.Scale(glyph.Placed.HorizontalScale, 1);
                    canvas.DrawPath(glyph.Outline, paint);
                    canvas.Restore();
                }
                break;
            case PaperShape shape:
                if (shape.Pen is { } pen)
                {
                    paint.Style = SKPaintStyle.Stroke;
                    paint.StrokeWidth = pen.Width;
                }
                canvas.DrawPath(shape.Path, paint);
                break;
            case PaperPicture picture:
                canvas.Concat(picture.ToPage);
                canvas.DrawImage(picture.Image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                break;
        }
        canvas.Restore();
    }

    private static void LeaveOutCovered(PaperPage page)
    {
        // Last to first: a rectangle hides only what was drawn before it.
        var covers = new List<SKRect>();
        for (var i = page.Items.Count - 1; i >= 0; i--)
        {
            if (page.Items[i] is PaperGroup group)
            {
                foreach (var inner in PaperPage.Flatten(group.Items))
                    inner.IsLeftOut |= covers.Any(cover => cover.Contains(inner.Bounds));
                continue;
            }
            var item = page.Items[i];
            if (item is not PaperText && covers.Any(cover => cover.Contains(item.Bounds)))
                item.IsLeftOut = true;
            else if (SolidRectangle(item) is { } solid && !covers.Any(cover => cover.Contains(solid)))
                covers.Add(solid);
        }
    }

    // SKPath.IsRect is only true for sides along the axes.
    private static SKRect? SolidRectangle(PaperItem item)
    {
        if (item is not PaperShape { Pen: null, Color.Alpha: 255, Path.IsRect: true })
            return null;
        for (var clip = item.Clip; clip != null; clip = clip.Parent)
        {
            if (!clip.IsRect)
                return null;
        }
        return item.Bounds;
    }

    private static void LeaveOutLooseSpaces(PaperGlyph[] glyphs)
    {
        for (var i = 0; i < glyphs.Length; i++)
        {
            if (glyphs[i].Outline != null)
                continue;
            var before = glyphs.Take(i).LastOrDefault(g => g.Outline != null);
            var after = glyphs.Skip(i).FirstOrDefault(g => g.Outline != null);
            glyphs[i].IsLeftOut = before is { IsLeftOut: true } || after is { IsLeftOut: true } || (before == null && after == null);
        }
    }

    /// <summary>Join areas that overlap, and grow them until every glyph is all picture or all text.</summary>
    private static void MergePictureAreas(PaperPage page)
    {
        var areas = page.PictureAreas;
        if (areas.Count == 0)
            return;
        if (areas.Count > MaxPictureAreas)
        {
            areas.Clear();
            page.NeedPicture(SKRect.Create(0, 0, page.Width, page.Height));
            return;
        }

        var glyphs = PaperPage.Flatten(page.Items).OfType<PaperText>()
            .SelectMany(run => run.Glyphs).Where(g => g is { Outline: not null, IsLeftOut: false }).Select(g => g.Bounds).ToList();
        for (var changed = true; changed;)
        {
            changed = false;
            for (var i = 0; i < areas.Count; i++)
            {
                for (var j = areas.Count - 1; j > i; j--)
                {
                    if (!areas[i].IntersectsWith(areas[j]))
                        continue;
                    areas[i] = SKRect.Union(areas[i], areas[j]);
                    areas.RemoveAt(j);
                    changed = true;
                }
            }
            foreach (var glyph in glyphs)
            {
                for (var i = 0; i < areas.Count; i++)
                {
                    if (!areas[i].IntersectsWith(glyph) || areas[i].Contains(glyph))
                        continue;
                    var grown = page.WholePixels(SKRect.Union(areas[i], glyph));
                    if (grown == areas[i])
                        continue;
                    areas[i] = grown;
                    changed = true;
                }
            }
        }
    }
}
