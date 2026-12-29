using Avalonia;
using Avalonia.Media;
using Excise.Core.Document;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Excise.Formats.Pictures;

namespace Excise.App.Services;

/// <summary>
/// Makes a picture of a signature (#2587) from strokes, a typed name or an image file: ink on a
/// transparent background, cropped to the ink and no wider than <see cref="MaxWidth"/>.
/// </summary>
internal static class SignaturePictures
{
    /// <summary>Widest picture kept, in pixels: sharp in print at any size a signature has on a page.</summary>
    internal const int MaxWidth = 1200;

    /// <summary>Pen width, in the drawing area's own units.</summary>
    internal const double PenWidth = 2.5;

    private const string FontResource = "fonts/Caveat-Regular.ttf";
    private const float TypedSize = 200;

    /// <summary>Loaded on first use, so starting Excise never reads it.</summary>
    private static readonly Lazy<SKTypeface> Handwriting = new(() =>
    {
        using var stream = typeof(SignaturePictures).Assembly.GetManifestResourceStream(FontResource)
            ?? throw new InvalidOperationException($"{FontResource} is not in the application.");
        lock (Excise.Rendering.Fonts.FontManagerLock.Instance)
            return SKTypeface.FromStream(stream) ?? throw new InvalidOperationException($"{FontResource} is not a font.");
    });

    /// <summary>A drawn signature. Null when there is no stroke.</summary>
    public static DecodedStampImage? FromStrokes(IReadOnlyList<IReadOnlyList<Point>> strokes, Color ink)
    {
        var points = strokes.SelectMany(s => s).ToList();
        if (points.Count == 0)
            return null;

        var left = points.Min(p => p.X) - PenWidth;
        var top = points.Min(p => p.Y) - PenWidth;
        var width = points.Max(p => p.X) + PenWidth - left;
        var height = points.Max(p => p.Y) + PenWidth - top;
        // Four pixels to a unit, less for a stroke so wide or tall that it would be too large.
        var scale = Math.Min(4, MaxWidth / Math.Max(width, height));

        return Draw((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), canvas =>
        {
            canvas.Scale((float)scale);
            canvas.Translate((float)-left, (float)-top);
            using var pen = new SKPaint
            {
                Color = ToSkia(ink),
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = (float)PenWidth,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
            };
            foreach (var stroke in strokes)
            {
                using var path = SmoothPath(stroke);
                canvas.DrawPath(path, pen);
            }
        });
    }

    /// <summary>A curve through the middles of a stroke's points, so slow pointer sampling does not show as corners.</summary>
    private static SKPath SmoothPath(IReadOnlyList<Point> stroke)
    {
        var path = new SKPath();
        if (stroke.Count > 0)
        {
            path.MoveTo(ToSkia(stroke[0]));
            for (var i = 1; i < stroke.Count - 1; i++)
                path.QuadTo(ToSkia(stroke[i]), ToSkia(new Point((stroke[i].X + stroke[i + 1].X) / 2, (stroke[i].Y + stroke[i + 1].Y) / 2)));
            // A single press is a dot: a line of no length with round ends.
            path.LineTo(ToSkia(stroke[^1]));
        }
        return path;
    }

    /// <summary>A typed name in the bundled handwriting font. Null when it has no visible letter.</summary>
    public static DecodedStampImage? FromText(string text, Color ink)
    {
        text = text.Trim();
        if (text.Length == 0)
            return null;

        using var font = new SKFont(Handwriting.Value, TypedSize) { Edging = SKFontEdging.Antialias };
        var advance = font.MeasureText(text, out var bounds);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return null;
        // A long name is drawn smaller rather than into a picture too wide to keep.
        var scale = Math.Min(1, MaxWidth / Math.Max(advance, bounds.Width));
        const int margin = 4;
        var image = Draw(
            (int)Math.Ceiling(bounds.Width * scale) + 2 * margin,
            (int)Math.Ceiling(bounds.Height * scale) + 2 * margin,
            canvas =>
            {
                canvas.Translate(margin - bounds.Left * scale, margin - bounds.Top * scale);
                canvas.Scale(scale);
                using var paint = new SKPaint { Color = ToSkia(ink), IsAntialias = true };
                canvas.DrawText(text, 0, 0, SKTextAlign.Left, font, paint);
            });
        return image;
    }

    /// <summary>The letters of <paramref name="text"/> the handwriting font lacks, each once.</summary>
    public static IReadOnlyList<string> MissingLetters(string text) =>
        text.EnumerateRunes()
            .Where(r => !Rune.IsWhiteSpace(r) && Handwriting.Value.GetGlyph(r.Value) == 0)
            .Select(r => r.ToString())
            .Distinct()
            .ToList();

    /// <summary>A picture file, or null when it cannot be read or shows nothing.</summary>
    public static DecodedStampImage? FromFile(string path, bool removePaper)
    {
        if (!ImageStampDecoder.TryDecode(path, out var image))
            return null;
        if (removePaper && !image.HasTransparency)
            image = ImageStampDecoder.RemoveLightBackground(image, PaperCutoff(image));
        return CropToInk(image) is { } cropped ? LimitSize(cropped) : null;
    }

