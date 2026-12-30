using System.Buffers.Binary;
using Excise.Formats.DjVu.Coding;

namespace Excise.Formats.DjVu.Color;

/// <summary>
/// An IW44 color layer (appendix 1 of the DjVu 3 reference), coded in one chunk or in several that refine each other.
/// </summary>
internal sealed class WaveletImage
{
    private const int MajorVersion = 1;

    /// <summary>Serial number, slices, version and color type, minor version, width, height, chroma delay.</summary>
    private const int HeaderLength = 9;

    private readonly WaveletPlane[] _planes;
    private int _chromaDelay;
    private int _nextSerial = 1;

    private WaveletImage(int width, int height, bool gray, int chromaDelay)
    {
        Width = width;
        Height = height;
        _chromaDelay = chromaDelay;
        _planes = new WaveletPlane[gray ? 1 : 3];
        for (var i = 0; i < _planes.Length; i++)
            _planes[i] = new WaveletPlane(width, height);
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Decodes the chunks of one layer. A chunk that is damaged ends it: the earlier ones make a coarser picture.</summary>
    public static ColorImage Decode(IEnumerable<ReadOnlyMemory<byte>> chunks)
    {
        WaveletImage? image = null;
        foreach (var chunk in chunks)
        {
            if (image == null)
                image = Start(chunk);
            else if (!image.Refine(chunk))
                break;
        }
        return (image ?? throw Damaged()).ToColors();
    }

    /// <summary>The size of a layer, from the header of its first chunk.</summary>
    public static (int Width, int Height) ReadSize(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderLength || data[0] != 0 || (data[2] & 0x7F) != MajorVersion)
            throw Damaged();
        var width = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
        var height = BinaryPrimitives.ReadUInt16BigEndian(data[6..]);
        if (width == 0 || height == 0)
            throw Damaged();
        if ((long)width * height > DjVuLimits.ColorPixels)
            throw new DjVuFormatException("A picture in the DjVu file has too many pixels.");
        return (width, height);
    }

    private static WaveletImage Start(ReadOnlyMemory<byte> chunk)
    {
        var data = chunk.Span;
        var (width, height) = ReadSize(data);
        var image = new WaveletImage(width, height, gray: (data[2] & 0x80) != 0, chromaDelay: data[8] & 0x7F);
        image.DecodeSlices(chunk[HeaderLength..], data[1]);
        return image;
    }

    private bool Refine(ReadOnlyMemory<byte> chunk)
    {
        if (chunk.Length < 2 || chunk.Span[0] != (_nextSerial & 0xFF))
            return false;
        _nextSerial++;
        DecodeSlices(chunk[2..], chunk.Span[1]);
        return true;
    }

    private void DecodeSlices(ReadOnlyMemory<byte> data, int slices)
    {
        // Only the arithmetic decoder starts anew in each chunk; its contexts carry on.
        var zp = new ZpDecoder(data);
        for (; slices > 0 && !zp.RanOut; slices--)
        {
            _planes[0].DecodeSlice(zp);
            if (_chromaDelay > 0)
                _chromaDelay--;
            else if (_planes.Length > 1)
            {
                _planes[1].DecodeSlice(zp);
                _planes[2].DecodeSlice(zp);
            }
        }
    }

    private ColorImage ToColors()
    {
        var image = new ColorImage(Width, Height, _planes.Length);
        var luma = _planes[0].Reconstruct();
        if (_planes.Length == 1)
        {
            for (var y = 0; y < Height; y++)
            {
                var source = luma.AsSpan((Height - 1 - y) * Width, Width);
                var target = image.Pixels.AsSpan(y * Width, Width);
                for (var x = 0; x < target.Length; x++)
                    target[x] = (byte)(127 - source[x]);
            }
            return image;
        }

        var blue = _planes[1].Reconstruct();
        var red = _planes[2].Reconstruct();
        for (var y = 0; y < Height; y++)
        {
            var source = (Height - 1 - y) * Width;
            var target = image.Pixels.AsSpan(y * Width * 3, Width * 3);
            for (var x = 0; x < Width; x++)
            {
                int l = luma[source + x] + 128, b = blue[source + x], r = red[source + x];
                target[3 * x] = Clamp(l + ((3 * r) >> 1));
                target[(3 * x) + 1] = Clamp(l - ((b + (3 * r)) >> 2));
                target[(3 * x) + 2] = Clamp(l + ((7 * b) >> 2));
            }
        }
        return image;
    }

    private static byte Clamp(int value) => (byte)Math.Clamp(value, 0, 255);

    private static DjVuFormatException Damaged() => new("A picture in the DjVu file is damaged.");
}
