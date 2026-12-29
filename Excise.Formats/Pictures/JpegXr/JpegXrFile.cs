// Translated from Microsoft's jxrlib and changed for Excise. See LICENSE-jxrlib.md.

using System.Buffers.Binary;

namespace Excise.Formats.Pictures.JpegXr;

/// <summary>
/// The file around a JPEG XR picture: tags like a TIFF's, which say where the picture and its opacity are,
/// how it is turned and at which resolution.
/// </summary>
internal sealed class JpegXrFile
{
    private const ushort PixelFormat = 0xBC01, Transformation = 0xBC02;
    private const ushort WidthResolution = 0xBC82, HeightResolution = 0xBC83;
    private const ushort ImageOffset = 0xBCC0, AlphaOffset = 0xBCC2, AlphaByteCount = 0xBCC3;

    /// <summary>The start that most pixel formats share. The last byte tells them apart.</summary>
    private static ReadOnlySpan<byte> CommonFormat => [0x24, 0xC3, 0xDD, 0x6F, 0x03, 0x4E, 0xFE, 0x4B, 0xB1, 0x85, 0x3D, 0x77, 0x76, 0x8D, 0xC9];

    /// <summary>32bppPRGBA, which has an identifier of its own.</summary>
    private static ReadOnlySpan<byte> PremultipliedRgba => [0x50, 0xA6, 0xC4, 0x3C, 0x27, 0xA5, 0x37, 0x4D, 0xA9, 0x16, 0x31, 0x42, 0xC7, 0xEB, 0xED, 0xBA];

    private JpegXrFile(byte[] data) => Data = data;

    /// <summary>The whole file, with room after it for <see cref="JpegXrBitReader"/>.</summary>
    public byte[] Data { get; }

    public uint Image { get; private set; }

    /// <summary>Where the opacity is, if it is stored as a picture of its own.</summary>
    public uint? Alpha { get; private set; }

    public int Turn { get; private set; }
    public (double X, double Y)? Dpi { get; private set; }

    /// <summary>Whether the colours are already multiplied by the opacity.</summary>
    public bool IsPremultiplied { get; private set; }

    public static bool IsJpegXr(ReadOnlySpan<byte> file) => file.StartsWith((ReadOnlySpan<byte>)[(byte)'I', (byte)'I', 0xBC]);

    public static JpegXrFile Read(byte[] bytes)
    {
        if (!IsJpegXr(bytes) || bytes.Length < 8 || bytes[3] > 1)
            throw new InvalidDataException("This is not a JPEG XR picture.");
        var data = new byte[bytes.Length + JpegXrBitReader.Padding];
        bytes.CopyTo(data, 0);
        var file = new JpegXrFile(data);
        file.ReadTags(bytes);
        return file;
    }

    private void ReadTags(ReadOnlySpan<byte> bytes)
    {
        var directory = Slice(bytes, BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]), 2);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(directory);
        var entries = Slice(directory, 2, count * 12);
        float across = 0, down = 0;
        uint alpha = 0, alphaBytes = 0;
        for (; !entries.IsEmpty; entries = entries[12..])
        {
            var value = BinaryPrimitives.ReadUInt32LittleEndian(entries[8..]);
            switch (BinaryPrimitives.ReadUInt16LittleEndian(entries))
            {
                case PixelFormat:
                    var format = Slice(bytes, value, 16)[..16];
                    IsPremultiplied = format.SequenceEqual(PremultipliedRgba)
                        || (format.StartsWith(CommonFormat) && format[15] is 0x10 or 0x17 or 0x1A);
                    break;
                case Transformation:
                    Turn = (int)(value & 7);
                    break;
                case WidthResolution:
                    across = BitConverter.UInt32BitsToSingle(value);
                    break;
                case HeightResolution:
                    down = BitConverter.UInt32BitsToSingle(value);
                    break;
                case ImageOffset:
                    Image = value;
                    break;
                case AlphaOffset:
                    alpha = value;
                    break;
                case AlphaByteCount:
                    alphaBytes = value;
                    break;
            }
        }
        if (Image == 0)
            throw new InvalidDataException("The JPEG XR file names no picture.");
        if (alpha != 0 && alphaBytes != 0)
            Alpha = alpha;
        if (float.IsFinite(across) && float.IsFinite(down) && across > 0 && down > 0)
            Dpi = (across, down);
    }

    private static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> bytes, uint start, int length) =>
        start + (long)length <= bytes.Length
            ? bytes[(int)start..]
            : throw new InvalidDataException("The JPEG XR file is cut short.");

    private static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> bytes, int start, int length) =>
        start + (long)length <= bytes.Length
            ? bytes.Slice(start, length)
            : throw new InvalidDataException("The JPEG XR file is cut short.");
}
