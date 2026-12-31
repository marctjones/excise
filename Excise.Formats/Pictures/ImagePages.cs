using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Excise.Annotations;
using Excise.Core.Document;
using Excise.Core.Localization;
using Excise.Drawing;
using Excise.Objects.Localization;
using Excise.Objects.Pictures;
using Excise.Rendering;
using Excise.Rendering.Images.Decoding;
using SkiaSharp;

namespace Excise.Formats.Pictures;

/// <summary>
/// Image files as PDF pages (#2375): one page per image, the image filling it, and
/// one for each page of a TIFF (#2380). A JPEG goes in as it
/// is, without recompressing, but without its metadata: a phone photo carries the place it was taken.
/// </summary>
internal static class ImagePages
{
    /// <summary>The largest image decoded, in pixels. A JPEG is embedded without decoding, so it has no limit.</summary>
    internal const long MaxDecodedPixels = PixelFile.MaxPixels;

    /// <summary>US Letter: a page made from an image with no usable resolution is no larger than this.</summary>
    private const double LetterShortSide = 612, LetterLongSide = 792;

    /// <summary>
    /// The resolutions taken at their word. Phones and screenshots state 72 or 96, which says
    /// nothing about size: a 12-megapixel photo would be a page 56 inches wide.
    /// </summary>
    private const double LowestStatedDpi = 100, HighestStatedDpi = 4800;

    /// <summary>A fax in standard resolution is 204 dots an inch across and only 98 down.</summary>
    private const double LowestOtherDpi = 50;

