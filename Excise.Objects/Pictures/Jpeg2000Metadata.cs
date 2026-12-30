using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace Excise.Objects.Pictures;

/// <summary>
/// Drops what a JPEG 2000 picture carries beside its samples (#2610): XMP, EXIF, IPTC, labels, map
/// data, comments, further pictures, and anything after the picture. The compressed picture is copied
/// as it is. Works on a JP2 or JPX file and on a bare codestream.
/// </summary>
internal static class Jpeg2000Metadata
{
    /// <summary>
    /// The boxes a reader needs to draw the picture (ISO/IEC 15444-1 Annex I, 15444-2 Annex M). A box
    /// not named here is dropped, so an unknown one cannot carry data through.
    /// </summary>
    private static readonly HashSet<string> TopLevel = new(StringComparer.Ordinal)
        { "jP  ", "ftyp", "rreq", "jp2h", "jpch", "jplh", "jp2c" };

    private static readonly HashSet<string> Nested = new(StringComparer.Ordinal)
        { "ihdr", "bpcc", "colr", "pclr", "cmap", "cdef", "res ", "resc", "resd", "cgrp", "opct", "creg", "roid" };

    /// <summary>The boxes that hold other boxes.</summary>
    private static readonly HashSet<string> Containers = new(StringComparer.Ordinal)
        { "jp2h", "jpch", "jplh", "cgrp", "res " };

    private const byte Soc = 0x4F, Cme = 0x64, Sot = 0x90, Sod = 0x93, Eoc = 0xD9;

    /// <summary>The picture without its metadata, or null when it has none.</summary>
    /// <exception cref="ArgumentException">The picture's structure cannot be followed.</exception>
    public static byte[]? Strip(byte[] data)
    {
        var removed = false;
        var stripped = data.Length > 1 && data[0] == 0xFF && data[1] == Soc
            ? StripCodestream(data, ref removed)
            : StripFile(data, ref removed);
        return removed ? stripped : null;
    }

    private static byte[] StripFile(ReadOnlySpan<byte> data, ref bool removed)
    {
        using var output = new MemoryStream(data.Length);
        // PDF has no layers or animation in a JPEG 2000 picture (ISO 32000-2 §7.4.9): the first
        // codestream is the picture, and only the first box of each kind belongs to it.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pos = 0;
        while (pos < data.Length)
        {
            if (!TryReadBox(data[pos..], out var type, out var header, out var length))
            {
                // Bytes after the picture that are no box are not part of it.
                if (!seen.Contains("jp2c")) throw Malformed();
                removed |= !IsPadding(data[pos..]);
                break;
            }

            var payload = data.Slice(pos + header, length - header);
            if (!TopLevel.Contains(type) || !seen.Add(type))
                removed = true;
            else if (type == "jp2c")
                WriteBox(output, type, StripCodestream(payload, ref removed));
            else
                WriteBox(output, type, Containers.Contains(type) ? StripContainer(payload, ref removed) : payload);
            pos += length;
        }

        if (!seen.Contains("jp2c")) throw Malformed();
        return output.ToArray();
    }

    private static byte[] StripContainer(ReadOnlySpan<byte> data, ref bool removed)
    {
        using var output = new MemoryStream(data.Length);
        var pos = 0;
        while (pos < data.Length)
        {
            if (!TryReadBox(data[pos..], out var type, out var header, out var length))
                throw Malformed();
            var payload = data.Slice(pos + header, length - header);
            if (!Nested.Contains(type))
                removed = true;
            else
                WriteBox(output, type, Containers.Contains(type) ? StripContainer(payload, ref removed) : payload);
            pos += length;
        }
        return output.ToArray();
    }

