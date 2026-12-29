// Translated from Microsoft's jxrlib and changed for Excise. See LICENSE-jxrlib.md.

namespace Excise.Formats.Pictures.JpegXr;

/// <summary>The size of a coded picture, how it is cut up, and its planes: the colours, and perhaps the opacity.</summary>
internal sealed class JpegXrHeader
{
    private const int HardTiles = 8;

    /// <summary>Whether the picture follows HD Photo, from before the format became a standard.</summary>
    public bool IsFirstVersion { get; private init; }

    /// <summary>Whether the overlap stops at the edges of tiles.</summary>
    public bool HasClosedTiles { get; private init; }

    /// <summary>Whether each band of a tile is stored by itself.</summary>
    public bool HasSeparateBands { get; private init; }

    /// <summary>How many of the two transforms had an overlap: 0, 1 or 2.</summary>
    public int Overlap { get; private init; }

    public bool TrimsFlexbits { get; private init; }

    /// <summary>For colours packed into 16 or 32 bits, whether blue comes first.</summary>
    public bool IsBlueFirst { get; private init; }

    public JpegXrColor Color { get; private init; }
    public JpegXrDepth Depth { get; private init; }
    public int Width { get; private init; }
    public int Height { get; private init; }

    /// <summary>Samples at the left and top that are stored but not part of the picture.</summary>
    public (int Left, int Top) Margin { get; private init; }

    /// <summary>The size in macroblocks.</summary>
    public (int Across, int Down) Macroblocks { get; private init; }

    /// <summary>Where the tiles begin, and where the last one ends, in macroblocks.</summary>
    public required int[] TileColumns { get; init; }

    public required int[] TileRows { get; init; }
    public required JpegXrPlane Plane { get; init; }

    /// <summary>The opacity, if it is stored in between the colours.</summary>
    public JpegXrPlane? Alpha { get; private init; }

    /// <summary>For each tile, where its bands begin; null if the only one follows at once.</summary>
    public long[]? Offsets { get; private init; }

    /// <summary>Where the offsets count from.</summary>
    public long DataStart { get; private init; }

    /// <summary>How many places each tile has in <see cref="Offsets"/>.</summary>
    public int BandsStored => HasSeparateBands ? 4 - (int)Plane.Bands : 1;

