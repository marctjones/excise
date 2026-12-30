using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Unredact;

namespace Excise.Rendering.Verification;

/// <summary>Draws a page for <see cref="RecoveryScanOptions.DrawPage"/>.</summary>
internal static class ScanPictures
{
    /// <summary>Enough to tell the strokes of small print from a solid box.</summary>
    private const int Dpi = 100;

    /// <summary>A larger page is drawn smaller. A drawing sheet of 36 by 48 inches still fits.</summary>
    private const double MostPixels = 20_000_000;

    /// <summary>The page without comments and form fields, unturned.</summary>
    /// <exception cref="InvalidDataException">A picture of the page can't be decoded in full, so nobody can tell what it blacks out.</exception>
    public static ScanPicture Draw(PdfPage page, CancellationToken cancellationToken)
    {
        var area = page.EffectiveCropBox;
        var scale = Math.Min(Dpi / 72.0, Math.Sqrt(MostPixels / Math.Max(1, area.Width * area.Height)));
        var isMissing = false;
        var options = new RenderOptions
        {
            Scale = scale, Turn = (360 - page.Rotation) % 360, RenderAnnotations = false, PictureMissing = () => isMissing = true,
        };
        using var bitmap = new SkiaRenderer().RenderPage(page, options, cancellationToken);
        if (isMissing)
            throw new InvalidDataException("A picture of the page can't be decoded.");
        var gray = new byte[bitmap.Width * bitmap.Height];
        var rgba = bitmap.GetPixelSpan();
        for (var y = 0; y < bitmap.Height; y++)
        {
            var row = rgba.Slice(y * bitmap.RowBytes, bitmap.Width * 4);
            for (var x = 0; x < bitmap.Width; x++)
                gray[y * bitmap.Width + x] = (byte)((row[x * 4] * 77 + row[x * 4 + 1] * 150 + row[x * 4 + 2] * 29) >> 8);
        }
        return new ScanPicture(gray, bitmap.Width, bitmap.Height, scale, area);
    }
}
