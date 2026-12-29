using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Excise.Core.Filters;
using Excise.Core.Filters.Ccitt;
using Excise.Core.Graphics;
using Excise.Core.Parsing;
using Excise.Core.Primitives;
using SkiaSharp;

namespace Excise.App.Services;

/// <summary>
/// The pages of a TIFF (TIFF 6.0 and its Technical Note 2) as PDF images (#2380): what fax servers,
/// scanners and copiers write. Skia has no TIFF decoder. PDF took its fax, LZW, Deflate and JPEG
/// compression from the same places, so the engine's own filters decode the strips, and the samples
/// go into the PDF at the depth and in the colour space the file has.
/// </summary>
internal sealed class TiffFile
{
    private const int MaxPages = 10_000;

    private readonly byte[] _file;
    private readonly bool _bigEndian;
    private readonly List<Dictionary<int, Entry>> _pages = [];

    private readonly record struct Entry(int Type, uint Count, int Position);

    private static class Tag
    {
        public const int NewSubfileType = 254, Width = 256, Height = 257, BitsPerSample = 258, Compression = 259,
            Photometric = 262, FillOrder = 266, StripOffsets = 273, Orientation = 274, SamplesPerPixel = 277,
            RowsPerStrip = 278, StripByteCounts = 279, XResolution = 282, YResolution = 283, PlanarConfiguration = 284,
            T4Options = 292, ResolutionUnit = 296, Predictor = 317, ColorMap = 320, TileWidth = 322, TileHeight = 323,
            TileOffsets = 324, TileByteCounts = 325, ExtraSamples = 338, SampleFormat = 339, JpegTables = 347;
    }

    private enum Compression
    {
        None = 1, HuffmanRle = 2, Group3 = 3, Group4 = 4, Lzw = 5, Jpeg = 7, Deflate = 8, OldDeflate = 32946, PackBits = 32773,
    }

    private enum Photometric { WhiteIsZero = 0, BlackIsZero = 1, Rgb = 2, Palette = 3, Cmyk = 5, YCbCr = 6 }

    /// <summary>A TIFF, or a BigTIFF, which the constructor refuses by its name.</summary>
    public static bool IsTiff(ReadOnlySpan<byte> file) =>
        file.StartsWith("II*\0"u8) || file.StartsWith("MM\0*"u8) || IsBigTiff(file);

    /// <summary>The variant for files over 4 GB, with 64-bit offsets.</summary>
    private static bool IsBigTiff(ReadOnlySpan<byte> file) =>
        file.StartsWith("II+\0"u8) || file.StartsWith("MM\0+"u8);

    /// <exception cref="InvalidDataException">The file is not a TIFF, or its page list is damaged.</exception>
    public TiffFile(byte[] file)
    {
        _file = file;
        if (!IsTiff(file))
            throw new InvalidDataException("This is not a TIFF file.");
        if (IsBigTiff(file))
            throw new InvalidDataException("This is a BigTIFF file, the TIFF variant for very large files, which Excise can't read. Saving it as an ordinary TIFF may help.");
        _bigEndian = file[0] == (byte)'M';

        var seen = new HashSet<uint>();
        for (var at = U32(Checked(4)); at != 0 && seen.Add(at) && seen.Count <= MaxPages;)
        {
            var count = U16(Checked(at));
            Checked(at + 2L + count * 12L);
            var page = new Dictionary<int, Entry>(count);
            for (var i = 0; i < count; i++)
            {
                var entry = (int)(at + 2 + i * 12);
                page[U16(entry)] = new Entry(U16(entry + 2), U32(entry + 4), entry + 8);
            }
            // Bits 0 and 2 mark a thumbnail of another page and a transparency mask.
            if ((Number(page, Tag.NewSubfileType, 0) & 0b101) == 0)
                _pages.Add(page);
            at = U32((int)(at + 2 + count * 12));
        }
        if (_pages.Count == 0)
            throw new InvalidDataException("This TIFF file has no pages.");
    }

