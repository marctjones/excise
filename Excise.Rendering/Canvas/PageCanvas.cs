using Excise.Rendering.PageContent;
using SkiaSharp;

namespace Excise.Rendering.Canvas;

/// <summary>One glyph as the renderer placed it, in the frame the text is drawn in (y downwards).</summary>
internal readonly record struct PlacedGlyph(ushort Id, SKPoint Position, float HorizontalScale, string Text);

/// <summary>
/// What <see cref="RenderContext"/> draws on. For the screen it hands every call to Skia. For paper it
/// collects the finished shapes in a <see cref="PaperPage"/>, which Excise's own code writes as a PDF
/// (#2374), and Skia only keeps the matrix and the clip.
/// </summary>
internal sealed class PageCanvas
{
    private readonly PaperPage? _page;
    private readonly Stack<(PaperClip? Clip, PaperGroup? Group)> _saved = new();
    private SKCanvas _canvas;
    private PaperClip? _clip;
    private bool _drawingPicture;

    public PageCanvas(SKCanvas canvas, PaperPage? page = null)
    {
        _canvas = canvas;
        _page = page;
    }

    /// <summary>Shapes are being collected for paper, and not drawn.</summary>
    public bool IsCollecting => _page != null && !_drawingPicture;

    /// <summary>The page being collected; only while <see cref="IsCollecting"/>.</summary>
    public PaperPage Page => _page!;

    public SKMatrix TotalMatrix => _canvas.TotalMatrix;
    public SKRectI DeviceClipBounds => _canvas.DeviceClipBounds;
    public SKRect LocalClipBounds => _canvas.LocalClipBounds;
    public bool IsClipRect => _canvas.IsClipRect;
    public int SaveCount => _canvas.SaveCount;

    public void Flush() => _canvas.Flush();

    #region State

    public int Save()
    {
        if (IsCollecting)
            _saved.Push((_clip, null));
        return _canvas.Save();
    }

    public int SaveLayer() => SaveLayer(null);

    public int SaveLayer(SKPaint? paint)
    {
        if (!IsCollecting)
            return _canvas.SaveLayer(paint);
        if (paint != null && !IsPlain(paint))
            throw new PaperDrawingException("a layer with special blending");
        _saved.Push((_clip, _page!.BeginGroup(paint?.Color.Alpha ?? 255)));
        return _canvas.Save();
    }

    public int SaveLayer(SKRect bounds, SKPaint? paint) =>
        IsCollecting ? SaveLayer(paint) : _canvas.SaveLayer(bounds, paint);

    public int SaveLayer(in SKCanvasSaveLayerRec layer) =>
        IsCollecting
            ? throw new PaperDrawingException("a layer that starts from its backdrop")
            : _canvas.SaveLayer(in layer);

    public void Restore()
    {
        _canvas.Restore();
        if (!IsCollecting || _saved.Count == 0)
            return;
        (_clip, var group) = _saved.Pop();
        if (group != null)
            _page!.EndGroup(group);
    }

    public void RestoreToCount(int count)
    {
        if (!IsCollecting)
        {
            _canvas.RestoreToCount(count);
            return;
        }
        while (_canvas.SaveCount > Math.Max(1, count))
            Restore();
    }

    public void Concat(in SKMatrix matrix) => _canvas.Concat(in matrix);
    public void SetMatrix(in SKMatrix matrix) => _canvas.SetMatrix(in matrix);
    public void ResetMatrix() => _canvas.ResetMatrix();
    public void Translate(float x, float y) => _canvas.Translate(x, y);
    public void Scale(float x, float y) => _canvas.Scale(x, y);
    public void Scale(float x, float y, float centreX, float centreY) => _canvas.Scale(x, y, centreX, centreY);
    public void RotateDegrees(float degrees, float centreX, float centreY) => _canvas.RotateDegrees(degrees, centreX, centreY);

    public void ClipRect(SKRect rect, SKClipOperation operation = SKClipOperation.Intersect, bool antialias = false)
    {
        if (IsCollecting)
        {
            using var path = new SKPath();
            path.AddRect(rect);
            Clip(path, operation);
        }
        _canvas.ClipRect(rect, operation, antialias);
    }

