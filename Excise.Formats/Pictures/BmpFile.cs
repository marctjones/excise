using System.Buffers.Binary;
using System.Numerics;

namespace Excise.Formats.Pictures;

/// <summary>
/// Reads Windows and OS/2 bitmap files (Microsoft's "Bitmap Storage"; for OS/2, the tables of bmpsuite): 1 to 32 bits
/// a pixel, run lengths and colour masks. Bitmaps with a JPEG, a PNG or fax data inside are refused, and colour
/// profiles are not applied.
/// </summary>
internal sealed class BmpFile : PixelFile
{
    private const int Plain = 0, RunLength8 = 1, RunLength4 = 2, Masks = 3, RunLength24 = 4, MasksWithAlpha = 6;
    private const int FileHeader = 14;

    private readonly byte[] _file;
    private readonly int _bits, _compression;
    private readonly bool _isTopDown;
    private readonly long _pixels;

    /// <summary>Red, green and blue of the 256 colours. One that the file doesn't have is black.</summary>
    private readonly byte[] _palette = new byte[768];
    private readonly Mask _red, _green, _blue, _alpha;

    public static bool IsBmp(ReadOnlySpan<byte> file) => file.StartsWith("BM"u8);

    public BmpFile(byte[] file)
    {
        _file = file;
        var header = U32(14);
        if (header != 12 && header < 16)
            throw new InvalidDataException("The picture's header is damaged.");
        var isOldOs2 = header == 12;
        long width = isOldOs2 ? U16(18) : (int)U32(18), height = isOldOs2 ? U16(20) : (int)U32(22);
        (_isTopDown, height) = (height < 0, Math.Abs(height));
        if (width is <= 0 or > int.MaxValue || height is <= 0 or > int.MaxValue)
            throw new InvalidDataException("The picture has no size.");
        (Width, Height) = ((int)width, (int)height);
        _bits = U16(isOldOs2 ? 24 : 28);
        _compression = header >= 20 ? (int)Math.Min(U32(30), int.MaxValue) : Plain;
        var colours = header >= 36 ? U32(46) : 0;
        var isNewOs2 = header is 16 or 64;

        var fits = _compression switch
        {
            Plain => _bits is 1 or 2 or 4 or 8 or 16 or 24 or 32,
            RunLength8 => _bits == 8 && !_isTopDown,
            RunLength4 => _bits == 4 && !_isTopDown,
            Masks or MasksWithAlpha => _bits is 16 or 32 && !isNewOs2,
            RunLength24 => _bits == 24 && isNewOs2 && !_isTopDown,
            _ => false,
        };
        if (!fits)
            throw new InvalidDataException("The picture is of a kind Excise doesn't read.");

        var after = FileHeader + (long)header;
        if (_compression is Masks or MasksWithAlpha)
        {
            // The three or four masks follow a header of the first version, and later ones hold them in the same place.
            (_red, _green, _blue) = (new Mask(U32(54)), new Mask(U32(58)), new Mask(U32(62)));
            if (header >= 56 || _compression == MasksWithAlpha)
                _alpha = new Mask(U32(66));
            if (header == 40)
                after += _compression == Masks ? 12 : 16;
        }
        else if (_bits == 16)
        {
            (_red, _green, _blue) = (new Mask(0x7C00), new Mask(0x3E0), new Mask(0x1F));
        }
        else if (_bits == 32)
        {
            (_red, _green, _blue) = (new Mask(0xFF0000), new Mask(0xFF00), new Mask(0xFF));
        }

        var entry = isOldOs2 ? 3 : 4;
        if (_bits <= 8 && (colours == 0 || colours > 1u << _bits))
            colours = 1u << _bits;
        _pixels = U32(10);
        // Adobe's form designer writes 0 here: the pixels follow the colours.
        if (_pixels == 0)
            _pixels = after + colours * (long)entry;
        if (_bits <= 8)
        {
            var end = Math.Min(file.Length, _pixels);
            for (var i = 0; i < colours && after + (i + 1L) * entry <= end; i++)
            {
                var at = (int)after + i * entry;
                (_palette[i * 3], _palette[i * 3 + 1], _palette[i * 3 + 2]) = (file[at + 2], file[at + 1], file[at]);
            }
        }
        if (_pixels >= file.Length)
            throw new InvalidDataException("The picture has no pixels.");
    }

    private uint U32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(_file.AsSpan(at));
    private int U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(_file.AsSpan(at));

    /// <summary>The bits of a pixel that hold one colour, stretched to 0 to 255.</summary>
    private readonly record struct Mask(uint Bits)
    {
        private int Shift { get; } = BitOperations.TrailingZeroCount(Bits);
        private uint Most => Bits >> Shift;

        public byte Of(uint pixel) => Bits == 0 ? (byte)0 : (byte)((((ulong)(pixel & Bits) >> Shift) * 255 + Most / 2) / Most);
    }

    protected override PicturePixels DecodePixels() =>
        _compression is RunLength4 or RunLength8 or RunLength24 ? DecodeRuns() : DecodeRows();

