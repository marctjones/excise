namespace Excise.Formats.Pictures;

/// <summary>A picture's pixels, from the top left, row by row.</summary>
/// <param name="Rgb">Three bytes a pixel. A pixel that doesn't show at all is black, whatever the file stores there.</param>
/// <param name="Alpha">One byte a pixel, 0 for transparent; null when every pixel is opaque.</param>
internal sealed record PicturePixels(int Width, int Height, byte[] Rgb, byte[]? Alpha);

/// <summary>
/// A PNG, BMP or GIF file, which Excise decodes itself. These files come from anywhere, so the header is
/// checked before any memory is asked for, and only <see cref="Decode"/> takes memory for the pixels.
/// </summary>
internal abstract class PixelFile
{
    /// <summary>The largest picture decoded, in pixels: four bytes for each are held at once.</summary>
    public const long MaxPixels = 100_000_000;

    public int Width { get; protected init; }
    public int Height { get; protected init; }

    /// <summary>The bytes start as one of these files.</summary>
    public static bool IsPixelFile(ReadOnlySpan<byte> file) => PngFile.IsPng(file) || BmpFile.IsBmp(file) || GifFile.IsGif(file);

    /// <summary>The file with its header read; null when it is another kind.</summary>
    /// <exception cref="InvalidDataException">It is one of these files, and its header is damaged.</exception>
    public static PixelFile? Open(byte[] file)
    {
        try
        {
            return PngFile.IsPng(file) ? new PngFile(file)
                : BmpFile.IsBmp(file) ? new BmpFile(file)
                : GifFile.IsGif(file) ? new GifFile(file)
                : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException("The picture's header is damaged.", ex);
        }
    }

    /// <summary>
    /// The pixels. A file that ends too early gives what it has, and the rest stays empty; one with data that can't be
    /// right is refused.
    /// </summary>
    /// <exception cref="InvalidDataException">The data is damaged, or there are more than <see cref="MaxPixels"/>.</exception>
    public PicturePixels Decode()
    {
        if ((long)Width * Height > MaxPixels)
            throw new InvalidDataException("The picture is too large.");
        try
        {
            return DecodePixels();
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException("The picture is damaged.", ex);
        }
    }

    protected abstract PicturePixels DecodePixels();

    /// <summary>The pixels of four bytes each, with the opacity last, as a picture.</summary>
    protected PicturePixels ToPixels(byte[] rgba)
    {
        var count = Width * Height;
        var rgb = new byte[count * 3];
        var alpha = new byte[count];
        var isOpaque = true;
        for (int i = 0, from = 0, to = 0; i < count; i++, from += 4, to += 3)
        {
            var a = rgba[from + 3];
            alpha[i] = a;
            isOpaque &= a == 255;
            // Nobody sees the colour of a transparent pixel, so it doesn't go into the PDF.
            if (a != 0)
                (rgb[to], rgb[to + 1], rgb[to + 2]) = (rgba[from], rgba[from + 1], rgba[from + 2]);
        }
        return new PicturePixels(Width, Height, rgb, isOpaque ? null : alpha);
    }
}