    /// <summary>Extensions offered in the file pickers and accepted as pages.</summary>
    public static IReadOnlyList<string> Extensions { get; } =
        [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp", ".tif", ".tiff"];

    public static bool IsImage(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>How many pages <see cref="ToDocument"/> makes, without decoding the image.</summary>
    public static int CountPages(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (TiffFile.IsTiff(bytes))
            return new TiffFile(bytes).PageCount;
        if (OpenPixels(bytes, path) != null || JpegPictureDecoder.ReadHeader(bytes) != null)
            return 1;
        using var codec = OpenCodec(bytes) ?? throw Unreadable(path);
        return 1;
    }

    /// <summary>A new document with a page for the image at <paramref name="path"/>, or for each page of a TIFF.</summary>
    /// <exception cref="InvalidDataException">The file is not an image Excise can read, or is too large.</exception>
    public static PdfDocument ToDocument(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var document = PdfDocument.CreateNew();
        try
        {
            AddPages(document, bytes, path);
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    /// <summary>The picture itself, to put on a page that exists (#2462): the first page of a TIFF.</summary>
    /// <exception cref="InvalidDataException">The file is not an image Excise can read, or is too large.</exception>
    public static PdfPicture ToPicture(string path)
    {
        var (image, origin, dpi) = ReadFirst(File.ReadAllBytes(path), path);
        var (width, height) = ShownSize(image, origin, dpi);
        return new PdfPicture(image, Placement(origin, 1, 1), width, height);
    }

    /// <summary>The picture as it is stored, which way it is shown and its stated resolution: the first page of a TIFF.</summary>
    /// <exception cref="InvalidDataException">The bytes are not an image Excise can read, or one that is too large.</exception>
    internal static (PdfImage Image, SKEncodedOrigin Origin, (double X, double Y)? Dpi) ReadFirst(byte[] bytes, string path)
    {
        if (!TiffFile.IsTiff(bytes))
            return Read(bytes, path);
        var tiff = new TiffFile(bytes);
        return (tiff.Image(0), tiff.Orientation(0), tiff.Density(0));
    }

    private static (PdfImage Image, SKEncodedOrigin Origin, (double X, double Y)? Dpi) Read(byte[] bytes, string path)
    {
        if (OpenPixels(bytes, path) is { } file)
        {
            ThrowIfTooLarge(file.Width, file.Height, path);
            try
            {
                var pixels = file.Decode();
                return (PdfImage.FromRgb(pixels.Width, pixels.Height, pixels.Rgb, pixels.Alpha), SKEncodedOrigin.TopLeft, ImageFileDensity.Read(bytes));
            }
            catch (InvalidDataException ex)
            {
                throw Unreadable(path, ex);
            }
        }
        if (JpegPictureDecoder.ReadHeader(bytes) is { } jpeg)
            return (TryEmbedJpeg(bytes) ?? DecodeJpeg(bytes, jpeg, path),
                (SKEncodedOrigin)JpegSegmentReader.ReadOrientation(bytes), ImageFileDensity.Read(bytes));
        using var codec = OpenCodec(bytes) ?? throw Unreadable(path);
        return (Decode(codec, path), codec.EncodedOrigin, ImageFileDensity.Read(bytes));
    }

    private static PdfImage DecodeJpeg(byte[] bytes, JpegPictureDecoder.Header header, string path)
    {
        ThrowIfTooLarge(header.Width, header.Height, path);
        var (rgb, width, height) = JpegPictureDecoder.DecodeRgb(bytes, MaxDecodedPixels) ?? throw Unreadable(path);
        return PdfImage.FromRgb(width, height, rgb);
    }

    private static void AddPages(PdfDocument document, byte[] bytes, string path)
    {
        if (TiffFile.IsTiff(bytes))
        {
            var tiff = new TiffFile(bytes);
            for (var i = 0; i < tiff.PageCount; i++)
                AddPage(document, tiff.Image(i), tiff.Orientation(i), tiff.Density(i));
            return;
        }

        var (image, origin, dpi) = Read(bytes, path);
        AddPage(document, image, origin, dpi);
    }

    private static void AddPage(PdfDocument document, PdfImage image, SKEncodedOrigin origin, (double X, double Y)? dpi)
    {
        var (width, height) = ShownSize(image, origin, dpi);
        var page = document.Pages.AddBlank(width, height);
        using var graphics = page.GetGraphics();
        var (a, b, c, d2, e, f) = Placement(origin, width, height);
        graphics.Transform(a, b, c, d2, e, f);
        graphics.DrawImage(image, 0, 0, 1, 1);
        graphics.Flush();
    }

    private static (double Width, double Height) ShownSize(PdfImage image, SKEncodedOrigin origin, (double X, double Y)? dpi)
    {
        var turned = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        // The stated resolution belongs to the stored rows and columns, which a turn swaps.
        return turned
            ? PageSize(image.Height, image.Width, dpi is { } d ? (d.Y, d.X) : null)
            : PageSize(image.Width, image.Height, dpi);
    }

    /// <summary>
    /// The page for an image shown at <paramref name="pixelWidth"/> x <paramref name="pixelHeight"/>:
    /// its true size when the file states a real resolution, as scanners do; otherwise 96 pixels to
    /// the inch, shrunk to fit a Letter page the same way up.
    /// </summary>
    internal static (double Width, double Height) PageSize(int pixelWidth, int pixelHeight, (double X, double Y)? dpi)
    {
        if (dpi is { X: >= LowestOtherDpi and <= HighestStatedDpi, Y: >= LowestOtherDpi and <= HighestStatedDpi } stated
            && Math.Max(stated.X, stated.Y) >= LowestStatedDpi)
            return (pixelWidth * 72 / stated.X, pixelHeight * 72 / stated.Y);

        double width = pixelWidth * 0.75, height = pixelHeight * 0.75;
        var scale = Math.Min(1, Math.Min(
            LetterShortSide / Math.Min(width, height), LetterLongSide / Math.Max(width, height)));
        return (width * scale, height * scale);
    }

    /// <summary>
    /// The matrix that lays the stored image (the unit square, §8.9.5) on the page the way its
    /// EXIF orientation says to show it. The names give where the first row and column are shown.
    /// </summary>
    private static (double A, double B, double C, double D, double E, double F) Placement(
        SKEncodedOrigin origin, double w, double h) => origin switch
        {
            SKEncodedOrigin.TopRight => (-w, 0, 0, h, w, 0),
            SKEncodedOrigin.BottomRight => (-w, 0, 0, -h, w, h),
            SKEncodedOrigin.BottomLeft => (w, 0, 0, -h, 0, h),
            SKEncodedOrigin.LeftTop => (0, -h, -w, 0, w, h),
            SKEncodedOrigin.RightTop => (0, -h, w, 0, 0, h),
            SKEncodedOrigin.RightBottom => (0, h, w, 0, 0, 0),
            SKEncodedOrigin.LeftBottom => (0, h, -w, 0, w, 0),
            _ => (w, 0, 0, h, 0, 0),
        };

    /// <summary>The JPEG as it is; null for a kind that PDF readers do not decode (arithmetic) or that needs its colours explained (CMYK).</summary>
    private static PdfImage? TryEmbedJpeg(byte[] bytes)
    {
        try
        {
            return PdfImage.FromJpeg(JpegMetadata.Strip(bytes));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Skia's decoder for a picture file that Excise has no reader for, which leaves WebP. Null when it knows none.
    /// A JPEG that <see cref="JpegPictureDecoder"/> refused is refused here too. Skia gets the bytes and not a .NET stream:
    /// for a damaged BMP it asks to skip more than two gigabytes, SkiaSharp's stream throws inside Skia, and that
    /// ends the whole program.
    /// </summary>
    internal static SKCodec? OpenCodec(byte[] bytes)
    {
        if (JpegPictureDecoder.IsJpeg(bytes))
            return null;
        using var data = SKData.CreateCopy(bytes);
        return SKCodec.Create(data);
    }

    private static PdfImage Decode(SKCodec codec, string path)
    {
        ThrowIfTooLarge(codec.Info.Width, codec.Info.Height, path);
        using var bitmap = SKBitmap.Decode(codec) ?? throw Unreadable(path);
        var (rgb, alpha) = PdfImagePixelConverter.Extract(bitmap);
        return PdfImage.FromRgb(bitmap.Width, bitmap.Height, rgb, alpha);
    }

    /// <summary>A PNG, BMP or GIF, which Excise decodes itself; null for another kind, which Skia decodes.</summary>
    private static PixelFile? OpenPixels(byte[] bytes, string path)
    {
        try
        {
            return PixelFile.Open(bytes);
        }
        catch (InvalidDataException ex)
        {
            throw Unreadable(path, ex);
        }
    }

    private static void ThrowIfTooLarge(int width, int height, string path)
    {
        if ((long)width * height > MaxDecodedPixels)
            throw new InvalidDataException(MessageText.Format(Messages.IsTooLargeXPixels, Path.GetFileName(path), width, height));
    }

    private static InvalidDataException Unreadable(string path, Exception? inner = null) =>
        new(MessageText.Format(Messages.IsNotAnImageExciseCan, Path.GetFileName(path)), inner);
}
