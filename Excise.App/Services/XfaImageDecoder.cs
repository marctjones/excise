using Excise.Core.Graphics;
using Excise.Xfa;
using SkiaSharp;
using Excise.Formats.Pictures;

namespace Excise.App.Services;

/// <summary>
/// Decodes XFA form images that are not JPEG (#1575) with Excise's own readers: PNG, BMP, GIF and TIFF.
/// Any other format is refused (#2711).
/// </summary>
internal sealed class XfaImageDecoder : IXfaImageDecoder
{
    public static readonly XfaImageDecoder Instance = new();

    public (int Width, int Height)? ReadSize(byte[] bytes)
    {
        try
        {
            if (TiffFile.IsTiff(bytes))
                return new TiffFile(bytes).Size(0);
            return PixelFile.Open(bytes) is { } file ? (file.Width, file.Height) : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    public XfaDecodedImage? Decode(byte[] bytes)
    {
        try
        {
            if (TiffFile.IsTiff(bytes))
                return DecodeTiff(new TiffFile(bytes));
            return PixelFile.Open(bytes)?.Decode() is { } pixels
                ? new XfaDecodedImage(pixels.Width, pixels.Height, pixels.Rgb, pixels.Alpha)
                : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // One undecodable image must not fail the whole form's layout.
            return null;
        }
    }

    private static XfaDecodedImage? DecodeTiff(TiffFile tiff)
    {
        // A turned picture would be drawn on its side: left out and reported instead.
        if (tiff.Orientation(0) != SKEncodedOrigin.TopLeft)
            return null;
        var image = tiff.Image(0);
        return new XfaDecodedImage(image.Width, image.Height, [], null) { Image = image, Dpi = tiff.Density(0) };
    }
}
