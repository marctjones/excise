namespace Excise.Formats.DjVu.Mask;

/// <summary>A black and white picture: one bit per pixel, rows from the top, first pixel in the high bit, 1 is black.</summary>
public sealed class Bitmap
{
    internal static readonly Bitmap Empty = new(0, 0);

    internal Bitmap(int width, int height)
    {
        Width = width;
        Height = height;
        Stride = (width + 7) >> 3;
        Bits = new byte[(long)Stride * height];
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Bytes per row.</summary>
    public int Stride { get; }

    public byte[] Bits { get; }

    public bool this[int x, int y] => (Bits[y * (long)Stride + (x >> 3)] & (0x80 >> (x & 7))) != 0;

    internal long CountBlack()
    {
        var count = 0L;
        foreach (var bits in Bits)
            count += System.Numerics.BitOperations.PopCount(bits);
        return count;
    }

    /// <summary>Unpacks a row to one byte (0 or 1) per pixel.</summary>
    internal void ReadRow(int y, Span<byte> pixels)
    {
        var row = Bits.AsSpan(y * Stride, Stride);
        for (var x = 0; x < Width; x++)
            pixels[x] = (byte)((row[x >> 3] >> (7 - (x & 7))) & 1);
    }

    /// <summary>Packs a row from one byte (0 or 1) per pixel.</summary>
    internal void WriteRow(int y, ReadOnlySpan<byte> pixels)
    {
        var row = Bits.AsSpan(y * Stride, Stride);
        for (var x = 0; x < Width; x++)
        {
            if (pixels[x] != 0)
                row[x >> 3] |= (byte)(0x80 >> (x & 7));
        }
    }

    /// <summary>Blackens the pixels that are black in <paramref name="shape"/>, whose top left corner goes to (left, top).</summary>
    internal void Place(Bitmap shape, int left, int top)
    {
        var firstRow = Math.Max(0, -(long)top);
        var lastRow = Math.Min(shape.Height, (long)Height - top);
        if (firstRow >= lastRow || left >= Width || (long)left + shape.Width <= 0)
            return;

        var shift = left & 7;
        var firstByte = left >> 3; // rounds down, also left of the page
        var lastPixels = (Width & 7) == 0 ? (byte)0xFF : (byte)(0xFF << (8 - (Width & 7)));
        for (var y = firstRow; y < lastRow; y++)
        {
            var source = shape.Bits.AsSpan((int)(y * shape.Stride), shape.Stride);
            var target = Bits.AsSpan((int)((top + y) * Stride), Stride);
            for (var i = Math.Max(0, -firstByte - 1); i < source.Length; i++)
            {
                var value = source[i];
                if (value == 0)
                    continue;
                var at = firstByte + i;
                if (at >= Stride)
                    break;
                if (at >= 0)
                    target[at] |= (byte)(value >> shift);
                if (shift != 0 && at + 1 < Stride && at + 1 >= 0)
                    target[at + 1] |= (byte)(value << (8 - shift));
            }
            target[^1] &= lastPixels;
        }
    }

    /// <summary>The same picture without the empty rows and columns along its edges.</summary>
    internal Bitmap Trim()
    {
        var top = 0;
        while (top < Height && !Bits.AsSpan(top * Stride, Stride).ContainsAnyExcept((byte)0))
            top++;
        if (top == Height)
            return Empty;
        var bottom = Height - 1;
        while (!Bits.AsSpan(bottom * Stride, Stride).ContainsAnyExcept((byte)0))
            bottom--;

        var columns = new byte[Stride];
        for (var y = top; y <= bottom; y++)
        {
            var row = Bits.AsSpan(y * Stride, Stride);
            for (var i = 0; i < columns.Length; i++)
                columns[i] |= row[i];
        }
        var left = 0;
        while ((columns[left >> 3] & (0x80 >> (left & 7))) == 0)
            left++;
        var right = Width - 1;
        while ((columns[right >> 3] & (0x80 >> (right & 7))) == 0)
            right--;

        if (left == 0 && top == 0 && right == Width - 1 && bottom == Height - 1)
            return this;
        var trimmed = new Bitmap(right - left + 1, bottom - top + 1);
        trimmed.Place(this, -left, -top);
        return trimmed;
    }
}