    public int PageCount => _pages.Count;

    /// <summary>The page's size in pixels.</summary>
    public (int Width, int Height) Size(int page) =>
        ((int)Number(_pages[page], Tag.Width, 0), (int)Number(_pages[page], Tag.Height, 0));

    /// <summary>The stated resolution in dots per inch, or null.</summary>
    public (double X, double Y)? Density(int page)
    {
        double x = Rational(_pages[page], Tag.XResolution), y = Rational(_pages[page], Tag.YResolution);
        var perInch = Number(_pages[page], Tag.ResolutionUnit, 2) switch { 2 => 1, 3 => 2.54, _ => 0 };
        return x > 0 && y > 0 && perInch > 0 ? (x * perInch, y * perInch) : null;
    }

    /// <summary>TIFF's orientation values are EXIF's.</summary>
    public SKEncodedOrigin Orientation(int page) =>
        Number(_pages[page], Tag.Orientation, 1) is >= 1 and <= 8 and var value ? (SKEncodedOrigin)value : SKEncodedOrigin.TopLeft;

    /// <summary>The page's picture, ready to embed.</summary>
    /// <exception cref="InvalidDataException">Damaged, too large, or a kind of TIFF Excise does not read.</exception>
    public PdfImage Image(int page)
    {
        var layout = ReadLayout(_pages[page]);
        if (layout.Compression == Compression.Jpeg)
            return Jpeg(layout);
        if (layout is { Compression: Compression.Group4, Chunks.Length: 1, IsTiled: false, Bits: 1, Samples: 1 })
            return PdfImage.FromStream(Group4AsIs(layout), layout.Width, layout.Height);

        var samples = ReadSamples(layout);
        if (layout.Bits == 16)
            samples = HighBytes(samples);
        return layout is { AlphaAt: { } alpha, Photometric: Photometric.Rgb, Bits: >= 8 }
            ? WithAlpha(layout, samples, alpha)
            : PdfImage.FromStream(NewImage(layout, PdfStream.CreateCompressed(DropExtraSamples(layout, samples))), layout.Width, layout.Height);
    }

    // ── What the page says about itself ─────────────────────────────────────

    private sealed record Layout(
        Dictionary<int, Entry> Page, int Width, int Height, int Bits, int Samples, int Colours,
        Compression Compression, Photometric Photometric, bool Planar, bool IsTiled,
        int ChunkWidth, int ChunkHeight, (int Offset, int Length)[] Chunks, int? AlphaAt, bool AlphaIsPremultiplied)
    {
        public int SamplesPerChunkPixel => Planar ? 1 : Samples;
        public int Stride(int width) => (int)(((long)width * SamplesPerChunkPixel * Bits + 7) / 8);
    }

