using Excise.Authoring;
using Excise.Objects.Primitives;
using Excise.Rendering.Canvas;
using SkiaSharp;

namespace Excise.Rendering.Paper;

/// <summary>A picture's pixels as they go into the file, and the part of the picture they are.</summary>
internal readonly record struct EncodedPicture(PdfReference Image, SKRectI Part);

/// <summary>
/// Turns a picture into samples for the print file. Pixels nobody can see, because they are cropped or
/// something opaque lies on them, are blanked first, so that they do not get into the file.
/// </summary>
internal static class PaperPictureEncoder
{
    /// <summary>Null when nothing of the picture shows.</summary>
    /// <param name="covers">Opaque things drawn later, as paths in page pixels with their clips.</param>
    public static EncodedPicture? Encode(
        DrawnPdfWriter writer, SKImage image, SKMatrix toPage, PaperClip? clip, SKRect visible,
        IReadOnlyList<(SKPath Path, PaperClip? Clip)> covers)
    {
        var part = new SKRectI(0, 0, image.Width, image.Height);
        var hidden = HiddenPixels(image, toPage, clip, visible, covers);
        if (hidden != null)
        {
            part = Showing(hidden, image.Width, image.Height);
            if (part.IsEmpty)
                return null;
        }
        return new EncodedPicture(Encode(writer, image, part, hidden), part);
    }

    /// <summary>A part of a finished page.</summary>
    public static PdfReference EncodePart(DrawnPdfWriter writer, SKBitmap page, SKRectI part)
    {
        using var image = SKImage.FromBitmap(page);
        return Encode(writer, image, part, hidden: null);
    }

