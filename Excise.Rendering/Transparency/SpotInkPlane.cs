namespace Excise.Rendering.Transparency;

/// <summary>
/// Per-pixel record of where a spot colourant was painted on an RGB page, so a later
/// process-colour overprint can keep the spot (#2271, ISO 32000-2 §8.6.7).
///
/// <para>A record holds the process share and the spot share of the paint, each as
/// DeviceCMYK, and the premultiplied RGBA the pixel held when the record was
/// written (its stamp). A record is valid only while the pixel still holds that
/// stamp: any later paint by any path (text, image, shading, form) that changes
/// the pixel retires the record without having to be hooked.</para>
///
/// <para>Storage is 64 x 64 tiles allocated on first write, so a page that paints
/// no spot pays nothing and a spot area pays only for the tiles it touches.</para>
/// </summary>
internal sealed class SpotInkPlane
{
    private const int TileShift = 6;
    private const int TileSize = 1 << TileShift;
    private const int TileMask = TileSize - 1;

    private readonly Tile?[] _tiles;
    private readonly int _tilesAcross;
    private readonly int _tilesDown;

    public SpotInkPlane(int width, int height)
    {
        Width = width;
        Height = height;
        _tilesAcross = (width + TileSize - 1) >> TileShift;
        _tilesDown = (height + TileSize - 1) >> TileShift;
        _tiles = new Tile?[_tilesAcross * _tilesDown];
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>True when any tile in the device rectangle holds a record.</summary>
    public bool AnyTileIn(int left, int top, int right, int bottom)
    {
        if (right <= left || bottom <= top)
            return false;

        var tx0 = Math.Max(0, left >> TileShift);
        var ty0 = Math.Max(0, top >> TileShift);
        var tx1 = Math.Min(_tilesAcross - 1, (right - 1) >> TileShift);
        var ty1 = Math.Min(_tilesDown - 1, (bottom - 1) >> TileShift);
        for (var ty = ty0; ty <= ty1; ty++)
        {
            for (var tx = tx0; tx <= tx1; tx++)
            {
                if (_tiles[(ty * _tilesAcross) + tx] != null)
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Reads the record at (x, y) when its stamp equals <paramref name="currentPixel"/>.
    /// </summary>
    public bool TryGet(int x, int y, uint currentPixel, out DeviceCmykColor process, out DeviceCmykColor spot)
    {
        process = default;
        spot = default;
        var tile = _tiles[((y >> TileShift) * _tilesAcross) + (x >> TileShift)];
        if (tile == null)
            return false;

        var i = ((y & TileMask) << TileShift) + (x & TileMask);
        var stamp = tile.Stamps[i];
        if (stamp == 0 || stamp != currentPixel)
            return false;

        var o = i * 4;
        process = new DeviceCmykColor(
            tile.Process[o] / 255.0, tile.Process[o + 1] / 255.0, tile.Process[o + 2] / 255.0, tile.Process[o + 3] / 255.0);
        spot = new DeviceCmykColor(
            tile.Spot[o] / 255.0, tile.Spot[o + 1] / 255.0, tile.Spot[o + 2] / 255.0, tile.Spot[o + 3] / 255.0);
        return true;
    }

    public void Set(int x, int y, uint stamp, DeviceCmykColor process, DeviceCmykColor spot)
    {
        var ti = ((y >> TileShift) * _tilesAcross) + (x >> TileShift);
        var tile = _tiles[ti] ??= new Tile();
        var i = ((y & TileMask) << TileShift) + (x & TileMask);
        tile.Stamps[i] = stamp;
        var o = i * 4;
        tile.Process[o] = ToByte(process.C);
        tile.Process[o + 1] = ToByte(process.M);
        tile.Process[o + 2] = ToByte(process.Y);
        tile.Process[o + 3] = ToByte(process.K);
        tile.Spot[o] = ToByte(spot.C);
        tile.Spot[o + 1] = ToByte(spot.M);
        tile.Spot[o + 2] = ToByte(spot.Y);
        tile.Spot[o + 3] = ToByte(spot.K);
    }

    public void Clear(int x, int y)
    {
        var tile = _tiles[((y >> TileShift) * _tilesAcross) + (x >> TileShift)];
        if (tile != null)
            tile.Stamps[((y & TileMask) << TileShift) + (x & TileMask)] = 0;
    }

    /// <summary>Quantises a component the way the plane stores it.</summary>
    public static DeviceCmykColor Quantise(DeviceCmykColor color)
        => new(ToByte(color.C) / 255.0, ToByte(color.M) / 255.0, ToByte(color.Y) / 255.0, ToByte(color.K) / 255.0);

    private static byte ToByte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);

    private sealed class Tile
    {
        public readonly uint[] Stamps = new uint[TileSize * TileSize];
        public readonly byte[] Process = new byte[TileSize * TileSize * 4];
        public readonly byte[] Spot = new byte[TileSize * TileSize * 4];
    }
}
