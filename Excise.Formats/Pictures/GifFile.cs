using System.Buffers.Binary;

namespace Excise.Formats.Pictures;

/// <summary>
/// Reads the first picture of a GIF file (GIF89a specification, CompuServe 1990) on its transparent screen, as a
/// viewer shows it before an animation starts.
/// </summary>
internal sealed class GifFile : PixelFile
{
    private const int MaxCode = 4096;

    private readonly byte[] _file;

    /// <summary>Red, green, blue and opacity of the 256 colours. One that the file doesn't have is black.</summary>
    private readonly byte[] _palette = new byte[1024];
    private readonly int _left, _top, _width, _height, _data;
    private readonly bool _isInterlaced;

    public static bool IsGif(ReadOnlySpan<byte> file) => file.StartsWith("GIF87a"u8) || file.StartsWith("GIF89a"u8);

    public GifFile(byte[] file)
    {
        _file = file;
        int screenWidth = U16(6), screenHeight = U16(8);
        var at = 13;
        var transparent = -1;
        ClearPalette();
        if ((file[10] & 0x80) != 0)
            at = ReadPalette(at, file[10]);
        while (true)
        {
            switch (file[at++])
            {
                case 0x21: // An extension: a label and blocks of data.
                    var label = file[at++];
                    if (label == 0xF9 && file[at] >= 4 && (file[at + 1] & 1) != 0)
                        transparent = file[at + 4];
                    while (file[at] != 0)
                        at += file[at] + 1;
                    at++;
                    break;
                case 0x2C: // A picture.
                    (_left, _top, _width, _height) = (U16(at), U16(at + 2), U16(at + 4), U16(at + 6));
                    var flags = file[at + 8];
                    _isInterlaced = (flags & 0x40) != 0;
                    at += 9;
                    if ((flags & 0x80) != 0)
                        at = ReadPalette(at, flags);
                    if (transparent >= 0)
                        _palette.AsSpan(transparent * 4, 4).Clear();
                    _data = at;
                    // A picture that is larger than the screen makes the screen larger.
                    (Width, Height) = (Math.Max(screenWidth, _left + _width), Math.Max(screenHeight, _top + _height));
                    if (_width == 0 || _height == 0 || file[at] is < 1 or > 11)
                        throw new InvalidDataException("The picture has no pixels.");
                    return;
                default:
                    throw new InvalidDataException("The file has no picture.");
            }
        }
    }

    private int U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(_file.AsSpan(at));

    private void ClearPalette()
    {
        Array.Clear(_palette);
        for (var i = 3; i < _palette.Length; i += 4)
            _palette[i] = 255;
    }

    private int ReadPalette(int at, byte flags)
    {
        var colours = 2 << (flags & 7);
        ClearPalette();
        for (var i = 0; i < colours; i++)
        {
            _file.AsSpan(at + i * 3, 3).CopyTo(_palette.AsSpan(i * 4));
        }
        return at + colours * 3;
    }

    protected override PicturePixels DecodePixels()
    {
        var screen = new byte[checked(Width * Height * 4)];
        var numbers = new byte[_width * _height];
        var count = Unpack(numbers);
        if (count == 0)
            throw new InvalidDataException("The picture has no pixels.");
        for (int row = 0, from = 0; from < count; row++, from += _width)
        {
            var (y, rows) = _isInterlaced ? Interlaced(row) : (row, 1);
            var to = ((_top + y) * Width + _left) * 4;
            var width = Math.Min(_width, count - from);
            for (var x = 0; x < width; x++)
                _palette.AsSpan(numbers[from + x] * 4, 4).CopyTo(screen.AsSpan(to + x * 4));
            // Until the rows between come, this one stands for them, as in a picture that is still loading.
            for (var copy = 1; copy < rows && y + copy < _height && count < numbers.Length; copy++)
                screen.AsSpan(to, width * 4).CopyTo(screen.AsSpan(to + copy * Width * 4));
        }
        return ToPixels(screen);
    }

    /// <summary>
    /// Where a stored row stands, and how many rows up to the next of its kind: every eighth from 0, every eighth from
    /// 4, every fourth from 2, and the rest.
    /// </summary>
    private (int Y, int Rows) Interlaced(int row)
    {
        foreach (var (start, step, rows) in (ReadOnlySpan<(int, int, int)>)[(0, 8, 8), (4, 8, 4), (2, 4, 2)])
        {
            var count = Math.Max(0, (_height - start + step - 1) / step);
            if (row < count)
                return (start + row * step, rows);
            row -= count;
        }
        return (1 + row * 2, 1);
    }

    /// <summary>Undo the LZW compression (appendix F).</summary>
    /// <returns>How many colour numbers came out: fewer than there is room for when the file is cut off.</returns>
    private int Unpack(byte[] numbers)
    {
        // A code stands for the text of an earlier code and one number more.
        var previous = new ushort[MaxCode];
        var last = new byte[MaxCode];
        var length = new ushort[MaxCode];
        var smallest = _file[_data];
        int clear = 1 << smallest, end = clear + 1;
        for (var i = 0; i < clear && i < 256; i++)
            (last[i], length[i]) = ((byte)i, 1);

        int next = end + 1, size = smallest + 1, before = -1, written = 0;
        int block = _data + 1, inBlock = 0, bits = 0, bitCount = 0;
        while (written < numbers.Length)
        {
            while (bitCount < size)
            {
                if (inBlock == 0)
                {
                    if (block >= _file.Length || (inBlock = _file[block++]) == 0)
                        return written;
                }
                if (block >= _file.Length)
                    return written;
                bits |= _file[block++] << bitCount;
                (inBlock, bitCount) = (inBlock - 1, bitCount + 8);
            }
            var code = bits & ((1 << size) - 1);
            (bits, bitCount) = (bits >> size, bitCount - size);

            if (code == clear)
            {
                (next, size, before) = (end + 1, smallest + 1, -1);
                continue;
            }
            if (code == end || code > next || code > end && before < 0)
                throw new InvalidDataException("The picture is damaged.");

            // A code that is being made right now is the text before it with its first number again.
            var from = code == next ? before : code;
            var count = length[from];
            for (int i = written + count - 1, c = from; i >= written; i--, c = previous[c])
            {
                if (i < numbers.Length)
                    numbers[i] = last[c];
            }
            var first = numbers[written];
            var total = written + count;
            if (code == next)
            {
                if (total < numbers.Length)
                    numbers[total] = first;
                total++;
            }
            if (before >= 0 && next < MaxCode)
            {
                (previous[next], last[next], length[next]) = ((ushort)before, first, (ushort)(length[before] + 1));
                next++;
                if (next == 1 << size && size < 12)
                    size++;
            }
            (before, written) = (code, Math.Min(total, numbers.Length));
        }
        return written;
    }
}