    public void ClipPath(SKPath path, SKClipOperation operation = SKClipOperation.Intersect, bool antialias = false)
    {
        if (IsCollecting)
            Clip(path, operation);
        _canvas.ClipPath(path, operation, antialias);
    }

    private void Clip(SKPath path, SKClipOperation operation)
    {
        if (operation != SKClipOperation.Intersect)
            throw new PaperDrawingException("a clip that cuts out");
        _clip = _page!.Clip(_clip, path, _canvas.TotalMatrix);
    }

    #endregion

    #region Shapes

    public void DrawPath(SKPath path, SKPaint paint)
    {
        if (!IsCollecting)
        {
            _canvas.DrawPath(path, paint);
            return;
        }

        if (IsOutOfSight(PaintBounds(path, paint), out var bounds) || paint.Color.Alpha == 0)
            return;
        if (!IsNormal(paint))
        {
            _page!.NeedPicture(bounds);
        }
        else if (paint.Shader != null || paint.ColorFilter != null || paint.ImageFilter != null || paint.MaskFilter != null)
        {
            DrawAsPicture(PaintBounds(path, paint), PaperPage.SmoothDpi, () =>
            {
                _canvas.DrawPath(path, paint);
                return true;
            });
        }
        else
        {
            _page!.AddShape(path, paint, _canvas.TotalMatrix, _clip, bounds);
        }
    }

    public void DrawRect(SKRect rect, SKPaint paint)
    {
        if (!IsCollecting)
        {
            _canvas.DrawRect(rect, paint);
            return;
        }
        Draw(path => path.AddRect(rect), paint);
    }

    public void DrawRoundRect(SKRect rect, float radiusX, float radiusY, SKPaint paint)
    {
        if (!IsCollecting)
        {
            _canvas.DrawRoundRect(rect, radiusX, radiusY, paint);
            return;
        }
        Draw(path => path.AddRoundRect(rect, radiusX, radiusY), paint);
    }

    public void DrawOval(SKRect rect, SKPaint paint)
    {
        if (!IsCollecting)
        {
            _canvas.DrawOval(rect, paint);
            return;
        }
        Draw(path => path.AddOval(rect), paint);
    }

    public void DrawLine(float x0, float y0, float x1, float y1, SKPaint paint)
    {
        if (!IsCollecting)
        {
            _canvas.DrawLine(x0, y0, x1, y1, paint);
            return;
        }
        // A line is always stroked, whatever the paint's style.
        using var stroke = paint.Clone();
        stroke.Style = SKPaintStyle.Stroke;
        Draw(path =>
        {
            path.MoveTo(x0, y0);
            path.LineTo(x1, y1);
        }, stroke);
    }

    public void DrawPoint(float x, float y, SKPaint paint)
    {
        if (!IsCollecting)
        {
            _canvas.DrawPoint(x, y, paint);
            return;
        }
        // A point is a dot the width of the pen: round with a round cap, else square.
        using var fill = paint.Clone();
        fill.Style = SKPaintStyle.Fill;
        var radius = paint.StrokeWidth / 2;
        Draw(path =>
        {
            if (paint.StrokeCap == SKStrokeCap.Round)
                path.AddCircle(x, y, radius);
            else
                path.AddRect(new SKRect(x - radius, y - radius, x + radius, y + radius));
        }, fill);
    }

    private void Draw(Action<SKPath> build, SKPaint paint)
    {
        using var path = new SKPath();
        build(path);
        DrawPath(path, paint);
    }

    #endregion

    #region Text

    public void DrawText(SKTextBlob text, float x, float y, SKPaint paint)
    {
        if (IsCollecting)
            throw new PaperDrawingException("glyphs without their text");
        _canvas.DrawText(text, x, y, paint);
    }

    public void DrawText(string text, float x, float y, SKFont font, SKPaint paint)
    {
        if (!IsCollecting)
        {
            _canvas.DrawText(text, x, y, font, paint);
            return;
        }

        if (paint.Style != SKPaintStyle.Fill)
        {
            using var outline = font.GetTextPath(text, new SKPoint(x, y));
            DrawPath(outline, paint);
            return;
        }
        DrawGlyphs(Place(text, font, x, y), font, paint);
    }

