using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using Excise.Objects.Pictures;

namespace Excise.Formats.Pictures;

/// <summary>
/// The JPEG of TIFF 6.0 section 22 ("old-style", compression 6), which Technical Note 2 replaced (#2965).
/// The headers can be in a JPEG stream of their own, in the first strip, or missing, with only the tables
/// stated in tags; the strips then hold bare compressed data. Each strip or tile starts afresh, so each is
/// made into a JPEG of its own.
/// </summary>
internal sealed class OldStyleJpeg
{
    private const byte Dqt = 0xDB, Dht = 0xC4, Dri = 0xDD, BaselineFrame = 0xC0, ExtendedFrame = 0xC1;

    /// <summary>What a stream says before its compressed data; Data is where that starts, or -1.</summary>
    private sealed class Headers
    {
        public List<byte> Tables { get; } = [];
        public bool HasQuantization, HasHuffman;
        public byte[]? Restart, Scan, Frame;
        public byte FrameMarker;
        public int Data = -1;
    }

    private readonly Headers _shared;

    /// <param name="stream">The JPEG stream that JPEGInterchangeFormat points to; can be empty.</param>
    /// <param name="first">The first strip or tile, which can hold headers for all.</param>
    public OldStyleJpeg(ReadOnlySpan<byte> stream, ReadOnlySpan<byte> first)
    {
        _shared = new Headers();
        Read(stream, _shared);
        Read(first, _shared);
    }

    public bool HasQuantization => _shared.HasQuantization;
    public bool HasHuffman => _shared.HasHuffman;
    public bool HasFrame => _shared.Frame != null;

    /// <summary>Tables of 64 bytes, one for each component.</summary>
    public void AddQuantization(byte[][] tables)
    {
        for (var i = 0; i < tables.Length; i++)
            AddTable(Dqt, i, tables[i]);
        _shared.HasQuantization = true;
    }

    /// <summary>Tables of 16 counts and then the values, one for each component.</summary>
    public void AddHuffman(byte[][] dc, byte[][] ac)
    {
        for (var i = 0; i < dc.Length; i++)
            AddTable(Dht, i, dc[i]);
        for (var i = 0; i < ac.Length; i++)
            AddTable(Dht, 0x10 | i, ac[i]);
        _shared.HasHuffman = true;
    }

    private void AddTable(byte marker, int id, byte[] table) => AddSegment(_shared.Tables, marker, [(byte)id, .. table]);

    /// <summary>The frame of a file that has only tags. PDF readers take a baseline JPEG with two Huffman tables of a kind.</summary>
    /// <param name="table">Which table each component uses.</param>
    public void SetFrame(int across, int down, int[] table)
    {
        var frame = new List<byte> { 8, 0, 0, 0, 0, (byte)table.Length };
        var scan = new List<byte> { (byte)table.Length };
        for (var i = 0; i < table.Length; i++)
        {
            frame.AddRange([(byte)(i + 1), i == 0 ? (byte)(across << 4 | down) : (byte)0x11, (byte)table[i]]);
            scan.AddRange([(byte)(i + 1), (byte)(table[i] << 4 | table[i])]);
        }
        scan.AddRange([0, 63, 0]);
        _shared.Frame = [.. frame];
        _shared.FrameMarker = Array.Exists(table, id => id > 1) ? ExtendedFrame : BaselineFrame;
        _shared.Scan ??= [.. scan];
    }

    public void SetRestartInterval(int blocks) => _shared.Restart ??= [(byte)(blocks >> 8), (byte)blocks];

