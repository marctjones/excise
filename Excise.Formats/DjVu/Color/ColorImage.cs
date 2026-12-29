namespace Excise.Formats.DjVu.Color;

/// <summary>A decoded color layer: three bytes (red, green, blue) or one byte (gray) per pixel, rows from the top.</summary>
public sealed class ColorImage
{
    internal ColorImage(int width, int height, int channels)
    {
        Width = width;
        Height = height;
        Channels = channels;
        Pixels = new byte[(long)width * height * channels];
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>3 for color, 1 for gray.</summary>
    public int Channels { get; }

    public byte[] Pixels { get; }
}
