using System.Buffers.Binary;
using Excise.Formats.DjVu.Coding;

namespace Excise.Formats.DjVu;

/// <summary>A color for each shape of the mask, from an FGbz chunk (8.3.10).</summary>
/// <param name="Colors">Red, green and blue of each color.</param>
/// <param name="ShapeColors">For each placed shape, in order, the index of its color. Empty when they all take the first.</param>
public sealed record DjVuPalette(IReadOnlyList<(byte Red, byte Green, byte Blue)> Colors, IReadOnlyList<int> ShapeColors)
{
    internal static DjVuPalette Read(ReadOnlyMemory<byte> data)
    {
        var reader = new ByteReader(data.Span);
        var version = reader.Byte();
        if ((version & 0x7F) != 0)
            throw new DjVuFormatException("The colors of this DjVu page are in a newer format.");
        var count = reader.UInt16();
        var colors = new (byte, byte, byte)[count];
        for (var i = 0; i < count; i++)
        {
            var bgr = reader.Bytes(3);
            colors[i] = (bgr[2], bgr[1], bgr[0]);
        }
        if ((version & 0x80) == 0)
            return new DjVuPalette(colors, []);

        var shapes = reader.UInt24();
        var packed = BzzDecoder.Decode(data[(3 + (3 * count) + 3)..]);
        var indices = new int[Math.Min(shapes, packed.Length / 2)];
        for (var i = 0; i < indices.Length; i++)
            indices[i] = BinaryPrimitives.ReadUInt16BigEndian(packed.AsSpan(2 * i));
        return new DjVuPalette(colors, indices);
    }

    /// <summary>The color of a placed shape. Black when the file gives none.</summary>
    public (byte Red, byte Green, byte Blue) ColorOf(int shape)
    {
        var index = shape < ShapeColors.Count ? ShapeColors[shape] : 0;
        return index < Colors.Count ? Colors[index] : default;
    }
}