    public static JpegXrHeader Read(byte[] data, uint start)
    {
        var reader = new JpegXrBitReader(data, start);
        foreach (var letter in "WMPHOTO\0"u8)
            if (reader.Read(8) != letter)
                throw Damaged("does not start as it should");
        var version = reader.Read(4);
        var subversion = reader.Read(4);
        if (version != 1 || (subversion & 7) > 1 || subversion == HardTiles)
            throw Damaged("has an unknown version");

        var hasTiles = reader.ReadFlag();
        var hasSeparateBands = reader.ReadFlag();
        reader.Skip(3); // how it is turned; the file around it has the say
        var hasIndex = reader.ReadFlag();
        var overlap = reader.Read(2);
        var isShort = reader.ReadFlag();
        reader.Skip(1); // whether 16-bit arithmetic would do
        var hasWindow = reader.ReadFlag();
        var trims = reader.ReadFlag();
        var hasStretchedTiles = reader.ReadFlag();
        var isBlueFirst = reader.ReadFlag();
        reader.Skip(1);
        var hasAlpha = reader.ReadFlag();
        var color = (JpegXrColor)reader.Read(4);
        var depth = (JpegXrDepth)reader.Read(4);
        if (overlap == 3)
            throw Damaged("has an unknown overlap");

        var width = (uint)reader.Read(isShort ? 16 : 32) + 1L;
        var height = (uint)reader.Read(isShort ? 16 : 32) + 1L;
        var columns = hasTiles ? reader.Read(12) + 1 : 1;
        var rows = hasTiles ? reader.Read(12) + 1 : 1;
        if (!hasIndex && (hasSeparateBands || columns * rows > 1))
            throw Damaged("does not say where its tiles are");
        var tileColumns = ReadTiles(reader, columns, isShort);
        var tileRows = ReadTiles(reader, rows, isShort);
        if (hasStretchedTiles)
            for (var i = 0; i < columns * rows; i++)
                reader.Skip(8);

        int top = 0, left = 0, bottom = 0, right = 0;
        if (hasWindow)
            (top, left, bottom, right) = (reader.Read(6), reader.Read(6), reader.Read(6), reader.Read(6));
        if (width is < 1 or > int.MaxValue / 2 || height is < 1 or > int.MaxValue / 2)
            throw Damaged("has an impossible size");
        var across = (int)((width + left + right + 15) / 16);
        var down = (int)((height + top + bottom + 15) / 16);
        // Encoders before the standard counted the filling at the right and bottom as part of the size.
        if (hasWindow && ((width + left + right) % 16 != 0 || (height + top + bottom) % 16 != 0))
        {
            if (width % 16 != 0 || height % 16 != 0 || left + top != 0 || width <= right || height <= bottom)
                throw Damaged("has an impossible window");
            (across, down) = ((int)(width / 16), (int)(height / 16));
            (width, height) = (width - right, height - bottom);
        }
        tileColumns[^1] = across;
        tileRows[^1] = down;
        if (!IsRising(tileColumns) || !IsRising(tileRows))
            throw Damaged("has tiles outside it");
        reader.AlignToByte();

        var plane = JpegXrPlane.Read(reader, depth);
        var alpha = hasAlpha ? JpegXrPlane.Read(reader, depth) : null;
        if (alpha != null && (alpha.Color != JpegXrColor.Gray || alpha.Bands != plane.Bands))
            throw Damaged("has an opacity of an unknown kind");

        long[]? offsets = null;
        if (hasIndex)
        {
            if (reader.Read(16) != 1)
                throw Damaged("has a broken list of tiles");
            // Each entry takes at least a byte, so that a short file cannot ask for a long list.
            var entries = (long)columns * rows * (hasSeparateBands ? 4 - (int)plane.Bands : 1);
            if (entries > data.Length)
                throw Damaged("has too many tiles");
            offsets = new long[entries];
            for (var i = 0; i < offsets.Length; i++)
                offsets[i] = ReadLength(reader);
        }
        var skipped = ReadLength(reader);
        reader.AlignToByte();

        return new JpegXrHeader
        {
            IsFirstVersion = subversion == 0,
            HasClosedTiles = (subversion & HardTiles) != 0,
            HasSeparateBands = hasSeparateBands,
            Overlap = overlap,
            TrimsFlexbits = trims,
            IsBlueFirst = isBlueFirst,
            Color = color,
            Depth = depth,
            Width = (int)width,
            Height = (int)height,
            Margin = (left, top),
            Macroblocks = (across, down),
            TileColumns = tileColumns,
            TileRows = tileRows,
            Plane = plane,
            Alpha = alpha,
            Offsets = offsets,
            DataStart = reader.BytePosition + skipped,
        };
    }

    private static int[] ReadTiles(JpegXrBitReader reader, int count, bool isShort)
    {
        var starts = new int[count + 1];
        for (var i = 1; i < count; i++)
            starts[i] = starts[i - 1] + reader.Read(isShort ? 8 : 16);
        return starts;
    }

    private static bool IsRising(int[] starts)
    {
        for (var i = 1; i < starts.Length; i++)
            if (starts[i] <= starts[i - 1])
                return false;
        return true;
    }

    /// <summary>A length in 2, 5 or 9 bytes; the values that mean there is none count as 0.</summary>
    private static long ReadLength(JpegXrBitReader reader)
    {
        var first = reader.Read(8);
        return first switch
        {
            < 0xfb => (first << 8) | reader.Read(8),
            0xfb => (uint)reader.Read(32),
            0xfc => ((long)reader.Read(32) << 32) | (uint)reader.Read(32),
            _ => 0,
        };
    }

    private static InvalidDataException Damaged(string how) => new($"The JPEG XR picture {how}.");
}
