using System;
using System.Buffers.Binary;

namespace Excise.Objects.Pictures;

/// <summary>
/// Steps through the marker segments of a JPEG (ISO/IEC 10918-1 Annex B), as a decoder does: stray bytes
/// between segments are passed over. Markers that stand alone (restarts, TEM) are not reported. It stops
/// after the end marker, or where the data is cut short or cannot be followed.
/// </summary>
internal ref struct JpegSegmentReader
{
    public const byte Eoi = 0xD9, Sos = 0xDA, App0 = 0xE0, App1 = 0xE1, App2 = 0xE2, App14 = 0xEE, App15 = 0xEF, Comment = 0xFE;

    private readonly ReadOnlySpan<byte> _jpeg;
    private int _next = 2;
    private bool _ended;

    public JpegSegmentReader(ReadOnlySpan<byte> jpeg)
    {
        _jpeg = jpeg;
        _ended = !IsJpeg(jpeg);
    }

    public static bool IsJpeg(ReadOnlySpan<byte> bytes) => bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]);

    /// <summary>The segment's marker, without its 0xFF.</summary>
    public byte Marker { get; private set; }

    /// <summary>Where the segment's 0xFF is.</summary>
    public int Start { get; private set; }

    /// <summary>Where the segment ends. The compressed data after a scan header is not in it.</summary>
    public int End { get; private set; }

    /// <summary>What follows the segment's length field.</summary>
    public readonly ReadOnlySpan<byte> Payload => Marker == Eoi ? default : _jpeg[(Start + 4)..End];

    /// <summary>A segment gives itself a length that none can have.</summary>
    public bool IsDamaged { get; private set; }

    /// <summary>A frame header (SOF), of any coding.</summary>
    public readonly bool IsFrameHeader => Marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC);

    /// <summary>Reads the next segment, past the compressed data of a scan.</summary>
    public bool Read()
    {
        if (Marker == Sos)
            SkipScan();

        while (!_ended)
        {
            var at = _next < _jpeg.Length ? _jpeg[_next..].IndexOf((byte)0xFF) : -1;
            if (at < 0 || _next + at + 1 >= _jpeg.Length)
                break;
            _next += at;
            var marker = _jpeg[_next + 1];
            if (marker == 0xFF) // a fill byte
            {
                _next++;
                continue;
            }
            if (marker is 0x00 or 0x01 or (>= 0xD0 and <= 0xD7))
            {
                _next += 2;
                continue;
            }

            var end = _next + 2;
            if (marker != Eoi)
            {
                if (_next + 4 > _jpeg.Length)
                    break;
                var length = BinaryPrimitives.ReadUInt16BigEndian(_jpeg[(_next + 2)..]);
                IsDamaged = length < 2;
                end += length;
                if (IsDamaged || end > _jpeg.Length)
                    break;
            }

            (Marker, Start, End) = (marker, _next, end);
            _next = end;
            _ended = marker == Eoi;
            return true;
        }

        _ended = true;
        return false;
    }

    /// <summary>
    /// Goes past the compressed data that follows a scan header, and gives where it ends: at a marker
    /// that is not a stuffed 0xFF or a restart.
    /// </summary>
    public int SkipScan()
    {
        while (_next + 1 < _jpeg.Length)
        {
            var at = _jpeg[_next..].IndexOf((byte)0xFF);
            if (at < 0 || _next + at + 1 >= _jpeg.Length)
                break;
            _next += at;
            if (_jpeg[_next + 1] is not (0x00 or 0xFF or (>= 0xD0 and <= 0xD7)))
                return _next;
            _next++;
        }
        return _next = _jpeg.Length;
    }

    /// <summary>
    /// Which way up the picture goes: the EXIF orientation, 1 to 8, or 1 when none is stated. 1 is as it is
    /// stored (TIFF 6.0, tag 274; the EXIF block is a small TIFF).
    /// </summary>
    public static int ReadOrientation(ReadOnlySpan<byte> jpeg)
    {
        const int orientation = 0x0112, unsignedShort = 3;
        var reader = new JpegSegmentReader(jpeg);
        while (reader.Read() && reader.Marker != Sos)
        {
            if (reader.Marker != App1 || !reader.Payload.StartsWith("Exif\0"u8) || reader.Payload.Length < 14)
                continue;

            var tiff = reader.Payload[6..];
            var isLittle = tiff.StartsWith("II"u8);
            if (!isLittle && !tiff.StartsWith("MM"u8))
                continue;
            var directory = Number(tiff[4..], 4, isLittle);
            if (directory > tiff.Length - 2)
                continue;
            var entries = tiff[(int)directory..];
            var count = Number(entries, 2, isLittle);
            entries = entries[2..];
            for (; count > 0 && entries.Length >= 12; count--, entries = entries[12..])
            {
                if (Number(entries, 2, isLittle) == orientation
                    && Number(entries[2..], 2, isLittle) == unsignedShort
                    && Number(entries[4..], 4, isLittle) == 1
                    && Number(entries[8..], 2, isLittle) is >= 1 and <= 8 and var value)
                    return (int)value;
            }
        }
        return 1;

        static uint Number(ReadOnlySpan<byte> bytes, int length, bool isLittle) => (length, isLittle) switch
        {
            (2, true) => BinaryPrimitives.ReadUInt16LittleEndian(bytes),
            (2, false) => BinaryPrimitives.ReadUInt16BigEndian(bytes),
            (_, true) => BinaryPrimitives.ReadUInt32LittleEndian(bytes),
            _ => BinaryPrimitives.ReadUInt32BigEndian(bytes),
        };
    }

    /// <summary>
    /// The pixels per inch, across and down, that the JFIF header states; null when there is none. It
    /// comes first in the file.
    /// </summary>
    public static (double X, double Y)? ReadDensity(ReadOnlySpan<byte> jpeg)
    {
        var reader = new JpegSegmentReader(jpeg);
        if (!reader.Read() || reader.Marker != App0 || !reader.Payload.StartsWith("JFIF\0"u8) || reader.Payload.Length < 12)
            return null;

        // "JFIF\0"(5) version(2) units(1) X(2) Y(2)
        var jfif = reader.Payload;
        var scale = jfif[7] switch
        {
            1 => 1,
            2 => 2.54,
            _ => 0, // only the pixels' proportions
        };
        double x = BinaryPrimitives.ReadUInt16BigEndian(jfif[8..]), y = BinaryPrimitives.ReadUInt16BigEndian(jfif[10..]);
        return scale > 0 && x > 0 && y > 0 ? (x * scale, y * scale) : null;
    }
}