    /// <summary>The glyphs Skia draws for a string.</summary>
    public static PlacedGlyph[] Place(string text, SKFont font, float x = 0, float y = 0)
    {
        var ids = font.GetGlyphs(text);
        var positions = font.GetGlyphPositions(ids, new SKPoint(x, y));
        var characters = text.EnumerateRunes().Select(rune => rune.ToString()).ToArray();
        var glyphs = new PlacedGlyph[ids.Length];
        for (var i = 0; i < ids.Length; i++)
            glyphs[i] = new PlacedGlyph(ids[i], positions[i], 1, characters.Length == ids.Length ? characters[i] : "");
        return glyphs;
    }

    /// <summary>Collect filled text, glyph by glyph.</summary>
    public void DrawGlyphs(PlacedGlyph[] glyphs, SKFont font, SKPaint paint)
    {
        if (!IsNormal(paint))
        {
            using var outline = new SKPath();
            foreach (var glyph in glyphs)
            {
                using var shape = font.GetGlyphPath(glyph.Id);
                if (shape is not { IsEmpty: false })
                    continue;
                shape.Transform(new SKMatrix(glyph.HorizontalScale, 0, glyph.Position.X, 0, 1, glyph.Position.Y, 0, 0, 1));
                outline.AddPath(shape);
            }
            DrawPath(outline, paint);
            return;
        }

        if (!_canvas.DeviceClipBounds.IsEmpty && paint.Color.Alpha > 0)
            _page!.AddText(glyphs, font, paint.Color, _canvas.TotalMatrix, _clip, Clip());
        if (HasColourBitmaps(font.Typeface))
            DrawColourGlyphs(glyphs, font, paint);
    }

    private void DrawColourGlyphs(PlacedGlyph[] glyphs, SKFont font, SKPaint paint)
    {
        foreach (var glyph in glyphs)
        {
            using var shape = font.GetGlyphPath(glyph.Id);
            if (shape is { IsEmpty: false })
                continue;
            DrawColourGlyph(glyph, font, paint);
        }
    }

    private void DrawColourGlyph(PlacedGlyph glyph, SKFont font, SKPaint paint)
    {
        using var builder = new SKTextBlobBuilder();
        builder.AddRun([glyph.Id], font);
        using var blob = builder.Build();
        if (blob == null)
            return;
        var bounds = blob.Bounds;
        bounds.Offset(glyph.Position);
        DrawAsPicture(bounds, PaperPage.MaxDpi, () =>
        {
            _canvas.DrawText(blob, glyph.Position.X, glyph.Position.Y, paint);
            return true;
        });
    }

    private static bool HasColourBitmaps(SKTypeface? face) =>
        face != null && (face.GetTableSize(0x73626978) > 0 || face.GetTableSize(0x43424454) > 0); // sbix, CBDT

    #endregion

    #region Pictures

    public void DrawImage(SKImage image, SKRect dest, SKSamplingOptions sampling, SKPaint? paint = null)
    {
        if (IsCollecting)
            throw new PaperDrawingException("a picture outside DrawBitmap");
        _canvas.DrawImage(image, dest, sampling, paint);
    }

    public void DrawBitmap(SKBitmap bitmap, SKRect dest, SKPaint paint) => _canvas.DrawBitmap(bitmap, dest, paint);

    /// <summary>Collect a picture with its own pixels. <paramref name="bitmap"/> must be immutable.</summary>
    public void CollectBitmap(SKBitmap bitmap, SKRect dest, SKPaint? paint)
    {
        if (paint != null && !IsNormal(paint))
        {
            if (!IsOutOfSight(dest, out var area))
                _page!.NeedPicture(area);
            return;
        }
        var toDevice = _canvas.TotalMatrix
            .PreConcat(SKMatrix.CreateTranslation(dest.Left, dest.Top))
            .PreConcat(SKMatrix.CreateScale(dest.Width / bitmap.Width, dest.Height / bitmap.Height));
        if (!IsOutOfSight(dest, out var bounds))
            _page!.AddPicture(SKImage.FromBitmap(bitmap), toDevice, paint?.Color.Alpha ?? 255, _clip, bounds);
    }