    private static bool[]? HiddenPixels(
        SKImage image, SKMatrix toPage, PaperClip? clip, SKRect visible,
        IReadOnlyList<(SKPath Path, PaperClip? Clip)> covers)
    {
        if (!toPage.TryInvert(out var toImage))
            return null;
        var whole = toPage.MapRect(new SKRect(0, 0, image.Width, image.Height));
        var isCropped = !SKRect.Inflate(visible, 1, 1).Contains(whole);
        for (var c = clip; c != null; c = c.Parent)
            isCropped |= !c.IsRect || !SKRect.Inflate(c.Bounds, 1, 1).Contains(whole);
        if (!isCropped && covers.Count == 0)
            return null;

        using var mask = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Alpha8, SKAlphaType.Premul));
        mask.Erase(SKColors.Black);
        using (var canvas = new SKCanvas(mask))
        using (var show = new SKPaint { BlendMode = SKBlendMode.Clear, IsAntialias = true })
        using (var hide = new SKPaint { Color = SKColors.Black, IsAntialias = true })
        {
            canvas.SetMatrix(toImage);
            canvas.Save();
            ClipTo(canvas, clip);
            canvas.DrawRect(visible, show);
            canvas.Restore();
            foreach (var (path, coverClip) in covers)
            {
                canvas.Save();
                ClipTo(canvas, coverClip);
                canvas.DrawPath(path, hide);
                canvas.Restore();
            }
        }

        // Only pixels surrounded by hidden ones: a reader smooths a picture across its neighbours.
        var values = mask.GetPixelSpan();
        int width = image.Width, height = image.Height, rowBytes = mask.RowBytes;
        var hidden = new bool[width * height];
        var any = false;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (values[(y * rowBytes) + x] != 255)
                    continue;
                var surrounded = true;
                for (var ny = Math.Max(0, y - 1); ny <= Math.Min(height - 1, y + 1) && surrounded; ny++)
                {
                    for (var nx = Math.Max(0, x - 1); nx <= Math.Min(width - 1, x + 1) && surrounded; nx++)
                        surrounded = values[(ny * rowBytes) + nx] == 255;
                }
                hidden[(y * width) + x] = surrounded;
                any |= surrounded;
            }
        }
        return any ? hidden : null;
    }

    public static void ClipTo(SKCanvas canvas, PaperClip? clip)
    {
        for (; clip != null; clip = clip.Parent)
            canvas.ClipPath(clip.Path, SKClipOperation.Intersect, true);
    }

    private static SKRectI Showing(bool[] hidden, int width, int height)
    {
        int left = width, top = height, right = 0, bottom = 0;
        for (var y = 0; y < height; y++)
        {
            var row = hidden.AsSpan(y * width, width);
            var first = row.IndexOf(false);
            if (first < 0)
                continue;
            left = Math.Min(left, first);
            right = Math.Max(right, row.LastIndexOf(false) + 1);
            top = Math.Min(top, y);
            bottom = y + 1;
        }
        return right > left ? new SKRectI(left, top, right, bottom) : SKRectI.Empty;
    }

    private static PdfReference Encode(DrawnPdfWriter writer, SKImage image, SKRectI part, bool[]? hidden)
    {
        int width = part.Width, height = part.Height;
        var row = new byte[width * 4];
        var rgb = new byte[checked(width * height * 3)];
        byte[]? alpha = image.IsOpaqueImage() ? null : new byte[width * height];
        var isGray = true;
        var isBilevel = true;
        var isOpaque = true;
        var info = new SKImageInfo(width, 1, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        unsafe
        {
            fixed (byte* pixels = row)
            {
                for (var y = 0; y < height; y++)
                {
                    if (!image.ReadPixels(info, (IntPtr)pixels, row.Length, part.Left, part.Top + y))
                        throw new PaperDrawingException("a picture whose pixels cannot be read");
                    for (var x = 0; x < width; x++)
                    {
                        byte r = row[x * 4], g = row[(x * 4) + 1], b = row[(x * 4) + 2], a = row[(x * 4) + 3];
                        if (hidden != null && hidden[((part.Top + y) * image.Width) + part.Left + x])
                            (r, g, b, a) = alpha == null ? ((byte)255, (byte)255, (byte)255, (byte)255) : default;
                        var i = (y * width) + x;
                        rgb[i * 3] = r;
                        rgb[(i * 3) + 1] = g;
                        rgb[(i * 3) + 2] = b;
                        if (alpha != null)
                            alpha[i] = a;
                        isOpaque &= a == 255;
                        isGray &= r == g && g == b;
                        isBilevel &= r is 0 or 255;
                    }
                }
            }
        }

        if (isOpaque)
            alpha = null;
        else if (alpha != null)
            BlankSeeThrough(rgb, alpha, width, height);
        if (!isGray)
            return writer.Image(rgb, width, height, DrawnImageFormat.Rgb, alpha);
        return isBilevel
            ? writer.Image(PackBits(rgb, width, height), width, height, DrawnImageFormat.Bilevel, alpha)
            : writer.Image(FirstOfEachThree(rgb), width, height, DrawnImageFormat.Gray, alpha);
    }

    // A masked pixel keeps its colour in the source, where a reader could dig it out. Beside visible
    // pixels it takes their colour, because readers smooth a picture's colours before they apply its mask.
    private static void BlankSeeThrough(byte[] rgb, byte[] alpha, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = (y * width) + x;
                if (alpha[i] != 0)
                    continue;
                int red = 0, green = 0, blue = 0, count = 0;
                for (var ny = Math.Max(0, y - 1); ny <= Math.Min(height - 1, y + 1); ny++)
                {
                    for (var nx = Math.Max(0, x - 1); nx <= Math.Min(width - 1, x + 1); nx++)
                    {
                        var n = (ny * width) + nx;
                        if (alpha[n] == 0)
                            continue;
                        red += rgb[n * 3];
                        green += rgb[(n * 3) + 1];
                        blue += rgb[(n * 3) + 2];
                        count++;
                    }
                }
                rgb[i * 3] = count == 0 ? (byte)255 : (byte)(red / count);
                rgb[(i * 3) + 1] = count == 0 ? (byte)255 : (byte)(green / count);
                rgb[(i * 3) + 2] = count == 0 ? (byte)255 : (byte)(blue / count);
            }
        }
    }

    private static bool IsOpaqueImage(this SKImage image) => image.AlphaType == SKAlphaType.Opaque;

    private static byte[] FirstOfEachThree(byte[] rgb)
    {
        var gray = new byte[rgb.Length / 3];
        for (var i = 0; i < gray.Length; i++)
            gray[i] = rgb[i * 3];
        return gray;
    }

    private static byte[] PackBits(byte[] rgb, int width, int height)
    {
        var rowBytes = (width + 7) / 8;
        var bits = new byte[rowBytes * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (rgb[((y * width) + x) * 3] != 0)
                    bits[(y * rowBytes) + (x >> 3)] |= (byte)(0x80 >> (x & 7));
            }
        }
        return bits;
    }
}