    private int Row(int y) => _isTopDown ? y : Height - 1 - y;

    private PicturePixels DecodeRows()
    {
        var rgb = new byte[checked(Width * Height * 3)];
        var alpha = _alpha.Bits != 0 ? new byte[Width * Height] : null;
        // Rows are filled up to four bytes.
        var stride = ((long)Width * _bits + 31) / 32 * 4;
        var length = (int)(((long)Width * _bits + 7) / 8);
        for (var y = 0; y < Height; y++)
        {
            var start = _pixels + y * stride;
            if (start + length > _file.Length)
            {
                if (y == 0)
                    throw new InvalidDataException("The picture has no pixels.");
                // The file ends early: the rows that did not come are transparent.
                if (alpha == null)
                {
                    alpha = new byte[Width * Height];
                    Array.Fill(alpha, (byte)255, _isTopDown ? 0 : (Height - y) * Width, y * Width);
                }
                break;
            }
            var row = _file.AsSpan((int)start, length);
            var to = Row(y) * Width;
            switch (_bits)
            {
                case <= 8:
                    for (var x = 0; x < Width; x++)
                    {
                        var number = row[(int)((long)x * _bits >> 3)] >> (8 - _bits - (int)((long)x * _bits & 7)) & ((1 << _bits) - 1);
                        _palette.AsSpan(number * 3, 3).CopyTo(rgb.AsSpan((to + x) * 3));
                    }
                    break;
                case 24:
                    for (var x = 0; x < Width; x++)
                        Set(rgb, to + x, row[x * 3 + 2], row[x * 3 + 1], row[x * 3]);
                    break;
                default:
                    for (var x = 0; x < Width; x++)
                    {
                        var pixel = _bits == 16 ? BinaryPrimitives.ReadUInt16LittleEndian(row[(x * 2)..]) : BinaryPrimitives.ReadUInt32LittleEndian(row[(x * 4)..]);
                        Set(rgb, to + x, _red.Of(pixel), _green.Of(pixel), _blue.Of(pixel));
                        if (alpha != null && (alpha[to + x] = _alpha.Of(pixel)) == 0)
                            Set(rgb, to + x, 0, 0, 0);
                    }
                    break;
            }
        }
        return new PicturePixels(Width, Height, rgb, alpha?.AsSpan().ContainsAnyExcept((byte)255) == true ? alpha : null);
    }

    private static void Set(byte[] rgb, int pixel, byte r, byte g, byte b) =>
        (rgb[pixel * 3], rgb[pixel * 3 + 1], rgb[pixel * 3 + 2]) = (r, g, b);

    /// <summary>Runs of equal pixels, with jumps over others, which stay transparent.</summary>
    private PicturePixels DecodeRuns()
    {
        var rgba = new byte[checked(Width * Height * 4)];
        int x = 0, y = 0;
        for (var at = (int)_pixels; at + 1 < _file.Length && y < Height;)
        {
            int count = _file[at], value = _file[at + 1];
            at += 2;
            if (count > 0)
            {
                if (_bits == 24)
                {
                    if (at + 1 >= _file.Length)
                        break;
                    for (var i = 0; i < count; i++)
                        Put(_file[at + 1], _file[at], (byte)value);
                    at += 2;
                }
                else
                {
                    for (var i = 0; i < count; i++)
                        PutNumber(_bits == 8 ? value : i % 2 == 0 ? value >> 4 : value & 15);
                }
                continue;
            }
            switch (value)
            {
                case 0: // The end of the row.
                    (x, y) = (0, y + 1);
                    break;
                case 1: // The end of the picture.
                    return ToPixels(rgba);
                case 2: // A jump.
                    if (at + 1 >= _file.Length)
                        return ToPixels(rgba);
                    (x, y) = (x + _file[at], y + _file[at + 1]);
                    at += 2;
                    break;
                default: // Pixels one by one, filled up to two bytes.
                    var length = (value * _bits + 7) / 8;
                    if (at + length > _file.Length)
                        return ToPixels(rgba);
                    for (var i = 0; i < value; i++)
                    {
                        if (_bits == 24)
                            Put(_file[at + i * 3 + 2], _file[at + i * 3 + 1], _file[at + i * 3]);
                        else
                            PutNumber(_bits == 8 ? _file[at + i] : i % 2 == 0 ? _file[at + i / 2] >> 4 : _file[at + i / 2] & 15);
                    }
                    at += length + length % 2;
                    break;
            }
        }
        return ToPixels(rgba);

        void PutNumber(int number) => Put(_palette[number * 3], _palette[number * 3 + 1], _palette[number * 3 + 2]);

        void Put(byte r, byte g, byte b)
        {
            if (x < Width && y < Height)
            {
                var to = (Row(y) * Width + x) * 4;
                (rgba[to], rgba[to + 1], rgba[to + 2], rgba[to + 3]) = (r, g, b, 255);
            }
            x++;
        }
    }
}