    private Layout ReadLayout(Dictionary<int, Entry> page)
    {
        int width = Size(page, Tag.Width), height = Size(page, Tag.Height);
        if ((long)width * height > ImagePages.MaxDecodedPixels)
            throw new InvalidDataException($"The TIFF page is too large: {width} x {height} pixels.");

        var samples = Number(page, Tag.SamplesPerPixel, 1);
        var bits = Numbers(page, Tag.BitsPerSample) is { Length: > 0 } stated ? stated : [1];
        if (samples is < 1 or > 16 || bits.Any(b => b != bits[0]) || bits[0] is not (1 or 2 or 4 or 8 or 16))
            throw Unsupported($"{string.Join('/', bits)} bits per sample");
        if (Number(page, Tag.SampleFormat, 1) != 1)
            throw Unsupported("samples that are not whole numbers");

        var compression = (Compression)Number(page, Tag.Compression, 1);
        if (!Enum.IsDefined(compression))
            throw Unsupported($"compression {(int)compression}");
        var photometric = (Photometric)Number(page, Tag.Photometric, (int)Photometric.WhiteIsZero);
        if (!Enum.IsDefined(photometric) || (photometric == Photometric.YCbCr && compression != Compression.Jpeg))
            throw Unsupported($"colour kind {(int)photometric}");

        var colours = photometric switch
        {
            Photometric.Rgb or Photometric.YCbCr => 3,
            Photometric.Cmyk => 4,
            _ => 1,
        };
        var extra = Numbers(page, Tag.ExtraSamples);
        if (samples < colours || (samples > colours && bits[0] < 8) || (photometric == Photometric.Palette && bits[0] > 8))
            throw Unsupported($"{samples} samples of {bits[0]} bits for colour kind {(int)photometric}");
        // A damaged file can describe more extra samples than it has.
        var alphaAt = Array.FindIndex(extra, 0, Math.Min(extra.Length, samples - colours), kind => kind is 1 or 2);

        var tiled = page.ContainsKey(Tag.TileOffsets);
        var chunkWidth = tiled ? Size(page, Tag.TileWidth) : width;
        var chunkHeight = tiled
            ? Size(page, Tag.TileHeight)
            : (int)Math.Clamp((long)(uint)Number(page, Tag.RowsPerStrip, height), 1, height);
        if (tiled && (chunkWidth % 16 != 0 || (long)chunkWidth * chunkHeight > ImagePages.MaxDecodedPixels))
            throw new InvalidDataException("The TIFF page's tiles have an impossible size.");
        var planar = Number(page, Tag.PlanarConfiguration, 1) == 2 && samples > 1;
        if (planar && (bits[0] < 8 || compression == Compression.Jpeg))
            throw Unsupported("separate colour planes of this kind");

        var offsets = Numbers(page, tiled ? Tag.TileOffsets : Tag.StripOffsets);
        var lengths = Numbers(page, tiled ? Tag.TileByteCounts : Tag.StripByteCounts);
        var needed = (long)Ceiling(width, chunkWidth) * Ceiling(height, chunkHeight) * (planar ? samples : 1);
        if (offsets.Length < needed)
            throw new InvalidDataException("The TIFF page's data is incomplete.");
        var chunks = new (int, int)[needed];
        for (var i = 0; i < needed; i++)
        {
            // Unsigned in the file; the array is under 2 GB. A missing or overlong count runs to the end.
            var offset = Checked((uint)offsets[i]);
            var length = i < lengths.Length ? (uint)lengths[i] : uint.MaxValue;
            chunks[i] = (offset, (int)Math.Min(length, _file.Length - (long)offset));
        }

        return new Layout(page, width, height, bits[0], samples, colours, compression, photometric, planar, tiled,
            chunkWidth, chunkHeight, chunks, alphaAt < 0 ? null : colours + alphaAt, alphaAt >= 0 && extra[alphaAt] == 1);
    }

    // ── Samples ─────────────────────────────────────────────────────────────

