using System.Buffers.Binary;
using System.IO.Compression;
using Excise.Objects.Filters;
using Excise.Objects.Pictures;

namespace Excise.Formats.Pictures;

/// <summary>
/// Reads PNG files (ISO/IEC 15948): every colour type, depth and interlacing. Samples of 16 bits lose their lower
/// byte. Of an animated file the still picture counts. Colour profiles and gamma are not applied.
/// </summary>
internal sealed class PngFile : PixelFile
{
    private const int Gray = 0, Rgb = 2, Palette = 3, GrayAlpha = 4, Rgba = 6;

    private static readonly (int X, int Y, int StepX, int StepY)[] Passes =
        [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)];

    private readonly byte[] _file;
    private readonly int _depth, _type;
    private readonly bool _isInterlaced, _isCut;

    /// <summary>Red, green, blue and opacity of the 256 colours.</summary>
    private readonly byte[] _palette = new byte[1024];
    private readonly bool _hasTransparentPalette;

    /// <summary>The one colour that is transparent, as the file stores its samples.</summary>
    private readonly int[]? _transparent;
    private readonly List<(int Start, int Length)> _data = [];

    public static bool IsPng(ReadOnlySpan<byte> file) => file.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);

    public PngFile(byte[] file)
    {
        _file = file;
        var colours = 0;
        for (var at = 8; at + 8 <= file.Length;)
        {
            long length = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            var type = file.AsSpan(at + 4, 4);
            var start = at + 8;
            var isData = type.SequenceEqual("IDAT"u8);
            if (at == 8 && !type.SequenceEqual("IHDR"u8))
                throw new InvalidDataException("The picture has no header.");
            if (start + length + 4 > file.Length)
            {
                // Cut off: what is there of the pixels still counts.
                _isCut = true;
                if (isData && start < file.Length)
                    _data.Add((start, (int)Math.Min(length, file.Length - start)));
                break;
            }
            var data = file.AsSpan(start, (int)length);
            var isWhole = Crc32.Of(file.AsSpan(at + 4, (int)length + 4)) == BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(start + (int)length));
            var isNeeded = (type[0] & 0x20) == 0;
            if (!isWhole && isNeeded && !isData && _data.Count > 0)
                break;
            if (!isWhole && isNeeded)
                throw new InvalidDataException("A part of the picture is damaged.");
            if (isData)
            {
                _data.Add((start, (int)length));
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                break;
            }
            else if (type.SequenceEqual("IHDR"u8) && at == 8)
            {
                (Width, Height) = (checked((int)BinaryPrimitives.ReadUInt32BigEndian(data)), checked((int)BinaryPrimitives.ReadUInt32BigEndian(data[4..])));
                (_depth, _type, _isInterlaced) = (data[8], data[9], data[12] == 1);
                var fits = _type switch
                {
                    Gray => _depth is 1 or 2 or 4 or 8 or 16,
                    Palette => _depth is 1 or 2 or 4 or 8,
                    Rgb or GrayAlpha or Rgba => _depth is 8 or 16,
                    _ => false,
                };
                if (!fits || Width <= 0 || Height <= 0 || data[10] != 0 || data[11] != 0 || data[12] > 1)
                    throw new InvalidDataException("The picture's header is damaged.");
            }
            else if (type.SequenceEqual("PLTE"u8) && _data.Count == 0)
            {
                colours = Math.Min(256, data.Length / 3);
                for (var i = 0; i < 256 && colours > 0; i++)
                {
                    // A number past the last colour shows the last one.
                    data.Slice(Math.Min(i, colours - 1) * 3, 3).CopyTo(_palette.AsSpan(i * 4));
                    _palette[i * 4 + 3] = 255;
                }
            }
            else if (type.SequenceEqual("tRNS"u8) && isWhole && _data.Count == 0)
            {
                if (_type == Palette && colours > 0 && data.Length <= colours)
                {
                    for (var i = 0; i < data.Length; i++)
                        _palette[i * 4 + 3] = data[i];
                    _hasTransparentPalette = true;
                }
                else if (_type == Gray && data.Length == 2 || _type == Rgb && data.Length == 6)
                {
                    _transparent = new int[data.Length / 2];
                    for (var i = 0; i < _transparent.Length; i++)
                        _transparent[i] = BinaryPrimitives.ReadUInt16BigEndian(data[(i * 2)..]) & ((1 << _depth) - 1);
                }
            }
            at = start + (int)length + 4;
        }
        if (Width == 0 || _data.Count == 0 || _type == Palette && colours == 0)
            throw new InvalidDataException("The picture has no pixels.");
    }

    private int Channels => _type switch { Rgb => 3, GrayAlpha => 2, Rgba => 4, _ => 1 };

    protected override PicturePixels DecodePixels()
    {
        var pixels = new byte[Width * Height * 3];
        var alpha = _type is GrayAlpha or Rgba || _transparent != null || _hasTransparentPalette ? new byte[Width * Height] : null;
        using var data = new ZLibStream(new PartsStream(_file, _data), CompressionMode.Decompress);
        // No pass has longer rows than the picture. A row has a byte before it that says how it was filtered.
        var longest = checked((int)(((long)Width * Channels * _depth + 7) / 8));
        byte[] stored = new byte[longest + 1], row = new byte[longest], above = new byte[longest];
        var passes = _isInterlaced ? Passes : [(0, 0, 1, 1)];
        for (var number = 0; number < passes.Length; number++)
        {
            var pass = passes[number];
            int width = (Width - pass.X + pass.StepX - 1) / pass.StepX, height = (Height - pass.Y + pass.StepY - 1) / pass.StepY;
            if (width <= 0 || height <= 0)
                continue;
            var length = (int)(((long)width * Channels * _depth + 7) / 8);
            Array.Clear(above);
            for (var y = 0; y < height; y++)
            {
                if (!ReadRow(data, stored.AsSpan(0, length + 1)))
                {
                    if (number == 0 && y == 0)
                        throw new InvalidDataException("The picture has no pixels.");
                    return Finish(pixels, KeepShown(alpha, passes, number, y));
                }
                if (stored[0] > 4)
                    throw new InvalidDataException("The picture is damaged.");
                PdfPredictor.UnfilterPngRow(stored[0], stored.AsSpan(1, length), row.AsSpan(0, length), above.AsSpan(0, length), Math.Max(1, Channels * _depth / 8));
                WriteRow(row, width, pixels, alpha, (pass.Y + y * pass.StepY) * Width + pass.X, pass.StepX);
                (row, above) = (above, row);
            }
        }
        return Finish(pixels, alpha);
    }

    /// <returns>False at the end of the data.</returns>
    private bool ReadRow(Stream data, Span<byte> row)
    {
        try
        {
            return data.ReadAtLeast(row, row.Length, throwOnEndOfStream: false) == row.Length;
        }
        catch (InvalidDataException) when (_isCut)
        {
            return false;
        }
    }

    /// <summary>The opacity of a picture that ends early: the pixels that did not come are transparent.</summary>
    private byte[] KeepShown(byte[]? alpha, (int X, int Y, int StepX, int StepY)[] passes, int passCount, int rowCount)
    {
        var shown = new byte[Width * Height];
        for (var number = 0; number <= passCount; number++)
        {
            var pass = passes[number];
            var end = number < passCount ? Height : Math.Min(Height, pass.Y + rowCount * pass.StepY);
            for (var y = pass.Y; y < end; y += pass.StepY)
            {
                for (var x = pass.X; x < Width; x += pass.StepX)
                    shown[y * Width + x] = alpha?[y * Width + x] ?? 255;
            }
        }
        return shown;
    }

    private PicturePixels Finish(byte[] pixels, byte[]? alpha)
    {
        if (alpha == null || !alpha.AsSpan().ContainsAnyExcept((byte)255))
            return new PicturePixels(Width, Height, pixels, null);
        // Nobody sees the colour of a transparent pixel, so it doesn't go into the PDF.
        for (var i = 0; i < alpha.Length; i++)
        {
            if (alpha[i] == 0)
                pixels[i * 3] = pixels[i * 3 + 1] = pixels[i * 3 + 2] = 0;
        }
        return new PicturePixels(Width, Height, pixels, alpha);
    }

    private void WriteRow(byte[] row, int width, byte[] pixels, byte[]? alpha, int at, int step)
    {
        if (_type == Rgb && _depth == 8 && step == 1)
        {
            row.AsSpan(0, width * 3).CopyTo(pixels.AsSpan(at * 3));
            if (alpha != null)
                MarkTransparent(row, width, alpha, at, step);
            return;
        }
        var bytes = _depth == 16 ? 2 : 1;
        switch (_type)
        {
            case Rgba when _depth == 8:
                for (int i = at, from = 0, to = at * 3; from < width * 4; i += step, from += 4, to += step * 3)
                {
                    (pixels[to], pixels[to + 1], pixels[to + 2]) = (row[from], row[from + 1], row[from + 2]);
                    alpha![i] = row[from + 3];
                }
                break;
            case Rgb or Rgba:
                for (int x = 0, from = 0; x < width; x++, from += Channels * bytes)
                {
                    var to = (at + x * step) * 3;
                    (pixels[to], pixels[to + 1], pixels[to + 2]) = (row[from], row[from + bytes], row[from + 2 * bytes]);
                    if (_type == Rgba)
                        alpha![at + x * step] = row[from + 3 * bytes];
                }
                break;
            case GrayAlpha:
                for (int x = 0, from = 0; x < width; x++, from += 2 * bytes)
                {
                    pixels.AsSpan((at + x * step) * 3, 3).Fill(row[from]);
                    alpha![at + x * step] = row[from + bytes];
                }
                break;
            case Palette:
                for (var x = 0; x < width; x++)
                {
                    var colour = Sample(row, x) * 4;
                    var to = (at + x * step) * 3;
                    (pixels[to], pixels[to + 1], pixels[to + 2]) = (_palette[colour], _palette[colour + 1], _palette[colour + 2]);
                    if (alpha != null)
                        alpha[at + x * step] = _palette[colour + 3];
                }
                break;
            default:
                var scale = _depth < 8 ? 255 / ((1 << _depth) - 1) : 1;
                for (var x = 0; x < width; x++)
                    pixels.AsSpan((at + x * step) * 3, 3).Fill((byte)(_depth == 16 ? row[x * 2] : Sample(row, x) * scale));
                break;
        }
        if (_transparent != null)
            MarkTransparent(row, width, alpha!, at, step);
    }

    /// <summary>A sample of up to 8 bits.</summary>
    private int Sample(byte[] row, int index) =>
        _depth == 8 ? row[index] : row[index * _depth >> 3] >> (8 - _depth - (index * _depth & 7)) & ((1 << _depth) - 1);

    private void MarkTransparent(byte[] row, int width, byte[] alpha, int at, int step)
    {
        for (var x = 0; x < width; x++)
        {
            var isTransparent = true;
            for (var c = 0; c < _transparent!.Length; c++)
            {
                var index = x * _transparent.Length + c;
                isTransparent &= (_depth == 16 ? BinaryPrimitives.ReadUInt16BigEndian(row.AsSpan(index * 2)) : Sample(row, index)) == _transparent[c];
            }
            alpha[at + x * step] = isTransparent ? (byte)0 : (byte)255;
        }
    }

    /// <summary>The parts of a file one after another.</summary>
    private sealed class PartsStream(byte[] file, List<(int Start, int Length)> parts) : Stream
    {
        private int _part, _at;

        public override int Read(Span<byte> buffer)
        {
            while (_part < parts.Count && _at == parts[_part].Length)
                (_part, _at) = (_part + 1, 0);
            if (_part == parts.Count)
                return 0;
            var count = Math.Min(buffer.Length, parts[_part].Length - _at);
            file.AsSpan(parts[_part].Start + _at, count).CopyTo(buffer);
            _at += count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
