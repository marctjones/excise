using System;
using System.Buffers.Binary;
using System.IO;
using Excise.Core.Filters.Jbig2;
using Excise.Formats.DjVu;
using Excise.Formats.DjVu.Mask;

namespace Excise.App.Services;

/// <summary>A DjVu page's black and white layer when it is stored as fax data (8.3.15 of the DjVu reference).</summary>
internal static class DjVuFaxMask
{
    private const int HeaderLength = 8;

    /// <exception cref="DjVuFormatException">The data is damaged.</exception>
    public static Bitmap Decode(ReadOnlyMemory<byte> chunk)
    {
        var data = chunk.Span;
        if (data.Length < HeaderLength || !data.StartsWith("MMR"u8))
            throw Damaged();
        var (inverted, inStripes) = ((data[3] & 1) != 0, (data[3] & 2) != 0);
        var width = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
        var height = BinaryPrimitives.ReadUInt16BigEndian(data[6..]);
        if (width == 0 || height == 0 || (long)width * height > DjVuLimits.MaskPixels)
            throw Damaged();

        var mask = new Bitmap(width, height);
        data = data[HeaderLength..];
        if (!inStripes)
        {
            DecodeRows(data, mask, 0, height);
        }
        else
        {
            if (data.Length < 2)
                throw Damaged();
            var rows = BinaryPrimitives.ReadUInt16BigEndian(data);
            data = data[2..];
            for (var y = 0; y < height; y += rows)
            {
                if (rows == 0 || data.Length < 4 || BinaryPrimitives.ReadUInt32BigEndian(data) is var length && length > data.Length - 4)
                    throw Damaged();
                DecodeRows(data.Slice(4, (int)length), mask, y, Math.Min(rows, height - y));
                data = data[(4 + (int)length)..];
            }
        }
        if (inverted)
            Invert(mask);
        return mask;
    }

    private static void DecodeRows(ReadOnlySpan<byte> fax, Bitmap mask, int top, int rows)
    {
        try
        {
            Jbig2MmrDecoder.Decode(fax.ToArray(), mask.Width, rows).CopyTo(mask.Bits.AsSpan(top * mask.Stride));
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or ArgumentException)
        {
            throw Damaged();
        }
    }

    private static void Invert(Bitmap mask)
    {
        var bits = mask.Bits.AsSpan();
        foreach (ref var value in bits)
            value = (byte)~value;
        if ((mask.Width & 7) == 0)
            return;
        for (var end = mask.Stride - 1; end < bits.Length; end += mask.Stride)
            bits[end] &= (byte)(0xFF << (8 - (mask.Width & 7)));
    }

    private static DjVuFormatException Damaged() => new("The black and white layer of this DjVu page is damaged.");
}
