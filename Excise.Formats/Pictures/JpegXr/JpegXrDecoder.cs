// Translated from Microsoft's jxrlib and changed for Excise. See LICENSE-jxrlib.md.

namespace Excise.Formats.Pictures.JpegXr;

/// <summary>Decodes the coded picture inside a JPEG XR file into the samples of its channels.</summary>
internal static class JpegXrDecoder
{
    /// <summary>Samples of all channels together, four bytes each: a picture of about 90 million pixels.</summary>
    private const long MostSamples = 1L << 28;

    /// <summary>The colours as they are stored, all channels of one size; the opacity is the last if there is any.</summary>
    /// <exception cref="InvalidDataException">The picture is damaged, too large or of an unknown kind.</exception>
    public static (JpegXrHeader Header, JpegXrChannel[] Channels) Decode(byte[] data, uint start, CancellationToken cancellation = default)
    {
        var header = JpegXrHeader.Read(data, start);
        var (across, down) = header.Macroblocks;
        var macroblocks = (long)across * down;
        // A macroblock takes a bit at the very least, so a short file cannot ask for a large picture.
        if (macroblocks * 256 * (header.Plane.Channels + (header.Alpha != null ? 1 : 0)) > MostSamples
            || macroblocks > (data.LongLength - start) * 8)
            throw new InvalidDataException("The JPEG XR picture is too large.");

        var colors = NewChannels(header, header.Plane);
        var alpha = header.Alpha != null ? NewChannels(header, header.Alpha) : [];
        for (var row = 0; row < header.TileRows.Length - 1; row++)
            for (var column = 0; column < header.TileColumns.Length - 1; column++)
                DecodeTile(data, header, row, column, colors, alpha, cancellation);

        JpegXrChannel[] channels = [.. colors, .. alpha];
        foreach (var channel in channels)
            Invert(channel, header, cancellation);
        foreach (var channel in channels)
            channel.Enlarge(across * 16, down * 16);
        return (header, channels);
    }

    private static JpegXrChannel[] NewChannels(JpegXrHeader header, JpegXrPlane plane)
    {
        var channels = new JpegXrChannel[plane.Channels];
        for (var i = 0; i < channels.Length; i++)
            channels[i] = new(header.Macroblocks.Across, header.Macroblocks.Down, plane.BlocksAcross(i), plane.BlocksDown(i),
                header.IsFirstVersion && header.Overlap > 0);
        return channels;
    }

    private static void DecodeTile(byte[] data, JpegXrHeader header, int row, int column,
        JpegXrChannel[] colors, JpegXrChannel[] alpha, CancellationToken cancellation)
    {
        var (readers, trimmedBits) = OpenTile(data, header, row * (header.TileColumns.Length - 1) + column);
        var area = new JpegXrArea(header.TileColumns[column], header.TileRows[row], header.TileColumns[column + 1], header.TileRows[row + 1]);
        var tile = new JpegXrTile(header.Plane, colors, area, readers, trimmedBits);
        // The opacity is never trimmed.
        var alphaTile = header.Alpha != null ? new JpegXrTile(header.Alpha, alpha, area, readers, trimmedBits) : null;

        tile.ReadDcHeader();
        alphaTile?.ReadDcHeader();
        if (header.Plane.Bands < JpegXrBands.DcOnly)
        {
            tile.ReadLowpassHeader();
            alphaTile?.ReadLowpassHeader();
        }
        if (header.Plane.Bands < JpegXrBands.NoHighpass)
        {
            tile.ReadHighpassHeader();
            alphaTile?.ReadHighpassHeader();
        }

        for (var y = 0; y < area.Height; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (var x = 0; x < area.Width; x++)
            {
                tile.ReadMacroblock(x, y);
                alphaTile?.ReadMacroblock(x, y);
            }
        }
    }

    private static (JpegXrTileReaders Readers, int TrimmedBits) OpenTile(byte[] data, JpegXrHeader header, int tile)
    {
        var bands = header.Plane.Bands;
        JpegXrBitReader Open(int band)
        {
            var reader = new JpegXrBitReader(data, header.DataStart + (header.Offsets?[tile * header.BandsStored + band] ?? 0));
            if (reader.Read(24) != 1)
                throw new InvalidDataException("A tile of the JPEG XR picture is not where it should be.");
            reader.Skip(8);
            return reader;
        }

        var first = Open(0);
        if (!header.HasSeparateBands)
        {
            var bits = header.TrimsFlexbits ? first.Read(4) : 0;
            return (new(first, first, first, bands == JpegXrBands.All ? first : null), bits);
        }
        var lowpass = bands < JpegXrBands.DcOnly ? Open(1) : null;
        var highpass = bands < JpegXrBands.NoHighpass ? Open(2) : null;
        var flexbits = bands == JpegXrBands.All ? Open(3) : null;
        return (new(first, lowpass, highpass, flexbits), header.TrimsFlexbits && flexbits != null ? flexbits.Read(4) : 0);
    }

    private static void Invert(JpegXrChannel channel, JpegXrHeader header, CancellationToken cancellation)
    {
        var areas = Areas(channel, header).ToList();
        if (header.Overlap == 2)
            foreach (var area in areas)
            {
                var overlap = new JpegXrOverlap(channel, area, 4, header.IsFirstVersion);
                if (channel.BlocksAcross == 2)
                    overlap.UndoTwos();
                else
                    overlap.UndoFours(cancellation);
            }
        JpegXrTransform.InvertBlocks(channel, cancellation);
        if (header.Overlap > 0)
            foreach (var area in areas)
                new JpegXrOverlap(channel, area, 1, header.IsFirstVersion).UndoFours(cancellation);
    }

    /// <summary>The parts that the overlap treats as pictures of their own.</summary>
    private static IEnumerable<(int Left, int Top, int Right, int Bottom)> Areas(JpegXrChannel channel, JpegXrHeader header)
    {
        if (!header.HasClosedTiles)
        {
            yield return (0, 0, channel.Width, channel.Height);
            yield break;
        }
        var (width, height) = (channel.BlocksAcross * 4, channel.BlocksDown * 4);
        for (var row = 0; row < header.TileRows.Length - 1; row++)
            for (var column = 0; column < header.TileColumns.Length - 1; column++)
                yield return (header.TileColumns[column] * width, header.TileRows[row] * height,
                    header.TileColumns[column + 1] * width, header.TileRows[row + 1] * height);
    }
}
