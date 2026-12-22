using System;
using System.Buffers.Binary;

namespace Excise.App.Services;

/// <summary>
/// The resolution an image file states: a JPEG's JFIF header or a PNG's pHYs chunk (#2375). Skia
/// decodes the pixels and does not report it.
/// </summary>
internal static class ImageFileDensity
{
    /// <summary>Pixels per inch across and down; null when the file states none.</summary>
    public static (double X, double Y)? Read(ReadOnlySpan<byte> file)
    {
        if (file.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]))
            return ReadJfif(file);
        if (file.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]))
            return ReadPhys(file);
        return null;
    }

    // SOI, APP0: length(2) "JFIF\0"(5) version(2) units(1) X(2) Y(2). JFIF comes first in the file.
    private static (double, double)? ReadJfif(ReadOnlySpan<byte> file)
    {
        if (file.Length < 18 || file[2] != 0xFF || file[3] != 0xE0 || !file[6..].StartsWith("JFIF\0"u8))
            return null;
        double x = BinaryPrimitives.ReadUInt16BigEndian(file[14..]), y = BinaryPrimitives.ReadUInt16BigEndian(file[16..]);
        return file[13] switch
        {
            1 => (x, y),
            2 => (x * 2.54, y * 2.54),
            _ => null, // 0: only the pixels' proportions
        };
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
                return data[8] == 1 // per metre
                    ? (BinaryPrimitives.ReadUInt32BigEndian(data) * 0.0254, BinaryPrimitives.ReadUInt32BigEndian(data[4..]) * 0.0254)
                    : null;
            }
            pos += 12 + (int)length;
        }
        return null;
    }
}