    /// <summary>
    /// Blanks the comments of a codestream (15444-1 §A.9.2) and cuts what follows its end marker. A
    /// comment keeps its length, because tile lengths and the tables that index them count its bytes.
    /// </summary>
    private static byte[] StripCodestream(ReadOnlySpan<byte> data, ref bool removed)
    {
        if (data.Length < 2 || data[0] != 0xFF || data[1] != Soc)
            throw Malformed();

        var output = data.ToArray();
        var pos = 2;
        var tileEnd = 0L;
        // A codestream that is cut short is kept to its last byte: readers show what there is.
        while (pos + 2 <= data.Length)
        {
            if (data[pos] != 0xFF)
                throw Malformed();
            var marker = data[pos + 1];
            if (marker == Eoc)
            {
                removed |= !IsPadding(data[(pos + 2)..]);
                return output[..(pos + 2)];
            }
            if (marker == Sod)
            {
                pos = EndOfTileData(data, pos + 2, tileEnd);
                continue;
            }
            if (marker is >= 0x30 and <= 0x3F) // reserved, without a length
            {
                pos += 2;
                continue;
            }
            if (pos + 4 > data.Length)
                break;

            var length = BinaryPrimitives.ReadUInt16BigEndian(data[(pos + 2)..]);
            if (length < 2)
                throw Malformed();
            var end = Math.Min(pos + 2 + length, data.Length);
            if (marker == Sot && end >= pos + 10)
            {
                var tilePart = BinaryPrimitives.ReadUInt32BigEndian(data[(pos + 6)..]);
                tileEnd = tilePart == 0 ? 0 : pos + (long)tilePart;
            }
            if (marker == Cme && end > pos + 6)
            {
                var comment = output.AsSpan(pos + 6, end - pos - 6);
                removed |= comment.ContainsAnyExcept((byte)' ');
                comment.Fill((byte)' ');
            }
            pos = end;
        }
        return output;
    }

    /// <summary>
    /// Where a tile-part's data ends: where its header says, when a marker is there, else at the next
    /// tile-part or the end marker. Compressed data never contains 0xFF followed by more than 0x8F.
    /// </summary>
    private static int EndOfTileData(ReadOnlySpan<byte> data, int pos, long tileEnd)
    {
        if (tileEnd >= pos && (tileEnd == data.Length || (tileEnd < data.Length && IsTileEnd(data, (int)tileEnd))))
            return (int)tileEnd;
        while (pos < data.Length)
        {
            var next = data[pos..].IndexOf((byte)0xFF);
            if (next < 0) break;
            pos += next;
            if (IsTileEnd(data, pos)) return pos;
            pos++;
        }
        return data.Length;
    }

    private static bool IsTileEnd(ReadOnlySpan<byte> data, int pos)
        => pos + 1 < data.Length && data[pos] == 0xFF && data[pos + 1] is Sot or Eoc;

    /// <summary>
    /// Reads the box at the start of <paramref name="data"/>. A codestream that says it is longer than
    /// the file is cut short, and runs to the end of it.
    /// </summary>
    private static bool TryReadBox(ReadOnlySpan<byte> data, out string type, out int header, out int length)
    {
        (type, header, length) = ("", 8, 0);
        if (data.Length < 8) return false;

        type = System.Text.Encoding.Latin1.GetString(data.Slice(4, 4));
        ulong size = BinaryPrimitives.ReadUInt32BigEndian(data);
        if (size == 1)
        {
            if (data.Length < 16) return false;
            header = 16;
            size = BinaryPrimitives.ReadUInt64BigEndian(data[8..]);
        }
        else if (size == 0)
        {
            size = (ulong)data.Length;
        }

        if (size < (ulong)header) return false;
        if (size > (ulong)data.Length)
        {
            if (type != "jp2c") return false;
            size = (ulong)data.Length;
        }
        length = (int)size;
        return true;
    }

    private static void WriteBox(MemoryStream output, string type, ReadOnlySpan<byte> payload)
    {
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)(payload.Length + 8));
        System.Text.Encoding.Latin1.GetBytes(type, header[4..]);
        output.Write(header);
        output.Write(payload);
    }

    /// <summary>Padding after a picture is not metadata.</summary>
    private static bool IsPadding(ReadOnlySpan<byte> data) => !data.ContainsAnyExcept("\0\n\r "u8);

    private static ArgumentException Malformed() => new("The image is a malformed JPEG 2000 picture.");
}