    /// <summary>Every strip or tile decoded and laid side by side: rows padded to bytes, samples interleaved.</summary>
    private byte[] ReadSamples(Layout layout)
    {
        var pixelBits = layout.Samples * layout.Bits;
        var stride = ((long)layout.Width * pixelBits + 7) / 8;
        if (stride * layout.Height > int.MaxValue)
            throw new InvalidDataException("The TIFF page is too large.");
        var result = new byte[stride * layout.Height];
        if (layout.Photometric == Photometric.BlackIsZero)
            Array.Fill(result, (byte)0xFF); // what a truncated file leaves out is white, not black

        int across = Ceiling(layout.Width, layout.ChunkWidth), down = Ceiling(layout.Height, layout.ChunkHeight);
        for (var i = 0; i < layout.Chunks.Length; i++)
        {
            int plane = i / (across * down), row = i % (across * down) / across, column = i % across;
            var top = row * layout.ChunkHeight;
            var rows = layout.IsTiled ? layout.ChunkHeight : Math.Min(layout.ChunkHeight, layout.Height - top);
            var chunk = DecodeChunk(layout, layout.Chunks[i], rows);
            var chunkStride = layout.Stride(layout.ChunkWidth);

            for (var y = 0; y < Math.Min(rows, layout.Height - top); y++)
            {
                var from = y * chunkStride;
                if (from >= chunk.Length)
                    break;
                var to = (top + y) * stride;
                if (layout.Planar)
                {
                    int size = layout.Bits / 8, left = column * layout.ChunkWidth;
                    for (var x = 0; x < Math.Min(layout.ChunkWidth, layout.Width - left) && from + (x + 1) * size <= chunk.Length; x++)
                        for (var b = 0; b < size; b++)
                            result[to + ((left + x) * layout.Samples + plane) * size + b] = chunk[from + x * size + b];
                }
                else
                {
                    // Tiles are a multiple of 16 pixels wide, so each starts on a byte.
                    var left = (int)((long)column * layout.ChunkWidth * pixelBits / 8);
                    var length = Math.Min(Math.Min(chunkStride, (int)stride - left), chunk.Length - from);
                    Buffer.BlockCopy(chunk, from, result, (int)to + left, length);
                }
            }
        }
        return result;
    }

    private byte[] DecodeChunk(Layout layout, (int Offset, int Length) chunk, int rows)
    {
        var data = _file.AsSpan(chunk.Offset, chunk.Length).ToArray();
        // At every depth and before decompression, as libtiff does it. JPEG strips, which never come here, are not turned.
        if (Number(layout.Page, Tag.FillOrder, 1) == 2)
            ReverseBits(data);
        var stride = layout.Stride(layout.ChunkWidth);
        var size = (long)stride * rows;
        if (size > StreamDecodeLimits.MaxDecompressedBytes)
            throw new InvalidDataException("The TIFF page is too large.");

        byte[] decoded;
        try
        {
            decoded = layout.Compression switch
            {
                Compression.None => data,
                Compression.PackBits => UnpackBits(data, (int)size),
                Compression.Lzw when data is [0, 1 or 3, ..] => throw Unsupported("the LZW compression of TIFF 5"),
                Compression.Lzw => LzwFilterDecoder.Decode(data, default, Math.Max(size, 1 << 16) * 2),
                Compression.Deflate or Compression.OldDeflate => FlateFilterDecoder.DecodeFlateData(data, Math.Max(size, 1 << 16) * 2),
                _ => new CcittFaxFilterDecoder().Decode(data, new PdfFilterDecodeContext(FaxParameters(layout, rows), null)),
            };
        }
        catch (PdfParseException ex)
        {
            throw new InvalidDataException("The TIFF page's data is damaged.", ex);
        }
        if (decoded.Length == 0)
            throw new InvalidDataException("The TIFF page's data is damaged.");
        if (Number(layout.Page, Tag.Predictor, 1) == 2 && layout.Compression is Compression.Lzw or Compression.Deflate or Compression.OldDeflate)
            UndoDifferences(layout, decoded, stride);
        return decoded;
    }

    /// <summary>The same coding as PDF's CCITTFaxDecode (§7.4.6); 1 is black, as TIFF has it.</summary>
    private PdfDictionary FaxParameters(Layout layout, int rows)
    {
        if (layout is not { Bits: 1, SamplesPerChunkPixel: 1 })
            throw Unsupported("fax compression of colour");
        var parameters = new PdfDictionary();
        parameters.SetInt("K", layout.Compression switch
        {
            Compression.Group4 => -1,
            Compression.Group3 when (Number(layout.Page, Tag.T4Options, 0) & 1) != 0 => 1,
            _ => 0,
        });
        parameters.SetInt("Columns", layout.ChunkWidth);
        parameters.SetInt("Rows", rows);
        parameters.SetBool("BlackIs1", true);
        if (layout.Compression == Compression.HuffmanRle)
            parameters.SetBool("EncodedByteAlign", true);
        return parameters;
    }

