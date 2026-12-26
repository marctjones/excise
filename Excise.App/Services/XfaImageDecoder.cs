using System.Buffers.Binary;
using System.IO;
using Excise.Core.Xfa;
using SkiaSharp;

namespace Excise.App.Services;

/// <summary>
/// Decodes XFA form images that are not JPEG (#1575) with SkiaSharp, which the app already
/// ships: Core takes raw pixels and never grows an image-format dependency. PNG, BMP (1-bit
/// included) and GIF decode. SkiaSharp has no TIFF codec, so a TIFF goes through <see cref="TiffFile"/>.
/// Any other format is refused before a decoder is created (#2711).
/// </summary>
internal sealed class XfaImageDecoder : IXfaImageDecoder
{
    public static readonly XfaImageDecoder Instance = new();

    public (int Width, int Height)? ReadSize(byte[] bytes)
    {
        try
        {
            if (TiffFile.IsTiff(bytes))
                return new TiffFile(bytes).Size(0);
            if (!IsPngBmpOrGif(bytes))
                return null;
            // SKBitmap.Decode(byte[]) throws on bytes no codec opens; SKCodec.Create returns null.
            using var codec = SKCodec.Create(new MemoryStream(WithPixelOffset(bytes), writable: false));
            return codec == null ? null : (codec.Info.Width, codec.Info.Height);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    public XfaDecodedImage? Decode(byte[] bytes)
    {
        try
        {
            if (TiffFile.IsTiff(bytes))
                return DecodeTiff(new TiffFile(bytes));
            if (!IsPngBmpOrGif(bytes))
                return null;
            using var codec = SKCodec.Create(new MemoryStream(WithPixelOffset(bytes), writable: false));
            if (codec == null)
                return null;
            using var bitmap = SKBitmap.Decode(codec);
            if (bitmap == null || bitmap.Width <= 0 || bitmap.Height <= 0)
                return null;

            int width = bitmap.Width, height = bitmap.Height;
            var (rgb, alpha) = PdfImagePixelConverter.Extract(bitmap);
            return new XfaDecodedImage(width, height, rgb, alpha);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // One undecodable image must not fail the whole form's layout.
            return null;
        }
    }

    /// <summary>PNG, BMP or GIF, the formats this decoder says it supports besides TIFF.</summary>
    internal static bool IsPngBmpOrGif(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47])
        || bytes.StartsWith("BM"u8)
        || bytes.StartsWith("GIF8"u8);

    /// <summary>
    /// A BMP that says its pixels start at byte 0, as Adobe's form designer writes them (the logos of the
    /// HSBC and Ohio forms), with the offset its header implies: SkiaSharp refuses it otherwise.
    /// </summary>
    private static byte[] WithPixelOffset(byte[] bytes)
    {
        const int fileHeader = 14, infoHeader = 40;
        if (bytes.Length < fileHeader + infoHeader || bytes[0] != 'B' || bytes[1] != 'M'
            || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(10)) != 0)
            return bytes;
        long header = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(14));
        if (header < infoHeader)
            return bytes;
        int bitsPerPixel = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(28));
        long colours = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(46));
        if (colours == 0 && bitsPerPixel <= 8)
            colours = 1L << bitsPerPixel;
        const uint bitFields = 3;
        long masks = header == infoHeader && BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(30)) == bitFields ? 12 : 0;
        long offset = fileHeader + header + masks + 4 * colours;
        if (offset >= bytes.Length)
            return bytes;
        var copy = (byte[])bytes.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(10), (uint)offset);
        return copy;
    }

    private static XfaDecodedImage? DecodeTiff(TiffFile tiff)
    {
        // A turned picture would be drawn on its side: left out and reported instead.
        if (tiff.Orientation(0) != SKEncodedOrigin.TopLeft)
            return null;
        var image = tiff.Image(0);
        return new XfaDecodedImage(image.Width, image.Height, [], null) { Image = image, Dpi = tiff.Density(0) };
    }
}
