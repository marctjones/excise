using System;
using System.Buffers.Binary;
using System.IO;

namespace Excise.Core.Graphics;

/// <summary>
/// Drops what a JPEG carries beside its picture (#2375, #1689): EXIF with the camera and the place, XMP,
/// IPTC, comments, and anything after the picture, such as the video of a motion photo. The
/// compressed picture is copied byte for byte.
/// </summary>
internal static class JpegMetadata
{
    private const byte Soi = 0xD8, Eoi = 0xD9, Sos = 0xDA, App0 = 0xE0, App2 = 0xE2, App14 = 0xEE, App15 = 0xEF, Comment = 0xFE;

    /// <summary>The JPEG without its metadata.</summary>
    /// <exception cref="ArgumentException">The JPEG's segments cannot be followed.</exception>
    public static byte[] Strip(byte[] jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != Soi)
            throw Malformed();

        using var output = new MemoryStream(jpeg.Length);
        output.Write(jpeg, 0, 2);
        var pos = 2;
        while (pos + 1 < jpeg.Length)
        {
            if (jpeg[pos] != 0xFF)
                throw Malformed();
            var marker = jpeg[pos + 1];
            if (marker == 0xFF) // fill byte
            {
                pos++;
                continue;
            }
            if (marker == Eoi)
            {
                output.Write(jpeg, pos, 2);
                return output.ToArray();
            }
            if (pos + 4 > jpeg.Length)
                break;

            var end = pos + 2 + BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(pos + 2));
            if (end > jpeg.Length)
                break;
            if (marker == Sos)
                end = EndOfScan(jpeg, end);
            if (Keep(marker, jpeg.AsSpan(pos + 4, Math.Max(0, end - pos - 4))))
                output.Write(jpeg, pos, end - pos);
            pos = end;
        }

        // Cut short: no end marker. Readers show what there is, so finish it as they would.
        output.Write([0xFF, Eoi]);
        return output.ToArray();
    }

    /// <summary>
    /// Decoding needs APP0 (JFIF) and APP14 (Adobe's colour transform); APP2 is kept when it is the
    /// colour profile. Every other APPn and the comments are metadata.
    /// </summary>
    private static bool Keep(byte marker, ReadOnlySpan<byte> data) => marker switch
    {
        App0 or App14 => true,
        App2 => data.StartsWith("ICC_PROFILE"u8),
        > App0 and <= App15 or Comment => false,
        _ => true,
    };

    /// <summary>Where the compressed data that starts at <paramref name="pos"/> ends: at a marker that is not a stuffed 0xFF or a restart.</summary>
    private static int EndOfScan(byte[] jpeg, int pos)
    {
        while (pos + 1 < jpeg.Length)
        {
            if (jpeg[pos] == 0xFF && jpeg[pos + 1] is not (0x00 or 0xFF or (>= 0xD0 and <= 0xD7)))
                return pos;
            pos++;
        }
        return jpeg.Length;
    }

    private static ArgumentException Malformed() => new("The image is a malformed JPEG.");
}
