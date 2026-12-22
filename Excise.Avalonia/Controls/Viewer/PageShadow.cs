using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Draws a soft shadow around the page inside it (#2548). A blurred <c>BoxShadow</c> is computed
/// again on every frame and made scrolling draw 2-3 times slower, so this one is a small picture
/// made once: its corners are copied and its edges stretched, eight image draws for each page.
/// </summary>
/// <remarks>
/// The shadow falls outside the control's bounds and takes no layout room or pointer input, so a
/// page sits exactly where it would without it. It stays inside the 12 px gap between pages.
/// </remarks>
internal sealed class PageShadow : Decorator, ICustomHitTest
{
    /// <summary>How far the shadow reaches from the edge it is cast by, and as far under it.</summary>
    private const int Blur = 8;
    private const int Corner = 2 * Blur;
    private const int PictureSize = 2 * Corner + 1;
    /// <summary>The light comes from above, so the shadow sits a little lower than the page.</summary>
    private const double Drop = 2;
    private const double Darkness = 0.45;

    private static WriteableBitmap? _picture;

    // The picture is not part of the page: a press beside the page goes where it went before.
    bool ICustomHitTest.HitTest(Point point) => false;

    public override void Render(DrawingContext context)
    {
        var shadow = new Rect(Bounds.Size).Translate(new Vector(0, Drop)).Inflate(Blur);
        var width = shadow.Width - 2 * Corner;
        var height = shadow.Height - 2 * Corner;
        if (width <= 0 || height <= 0)
            return;

        var picture = _picture ??= CreatePicture();
        ReadOnlySpan<(double From, double Size, double To, double ToSize)> columns =
        [
            (0, Corner, shadow.X, Corner),
            (Corner, 1, shadow.X + Corner, width),
            (Corner + 1, Corner, shadow.Right - Corner, Corner),
        ];
        ReadOnlySpan<(double From, double Size, double To, double ToSize)> rows =
        [
            (0, Corner, shadow.Y, Corner),
            (Corner, 1, shadow.Y + Corner, height),
            (Corner + 1, Corner, shadow.Bottom - Corner, Corner),
        ];

        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.LowQuality }))
        {
            for (var row = 0; row < 3; row++)
            {
                for (var column = 0; column < 3; column++)
                {
                    if (row == 1 && column == 1)
                        continue; // under the page
                    var (fromX, fromWidth, toX, toWidth) = columns[column];
                    var (fromY, fromHeight, toY, toHeight) = rows[row];
                    context.DrawImage(picture,
                        new Rect(fromX, fromY, fromWidth, fromHeight), new Rect(toX, toY, toWidth, toHeight));
                }
            }
        }
    }

    /// <summary>The shadow of a small square: black, with the softness in its alpha.</summary>
    private static WriteableBitmap CreatePicture()
    {
        // 0 at the outer edge, half at the page's edge, 1 where the page covers it.
        static double Coverage(int pixel)
        {
            var fromEdge = Math.Min(pixel, PictureSize - 1 - pixel) + 0.5;
            var t = Math.Min(1, fromEdge / Corner);
            return t * t * (3 - 2 * t);
        }

        var bitmap = new WriteableBitmap(
            new PixelSize(PictureSize, PictureSize), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var pixels = bitmap.Lock();
        for (var y = 0; y < PictureSize; y++)
        {
            for (var x = 0; x < PictureSize; x++)
            {
                var alpha = (int)Math.Round(255 * Darkness * Coverage(x) * Coverage(y));
                Marshal.WriteInt32(pixels.Address, y * pixels.RowBytes + x * 4, alpha << 24);
            }
        }
        return bitmap;
    }
}