    /// <summary>
    /// How dark the paper can be and still go: a photo of white paper is grey at the corners, so the
    /// darkest corner decides, with a margin for grain.
    /// </summary>
    private static int PaperCutoff(DecodedStampImage image)
    {
        int Darkness(int x, int y)
        {
            var i = ((long)y * image.Width + x) * 3;
            return 255 - Math.Min(image.Rgb[i], Math.Min(image.Rgb[i + 1], image.Rgb[i + 2]));
        }
        var darkest = new[]
        {
            Darkness(0, 0), Darkness(image.Width - 1, 0),
            Darkness(0, image.Height - 1), Darkness(image.Width - 1, image.Height - 1),
        }.Max();
        // Darker than mid-grey is not paper.
        return darkest > 128 ? 28 : darkest + 28;
    }

    /// <summary>The part with ink on it, with a pixel of room. Null when every pixel is clear.</summary>
    internal static DecodedStampImage? CropToInk(DecodedStampImage image)
    {
        if (image.Alpha is not { } alpha)
            return image;

        int left = image.Width, top = image.Height, right = -1, bottom = -1;
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                // Fainter than this does not show and must not hold the edge out.
                if (alpha[(long)y * image.Width + x] < 16)
                    continue;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = y;
            }
        }
        if (right < 0)
            return null;

        left = Math.Max(0, left - 1);
        top = Math.Max(0, top - 1);
        var width = Math.Min(image.Width - 1, right + 1) - left + 1;
        var height = Math.Min(image.Height - 1, bottom + 1) - top + 1;
        var rgb = new byte[(long)width * height * 3];
        var cropped = new byte[(long)width * height];
        for (var y = 0; y < height; y++)
        {
            var from = (long)(top + y) * image.Width + left;
            Array.Copy(image.Rgb, from * 3, rgb, (long)y * width * 3, width * 3);
            Array.Copy(alpha, from, cropped, (long)y * width, width);
        }
        return new DecodedStampImage(rgb, cropped, width, height);
    }

    private static DecodedStampImage LimitSize(DecodedStampImage image)
    {
        var scale = (double)MaxWidth / Math.Max(image.Width, image.Height);
        if (scale >= 1)
            return image;
        using var bitmap = ToBitmap(image);
        using var smaller = bitmap.Resize(
            new SKImageInfo(Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale)), SKColorType.Rgba8888, SKAlphaType.Premul),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        return smaller == null ? image : FromBitmap(smaller);
    }

    /// <summary>The picture turned clockwise by a multiple of 90 degrees.</summary>
    internal static DecodedStampImage Turn(DecodedStampImage image, int degrees)
    {
        degrees = ((degrees % 360) + 360) % 360;
        if (degrees == 0)
            return image;
        var swap = degrees != 180;
        var (width, height) = swap ? (image.Height, image.Width) : (image.Width, image.Height);
        using var bitmap = ToBitmap(image);
        return Draw(width, height, canvas =>
        {
            canvas.Translate(width / 2f, height / 2f);
            canvas.RotateDegrees(degrees);
            canvas.DrawBitmap(bitmap, -image.Width / 2f, -image.Height / 2f);
        });
    }

    public static byte[] ToPng(DecodedStampImage image)
    {
        using var bitmap = ToBitmap(image);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>Something a view can show.</summary>
    public static IImage ToPreview(DecodedStampImage image) =>
        new global::Avalonia.Media.Imaging.Bitmap(new MemoryStream(ToPng(image)));

    /// <summary>A small page of its own as a picture, on a transparent background.</summary>
    public static IImage ToPreview(PdfPage page)
    {
        using var bitmap = new Excise.Rendering.SkiaRenderer().RenderPage(
            page, new Excise.Rendering.RenderOptions { BackgroundColor = SKColors.Transparent });
        return ToPreview(FromBitmap(bitmap));
    }

    private static DecodedStampImage Draw(int width, int height, Action<SKCanvas> draw)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(
            Math.Max(1, width), Math.Max(1, height), SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            draw(canvas);
        }
        return FromBitmap(bitmap);
    }

    private static DecodedStampImage FromBitmap(SKBitmap bitmap)
    {
        var (rgb, alpha) = PdfImagePixelConverter.Extract(bitmap);
        return new DecodedStampImage(rgb, alpha, bitmap.Width, bitmap.Height);
    }

    private static SKBitmap ToBitmap(DecodedStampImage image)
    {
        var pixels = new SKColor[(long)image.Width * image.Height];
        for (var i = 0; i < pixels.Length; i++)
            pixels[i] = new SKColor(image.Rgb[i * 3], image.Rgb[i * 3 + 1], image.Rgb[i * 3 + 2], image.Alpha?[i] ?? 255);
        return new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul))
        {
            Pixels = pixels,
        };
    }

    private static SKColor ToSkia(Color color) => new(color.R, color.G, color.B, color.A);

    private static SKPoint ToSkia(Point point) => new((float)point.X, (float)point.Y);
}