    /// <summary>TIFF predictor 2: each sample is stored as its difference from the one to its left.</summary>
    private void UndoDifferences(Layout layout, byte[] data, int stride)
    {
        var step = layout.SamplesPerChunkPixel;
        if (layout.Bits is not (8 or 16))
            throw Unsupported($"a predictor on {layout.Bits}-bit samples");
        for (var row = 0; row < data.Length; row += stride)
        {
            var end = Math.Min(row + stride, data.Length);
            if (layout.Bits == 8)
            {
                for (var i = row + step; i < end; i++)
                    data[i] += data[i - step];
                continue;
            }
            for (var i = row + step * 2; i + 1 < end; i += 2)
            {
                var sum = (ushort)(U16(data, i) + U16(data, i - step * 2));
                if (_bigEndian)
                    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(i), sum);
                else
                    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i), sum);
            }
        }
    }

    private static byte[] UnpackBits(byte[] data, int size)
    {
        var result = new byte[size];
        int from = 0, to = 0;
        while (from < data.Length && to < size)
        {
            var n = (sbyte)data[from++];
            if (n >= 0)
            {
                var length = Math.Min(Math.Min(n + 1, data.Length - from), size - to);
                Array.Copy(data, from, result, to, length);
                (from, to) = (from + n + 1, to + length);
            }
            else if (n != -128 && from < data.Length)
            {
                var length = Math.Min(1 - n, size - to);
                Array.Fill(result, data[from++], to, length);
                to += length;
            }
        }
        return to == 0 ? [] : result;
    }

    private byte[] HighBytes(byte[] samples)
    {
        var result = new byte[samples.Length / 2];
        for (var i = 0; i < result.Length; i++)
            result[i] = samples[i * 2 + (_bigEndian ? 0 : 1)];
        return result;
    }

    // ── The PDF image ───────────────────────────────────────────────────────

    private static byte[] DropExtraSamples(Layout layout, byte[] samples)
    {
        if (layout.Samples == layout.Colours)
            return samples;
        var result = new byte[(long)layout.Width * layout.Height * layout.Colours];
        for (int from = 0, to = 0; to < result.Length; from += layout.Samples, to += layout.Colours)
            Array.Copy(samples, from, result, to, layout.Colours);
        return result;
    }

    private static PdfImage WithAlpha(Layout layout, byte[] samples, int alphaAt)
    {
        var pixels = layout.Width * layout.Height;
        byte[] rgb = new byte[pixels * 3], alpha = new byte[pixels];
        for (var i = 0; i < pixels; i++)
        {
            var from = i * layout.Samples;
            var a = alpha[i] = samples[from + alphaAt];
            for (var c = 0; c < 3; c++)
            {
                var value = samples[from + c];
                rgb[i * 3 + c] = layout.AlphaIsPremultiplied && a is > 0 and < 255
                    ? (byte)Math.Min(255, (value * 255 + a / 2) / a)
                    : value;
            }
        }
        return PdfImage.FromRgb(layout.Width, layout.Height, rgb, alpha);
    }

    private PdfStream NewImage(Layout layout, PdfStream image)
    {
        PdfImageXObject.NewImage(image, layout.Width, layout.Height, layout.Photometric switch
        {
            Photometric.Rgb => "DeviceRGB",
            Photometric.Cmyk => "DeviceCMYK",
            _ => "DeviceGray",
        });
        image.SetInt("BitsPerComponent", Math.Min(layout.Bits, 8));
        if (layout.Photometric == Photometric.WhiteIsZero)
            image["Decode"] = new PdfArray(new PdfObject[] { new PdfInteger(1), new PdfInteger(0) });
        if (layout.Photometric == Photometric.Palette)
            image["ColorSpace"] = Palette(layout);
        return image;
    }

    /// <summary>TIFF lists all reds, then greens, then blues, 16 bits each; §8.6.6.3 wants RGB triples of bytes.</summary>
    private PdfArray Palette(Layout layout)
    {
        var map = Numbers(layout.Page, Tag.ColorMap);
        var count = 1 << layout.Bits;
        if (map.Length < count * 3)
            throw new InvalidDataException("The TIFF page's colour table is incomplete.");
        // Some writers fill the table with 8-bit values.
        var shift = map.All(v => v < 256) ? 0 : 8;
        var table = new byte[count * 3];
        for (var i = 0; i < count; i++)
            for (var c = 0; c < 3; c++)
                table[i * 3 + c] = (byte)(map[c * count + i] >> shift);
        return new PdfArray(new PdfObject[]
        {
            new PdfName("Indexed"), new PdfName("DeviceRGB"), new PdfInteger(count - 1), new PdfString(table),
        });
    }

    /// <summary>A whole Group 4 page, the usual scan or fax: its bytes are already what a PDF holds.</summary>
    private PdfStream Group4AsIs(Layout layout)
    {
        var (offset, length) = layout.Chunks[0];
        var data = _file.AsSpan(offset, length).ToArray();
        if (Number(layout.Page, Tag.FillOrder, 1) == 2)
            ReverseBits(data);
        var image = new PdfDictionary();
        image.SetName("Filter", "CCITTFaxDecode");
        image["DecodeParms"] = FaxParameters(layout, layout.Height);
        return NewImage(layout, new PdfStream(image, data));
    }

    /// <summary>
    /// JPEG strips or tiles (Technical Note 2). One that is the whole page goes in as it is; several are
    /// decoded and joined. Each is given the shared tables, and an Adobe marker with the colour kind the
    /// TIFF states, because nothing else in the JPEG says it.
    /// </summary>
    private PdfImage Jpeg(Layout layout)
    {
        if (layout.Bits != 8 || layout.Samples is not (1 or 3))
            throw Unsupported("a JPEG of this kind");
        var tables = layout.Page.TryGetValue(Tag.JpegTables, out var entry) && TypeSize(entry.Type) == 1
            ? _file.AsSpan(DataPosition(entry), (int)entry.Count).ToArray()
            : [];
        byte[] adobe =
        [
            0xFF, 0xEE, 0, 14, (byte)'A', (byte)'d', (byte)'o', (byte)'b', (byte)'e', 0, 100, 0, 0, 0, 0,
            (byte)(layout.Photometric == Photometric.YCbCr ? 1 : 0),
        ];
        byte[] Whole((int Offset, int Length) chunk) =>
        [
            0xFF, 0xD8,
            .. layout.Samples == 3 ? adobe : [],
            .. tables.Length > 4 ? tables.AsSpan(2, tables.Length - 4) : [],
            .. _file.AsSpan(chunk.Offset, chunk.Length) is [0xFF, 0xD8, ..] and var jpeg
                ? jpeg[2..]
                : throw new InvalidDataException("The TIFF page's data is damaged."),
        ];

        if (layout.Chunks.Length == 1)
        {
            try
            {
                var image = PdfImage.FromJpeg(JpegMetadata.Strip(Whole(layout.Chunks[0])));
                if (image.Width == layout.Width && image.Height == layout.Height)
                    return image;
            }
            catch (ArgumentException)
            {
                // A coding PDF readers do not decode: decoded below.
            }
        }

        var rgb = new byte[layout.Width * layout.Height * 3];
        Array.Fill(rgb, (byte)0xFF);
        var across = Ceiling(layout.Width, layout.ChunkWidth);
        for (var i = 0; i < layout.Chunks.Length; i++)
        {
            int left = i % across * layout.ChunkWidth, top = i / across * layout.ChunkHeight;
            using var codec = SKCodec.Create(new MemoryStream(Whole(layout.Chunks[i]), writable: false));
            using var bitmap = (codec == null || (long)codec.Info.Width * codec.Info.Height > ImagePages.MaxDecodedPixels
                    ? null
                    : SKBitmap.Decode(codec))
                ?? throw new InvalidDataException("The TIFF page's data is damaged.");
            var (pixels, _) = PdfImagePixelConverter.Extract(bitmap);
            var width = Math.Min(Math.Min(bitmap.Width, layout.ChunkWidth), layout.Width - left);
            for (var y = 0; y < Math.Min(Math.Min(bitmap.Height, layout.ChunkHeight), layout.Height - top); y++)
                Array.Copy(pixels, y * bitmap.Width * 3, rgb, ((top + y) * layout.Width + left) * 3, width * 3);
        }
        return PdfImage.FromRgb(layout.Width, layout.Height, rgb);
    }

    // ── Reading ─────────────────────────────────────────────────────────────

    private static void ReverseBits(byte[] data)
    {
        for (var i = 0; i < data.Length; i++)
        {
            int b = data[i];
            b = (b >> 4) | (b << 4);
            b = ((b & 0xCC) >> 2) | ((b & 0x33) << 2);
            data[i] = (byte)(((b & 0xAA) >> 1) | ((b & 0x55) << 1));
        }
    }

    private static int Ceiling(int value, int by) => (value - 1) / by + 1;

    private int Size(Dictionary<int, Entry> page, int tag) =>
        Number(page, tag, 0) is > 0 and var size
            ? size
            : throw new InvalidDataException("The TIFF page does not state its size.");

    private int Number(Dictionary<int, Entry> page, int tag, int fallback) =>
        Numbers(page, tag) is [var first, ..] ? first : fallback;

    private int[] Numbers(Dictionary<int, Entry> page, int tag)
    {
        if (!page.TryGetValue(tag, out var entry) || TypeSize(entry.Type) is not (1 or 2 or 4))
            return [];
        var size = TypeSize(entry.Type);
        var at = DataPosition(entry);
        var values = new int[entry.Count];
        for (var i = 0; i < values.Length; i++, at += size)
            values[i] = size switch { 1 => _file[at], 2 => U16(at), _ => (int)U32(at) };
        return values;
    }

    private double Rational(Dictionary<int, Entry> page, int tag)
    {
        if (!page.TryGetValue(tag, out var entry) || entry is not { Type: 5, Count: > 0 })
            return 0;
        var at = DataPosition(entry);
        return U32(at + 4) is > 0 and var below ? (double)U32(at) / below : 0;
    }

    /// <summary>BYTE, UNDEFINED; SHORT; LONG, IFD; RATIONAL. Other types hold nothing read here.</summary>
    private static int TypeSize(int type) => type switch { 1 or 7 => 1, 3 => 2, 4 or 13 => 4, 5 => 8, _ => 0 };

    /// <summary>Values of up to four bytes are in the entry itself.</summary>
    private int DataPosition(Entry entry)
    {
        var length = (long)entry.Count * TypeSize(entry.Type);
        long at = length <= 4 ? entry.Position : U32(entry.Position);
        if (at + length > _file.Length)
            throw new InvalidDataException("The TIFF file is cut short.");
        return (int)at;
    }

    private int Checked(long position) =>
        position >= 0 && position + 4 <= _file.Length
            ? (int)position
            : throw new InvalidDataException("The TIFF file is cut short.");

    private ushort U16(int at) => U16(_file, at);

    private ushort U16(byte[] data, int at) => _bigEndian
        ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at))
        : BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));

    private uint U32(int at) => _bigEndian
        ? BinaryPrimitives.ReadUInt32BigEndian(_file.AsSpan(at))
        : BinaryPrimitives.ReadUInt32LittleEndian(_file.AsSpan(at));

    private static InvalidDataException Unsupported(string what) =>
        new($"The TIFF file uses {what}, which Excise can't read.");
}