    /// <summary>One strip or tile as a JPEG.</summary>
    /// <exception cref="InvalidDataException">The headers or the data are missing.</exception>
    public byte[] Whole(ReadOnlySpan<byte> piece, int width, int height, bool isTile)
    {
        var own = new Headers();
        Read(piece, own);
        if (own.Data >= 0)
            piece = piece[own.Data..];
        else if (HasMarker(piece))
            throw Incomplete();

        var frame = (byte[]?)(own.Frame ?? _shared.Frame)?.Clone();
        if (frame is not { Length: >= 6 } || (own.Scan ?? _shared.Scan) is not { } scan
            || !(own.HasQuantization || _shared.HasQuantization) || !(own.HasHuffman || _shared.HasHuffman))
            throw Incomplete();

        // A frame for the whole page is cut to this strip. The width decides how the blocks are laid out,
        // so one that is rounded up stays.
        int statedHeight = BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(1)), statedWidth = BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(3));
        if (own.Frame != null && statedHeight > 0)
            height = Math.Min(height, statedHeight);
        if (own.Frame != null || !isTile)
            width = Math.Max(own.Frame != null ? 1 : width, statedWidth);
        if (width > ushort.MaxValue || height > ushort.MaxValue)
            throw Incomplete();
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(1), (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(3), (ushort)width);

        var jpeg = new List<byte>(piece.Length + _shared.Tables.Count + 256) { 0xFF, 0xD8 };
        jpeg.AddRange(_shared.Tables);
        jpeg.AddRange(own.Tables);
        if ((own.Restart ?? _shared.Restart) is { } restart)
            AddSegment(jpeg, Dri, restart);
        AddSegment(jpeg, own.Frame != null ? own.FrameMarker : _shared.FrameMarker, frame);
        AddSegment(jpeg, JpegSegmentReader.Sos, scan);
        AddData(jpeg, piece);
        jpeg.AddRange([0xFF, JpegSegmentReader.Eoi]);
        return [.. jpeg];
    }

    /// <summary>The compressed data. Restart markers can count on from the strip before; a JPEG counts from 0.</summary>
    private static void AddData(List<byte> jpeg, ReadOnlySpan<byte> data)
    {
        if (data is [0xFF, >= 0xD0 and <= 0xD7, ..])
            data = data[2..];
        var start = jpeg.Count;
        jpeg.AddRange(data);
        var restarts = 0;
        for (var i = start; i + 1 < jpeg.Count; i++)
        {
            if (jpeg[i] != 0xFF)
                continue;
            if (jpeg[i + 1] is >= 0xD0 and <= 0xD7)
                jpeg[i + 1] = (byte)(0xD0 + restarts++ % 8);
            else if (jpeg[i + 1] is not (0 or 0xFF))
                break; // the end, or the next scan of several
        }
    }

    private static void Read(ReadOnlySpan<byte> bytes, Headers into)
    {
        if (!HasMarker(bytes))
            return;
        var added = JpegSegmentReader.IsJpeg(bytes) ? 0 : 2;
        var reader = new JpegSegmentReader(added == 0 ? bytes : [0xFF, 0xD8, .. bytes]);
        while (reader.Read() && reader.Marker != JpegSegmentReader.Eoi)
        {
            if (reader.IsFrameHeader)
            {
                (into.Frame, into.FrameMarker) = (reader.Payload.ToArray(), reader.Marker);
                continue;
            }
            switch (reader.Marker)
            {
                case Dqt or Dht:
                    AddSegment(into.Tables, reader.Marker, reader.Payload);
                    into.HasQuantization |= reader.Marker == Dqt;
                    into.HasHuffman |= reader.Marker == Dht;
                    break;
                case Dri when reader.Payload.Length == 2:
                    into.Restart = reader.Payload.ToArray();
                    break;
                case JpegSegmentReader.Sos:
                    into.Scan = reader.Payload.ToArray();
                    into.Data = reader.End - added;
                    return;
            }
        }
    }

    /// <summary>Starts with a marker other than a restart, so not with compressed data.</summary>
    private static bool HasMarker(ReadOnlySpan<byte> bytes) => bytes is [0xFF, >= 0xC0 and not (>= 0xD0 and <= 0xD7), ..];

    private static void AddSegment(List<byte> to, byte marker, ReadOnlySpan<byte> payload)
    {
        to.AddRange([0xFF, marker, (byte)((payload.Length + 2) >> 8), (byte)(payload.Length + 2)]);
        to.AddRange(payload);
    }

    private static InvalidDataException Incomplete() => new("The TIFF page's data is incomplete.");
}