    /// <summary>
    /// Draw something shapes cannot express, on its own and see-through where nothing is drawn, and
    /// collect the result as a picture. The caller must blend it normally. Nothing is collected when
    /// <paramref name="draw"/> returns false.
    /// </summary>
    public bool DrawAsPicture(SKRect localBounds, float dpi, Func<bool> draw)
    {
        if (IsOutOfSight(localBounds, out var bounds))
            return true;

        var area = _page!.WholePixels(bounds);
        if (area.IsEmpty)
            return true;
        var scale = Math.Min(1f, dpi / _page.Dpi);
        var width = Math.Max(1, (int)Math.Ceiling(area.Width * scale));
        var height = Math.Max(1, (int)Math.Ceiling(area.Height * scale));
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        bitmap.Erase(SKColors.Transparent);
        var toDevice = new SKMatrix(area.Width / width, 0, area.Left, 0, area.Height / height, area.Top, 0, 0, 1);

        var collecting = _canvas;
        using var canvas = new SKCanvas(bitmap);
        canvas.SetMatrix(toDevice.Invert().PreConcat(collecting.TotalMatrix));
        _canvas = canvas;
        _drawingPicture = true;
        try
        {
            if (!draw())
                return false;
        }
        finally
        {
            _canvas = collecting;
            _drawingPicture = false;
        }
        canvas.Flush();
        bitmap.SetImmutable();
        _page.AddPicture(SKImage.FromBitmap(bitmap), toDevice, 255, _clip, area);
        return true;
    }

    /// <summary>This area shows something that depends on what is under it: put in a picture of the finished page.</summary>
    public void NeedPicture(SKRect? localBounds)
    {
        if (!IsOutOfSight(localBounds ?? _canvas.LocalClipBounds, out var bounds))
            _page!.NeedPicture(bounds);
    }

    #endregion

    private SKRect Clip()
    {
        var clip = _canvas.DeviceClipBounds;
        return new SKRect(clip.Left, clip.Top, clip.Right, clip.Bottom);
    }

    private bool IsOutOfSight(SKRect localBounds, out SKRect deviceBounds)
    {
        deviceBounds = _canvas.TotalMatrix.MapRect(localBounds);
        var clip = Clip();
        if (deviceBounds.Left > clip.Right || deviceBounds.Right < clip.Left ||
            deviceBounds.Top > clip.Bottom || deviceBounds.Bottom < clip.Top || clip.IsEmpty)
        {
            return true;
        }
        deviceBounds = new SKRect(
            Math.Max(deviceBounds.Left, clip.Left), Math.Max(deviceBounds.Top, clip.Top),
            Math.Min(deviceBounds.Right, clip.Right), Math.Min(deviceBounds.Bottom, clip.Bottom));
        return false;
    }

    /// <summary>The area a paint can mark, with the reach of a stroke's joins and caps.</summary>
    public static SKRect PaintBounds(SKPath path, SKPaint paint)
    {
        var bounds = path.Bounds;
        if (paint.Style == SKPaintStyle.Fill)
            return bounds;
        var reach = paint.StrokeWidth / 2 * (paint.StrokeJoin == SKStrokeJoin.Miter ? Math.Max(1.5f, paint.StrokeMiter) : 1.5f);
        bounds.Inflate(reach + 0.01f, reach + 0.01f);
        return bounds;
    }

    private static bool IsNormal(SKPaint paint) => paint.BlendMode == SKBlendMode.SrcOver;

    private static bool IsPlain(SKPaint paint) =>
        IsNormal(paint) && paint.Shader == null && paint.ColorFilter == null && paint.ImageFilter == null;
}

/// <summary>A page draws something the paper code has no way to write; the page goes out as one picture.</summary>
internal sealed class PaperDrawingException(string what) : NotSupportedException($"The print file cannot hold {what}.");
