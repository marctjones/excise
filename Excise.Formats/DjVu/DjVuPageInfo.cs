using System.Buffers.Binary;

namespace Excise.Formats.DjVu;

/// <summary>A page's size and resolution, from its INFO chunk (8.3.11).</summary>
/// <param name="Width">Pixels across, before turning the page.</param>
/// <param name="Height">Pixels down, before turning the page.</param>
/// <param name="Dpi">Dots per inch.</param>
/// <param name="Rotation">Degrees clockwise the page is turned to be read: 0, 90, 180 or 270.</param>
public sealed record DjVuPageInfo(int Width, int Height, int Dpi, int Rotation)
{
    private const int DefaultDpi = 300;

    internal static DjVuPageInfo Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
            throw new DjVuFormatException("A page of the DjVu file states no size.");
        var width = BinaryPrimitives.ReadUInt16BigEndian(data);
        var height = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
        if (width == 0 || height == 0)
            throw new DjVuFormatException("A page of the DjVu file is empty.");
        if ((long)width * height > DjVuLimits.MaskPixels)
            throw new DjVuFormatException("A page of the DjVu file has too many pixels.");

        // The fields after the size came with later versions. The resolution has its low byte first.
        var dpi = data.Length >= 8 ? BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) : DefaultDpi;
        var rotation = data.Length < 10 ? 0 : (data[9] & 7) switch
        {
            5 => 90,
            2 => 180,
            6 => 270,
            _ => 0,
        };
        return new DjVuPageInfo(width, height, dpi is >= 25 and <= 6000 ? dpi : DefaultDpi, rotation);
    }
}
