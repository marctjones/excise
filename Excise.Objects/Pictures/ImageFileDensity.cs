using System.Buffers.Binary;

namespace Excise.Objects.Pictures;

/// <summary>
/// The resolution an image file states: a JPEG's JFIF header or a PNG's pHYs chunk (#2375). The decoders
/// give the pixels and do not report it.
/// </summary>
internal static class ImageFileDensity
{
    /// <summary>What turns pixels per metre into pixels per inch.</summary>
    public const double MetresInInch = 0.0254;

    /// <summary>Pixels per inch across and down; null when the file states none.</summary>
    public static (double X, double Y)? Read(ReadOnlySpan<byte> file)
    {
        if (JpegSegmentReader.IsJpeg(file))
            return JpegSegmentReader.ReadDensity(file);
        if (file.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]))
            return ReadPhys(file);
        return null;
    }

    private static (double, double)? ReadPhys(ReadOnlySpan<byte> file)
    {
        var pos = 8;
        while (pos + 12 <= file.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(file[pos..]);
            var type = file.Slice(pos + 4, 4);
            if (type.SequenceEqual("IDAT"u8) || length > int.MaxValue || pos + 12 + (long)length > file.Length)
                return null;
            if (type.SequenceEqual("pHYs"u8) && length == 9)
            {
                var data = file.Slice(pos + 8, 9);
                uint x = BinaryPrimitives.ReadUInt32BigEndian(data), y = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
                return data[8] == 1 && x > 0 && y > 0 ? (x * MetresInInch, y * MetresInInch) : null;
            }
            pos += 12 + (int)length;
        }
        return null;
    }
}
