using Excise.Formats.DjVu.Color;
using Excise.Formats.DjVu.Mask;

namespace Excise.Formats.DjVu;

/// <summary>
/// Draws a page into one picture at its full resolution, as stored (not turned). Pages that keep a layer as JPEG
/// or fax data are drawn without it, because this project has no decoder for those.
/// </summary>
internal static class DjVuRaster
{
    public static ColorImage Draw(DjVuPage page)
    {
        var picture = Start(page.Info, page.DecodeBackground());

        if (page.DecodeMask() is not { } shapes)
            return picture;
        if (page.ReadPalette() is { } palette)
        {
            PaintShapes(picture, shapes, palette);
        }
        else if (page.DecodeForeground() is { } foreground)
        {
            Paint(picture, foreground, shapes.Draw());
        }
        else
        {
            foreach (var shape in shapes.Placed)
                PaintShape(picture, shape, default);
        }
        return picture;
    }

    /// <summary>A page whose shapes have a color each.</summary>
    public static ColorImage Draw(DjVuPageInfo page, ColorImage? background, ShapeImage shapes, DjVuPalette palette)
    {
        var picture = Start(page, background);
        PaintShapes(picture, shapes, palette);
        return picture;
    }

    private static ColorImage Start(DjVuPageInfo page, ColorImage? background)
    {
        var picture = new ColorImage(page.Width, page.Height, 3);
        if (background != null)
            Paint(picture, background, null);
        else
            Array.Fill(picture.Pixels, (byte)255);
        return picture;
    }

    private static void PaintShapes(ColorImage picture, ShapeImage shapes, DjVuPalette palette)
    {
        for (var i = 0; i < shapes.Placed.Count; i++)
            PaintShape(picture, shapes.Placed[i], palette.ColorOf(i));
    }

    private static void PaintShape(ColorImage picture, PlacedShape placed, (byte Red, byte Green, byte Blue) color)
    {
        var (shape, left, top) = placed;
        for (var y = Math.Max(0, -top); y < shape.Height && top + y < picture.Height; y++)
        {
            for (var x = Math.Max(0, -left); x < shape.Width && left + x < picture.Width; x++)
            {
                if (!shape[x, y])
                    continue;
                var at = 3 * (((top + y) * picture.Width) + left + x);
                (picture.Pixels[at], picture.Pixels[at + 1], picture.Pixels[at + 2]) = color;
            }
        }
    }

    /// <summary>Paints a layer, enlarged to the page's size by linear interpolation, where the mask allows it.</summary>
    private static void Paint(ColorImage picture, ColorImage layer, Bitmap? mask)
    {
        // A layer's size is the page's divided by a whole number and rounded up (10.3).
        var scale = Math.Max(1, (int)Math.Round((double)picture.Width / layer.Width));
        while (((picture.Width + scale - 1) / scale) > layer.Width || ((picture.Height + scale - 1) / scale) > layer.Height)
            scale++;
        for (var y = 0; y < picture.Height; y++)
        {
            // Layers line up with the page at the bottom left.
            var (y0, y1, fy) = Locate(picture.Height - 1 - y, scale, layer.Height);
            (y0, y1) = (layer.Height - 1 - y0, layer.Height - 1 - y1);
            for (var x = 0; x < picture.Width; x++)
            {
                if (mask != null && !(x < mask.Width && y < mask.Height && mask[x, y]))
                    continue;
                var (x0, x1, fx) = Locate(x, scale, layer.Width);
                for (var c = 0; c < 3; c++)
                {
                    var channel = layer.Channels == 3 ? c : 0;
                    double At(int column, int row) => layer.Pixels[(((row * layer.Width) + column) * layer.Channels) + channel];
                    var upper = At(x0, y0) + ((At(x1, y0) - At(x0, y0)) * fx);
                    var lower = At(x0, y1) + ((At(x1, y1) - At(x0, y1)) * fx);
                    picture.Pixels[(3 * ((y * picture.Width) + x)) + c] = (byte)Math.Round(upper + ((lower - upper) * fy));
                }
            }
        }
    }

    private static (int First, int Second, double Fraction) Locate(int pixel, int scale, int length)
    {
        var position = Math.Clamp(((pixel + 0.5) / scale) - 0.5, 0, length - 1);
        var first = (int)position;
        return (first, Math.Min(first + 1, length - 1), position - first);
    }
}
