using System;
using System.IO;

namespace Excise.Objects.Pictures;

/// <summary>
/// Drops what a JPEG carries beside its picture (#2375, #1689): EXIF with the camera and the place, XMP,
/// IPTC, comments, and anything after the picture, such as the video of a motion photo. The
/// compressed picture is copied byte for byte.
/// </summary>
internal static class JpegMetadata
{
    /// <summary>The JPEG without its metadata. Stray bytes between its segments go too.</summary>
    /// <exception cref="ArgumentException">The JPEG's segments cannot be followed, or none holds a picture.</exception>
    public static byte[] Strip(byte[] jpeg)
    {
        using var output = new MemoryStream(jpeg.Length);
        output.Write([0xFF, 0xD8]);
        var hasPicture = false;
        var reader = new JpegSegmentReader(jpeg);
        while (reader.Read())
        {
            var end = reader.End;
            if (reader.Marker == JpegSegmentReader.Sos)
            {
                hasPicture = true;
                end = reader.SkipScan();
            }
            if (Keep(reader.Marker, reader.Payload))
                output.Write(jpeg, reader.Start, end - reader.Start);
        }
        if (reader.IsDamaged || !hasPicture)
            throw new ArgumentException("The image is a malformed JPEG.");

        // Cut short: no end marker. Readers show what there is, so finish it as they would.
        if (reader.Marker != JpegSegmentReader.Eoi)
            output.Write([0xFF, JpegSegmentReader.Eoi]);
        return output.ToArray();
    }

    /// <summary>
    /// Decoding needs APP0 (JFIF) and APP14 (Adobe's colour transform); APP2 is kept when it is the
    /// colour profile. Every other APPn and the comments are metadata.
    /// </summary>
    private static bool Keep(byte marker, ReadOnlySpan<byte> data) => marker switch
    {
        JpegSegmentReader.App0 or JpegSegmentReader.App14 => true,
        JpegSegmentReader.App2 => data.StartsWith("ICC_PROFILE"u8),
        > JpegSegmentReader.App0 and <= JpegSegmentReader.App15 or JpegSegmentReader.Comment => false,
        _ => true,
    };
}
