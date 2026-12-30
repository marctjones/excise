using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using BitMiracle.LibJpeg.Classic;
using Excise.Core.Document;
using Excise.Objects.Pictures;
using Excise.TestSupport;
using AwesomeAssertions;
using Excise.Formats.Pictures;
using Excise.ReferenceTools;
using SkiaSharp;
using Xunit;

namespace Excise.Formats.Tests.Pictures;

/// <summary>
/// Images as PDF pages (#2375), judged by qpdf and mutool on the saved file: the picture the right
/// way up for every EXIF orientation, a sensible page size, and no photo metadata in the PDF.
/// </summary>
public sealed class ImagePagesTests : IDisposable
{
    private static readonly SKColor Red = new(220, 30, 30), Green = new(30, 180, 30), Blue = new(30, 30, 220), Yellow = new(230, 220, 40);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-imagepages-{Guid.NewGuid():N}");

    public ImagePagesTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* best effort */ } }

    /// <summary>Red top-left, green top-right, blue bottom-left, yellow bottom-right.</summary>
    private static byte[] Quadrants(int width, int height, SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            void Fill(SKColor color, float x, float y)
            {
                using var paint = new SKPaint { Color = color };
                canvas.DrawRect(x, y, width / 2f, height / 2f, paint);
            }
            Fill(Red, 0, 0);
            Fill(Green, width / 2f, 0);
            Fill(Blue, 0, height / 2f);
            Fill(Yellow, width / 2f, height / 2f);
        }
        using var data = bitmap.Encode(format, 95);
        return data.ToArray();
    }

    private static byte[] Segment(byte marker, byte[] body)
    {
        var segment = new byte[body.Length + 4];
        segment[0] = 0xFF;
        segment[1] = marker;
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(2), (ushort)(body.Length + 2));
        body.CopyTo(segment, 4);
        return segment;
    }

    /// <summary>EXIF with one IFD entry, Orientation, and a trailing marker word standing in for the GPS block.</summary>
    private static byte[] Exif(int orientation, string trailing = "")
    {
        byte[] ifd = [(byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0, 0, 0, 0, 0];
        return Segment(0xE1, [.. "Exif\0\0"u8, .. ifd, .. Encoding.ASCII.GetBytes(trailing)]);
    }

    private static byte[] InsertAfterSoi(byte[] jpeg, params byte[][] segments) =>
        [0xFF, 0xD8, .. segments.SelectMany(s => s), .. jpeg.AsSpan(2)];

    private string Convert(string name, byte[] image)
    {
        var source = Path.Combine(_dir, name);
        File.WriteAllBytes(source, image);
        var output = source + ".pdf";
        using var document = ImagePages.ToDocument(source);
        document.Save(output);
        return output;
    }

    private static SKBitmap Render(string pdf, int dpi = 72)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        return MutoolReferenceRenderer.RenderPage(pdf, 1, dpi)!;
    }

    private static string Nearest(SKBitmap page, double x, double y)
    {
        var c = page.GetPixel((int)(page.Width * x), (int)(page.Height * y));
        return new[] { ("red", Red), ("green", Green), ("blue", Blue), ("yellow", Yellow), ("white", SKColors.White) }
            .MinBy(k => Math.Abs(k.Item2.Red - c.Red) + Math.Abs(k.Item2.Green - c.Green) + Math.Abs(k.Item2.Blue - c.Blue)).Item1;
    }

    private static string[] Corners(SKBitmap page) =>
        [Nearest(page, .25, .25), Nearest(page, .75, .25), Nearest(page, .25, .75), Nearest(page, .75, .75)];

    // TIFF 6.0 "Orientation": which side row 0 and column 0 are shown on.
    [Theory]
    [InlineData(1, "red,green,blue,yellow")]
    [InlineData(2, "green,red,yellow,blue")]
    [InlineData(3, "yellow,blue,green,red")]
    [InlineData(4, "blue,yellow,red,green")]
    [InlineData(5, "red,blue,green,yellow")]
    [InlineData(6, "blue,red,yellow,green")]
    [InlineData(7, "yellow,green,blue,red")]
    [InlineData(8, "green,yellow,red,blue")]
    public void Jpeg_IsShownTheWayItsExifOrientationSays(int orientation, string corners)
    {
        var jpeg = InsertAfterSoi(Quadrants(400, 200, SKEncodedImageFormat.Jpeg), Exif(orientation));

        using var page = Render(Convert("photo.jpg", jpeg));

        Corners(page).Should().Equal(corners.Split(','));
        (page.Width > page.Height).Should().Be(orientation <= 4, "orientations 5 to 8 turn a wide image upright");
    }

    // A PDF would need the inks' colour space, so this kind is decoded. Adobe's programs write the inks inverted.
    [Fact]
    public void CmykJpeg_ShowsItsColours_TheWayItsExifOrientationSays()
    {
        using var output = new MemoryStream();
        var compressor = new jpeg_compress_struct();
        compressor.jpeg_stdio_dest(output);
        (compressor.Image_width, compressor.Image_height) = (400, 200);
        compressor.Input_components = 4;
        compressor.In_color_space = J_COLOR_SPACE.JCS_CMYK;
        compressor.jpeg_set_defaults();
        compressor.jpeg_start_compress(true);
        for (var y = 0; y < 200; y++)
        {
            var row = Enumerable.Range(0, 400).SelectMany(x =>
            {
                var c = (y < 100, x < 200) switch { (true, true) => Red, (true, false) => Green, (false, true) => Blue, _ => Yellow };
                return new[] { c.Red, c.Green, c.Blue, (byte)255 };
            }).ToArray();
            compressor.jpeg_write_scanlines([row], 1);
        }
        compressor.jpeg_finish_compress();
        var jpeg = InsertAfterSoi(output.ToArray(), Exif(6));

        using var page = Render(Convert("print.jpg", jpeg));

        Corners(page).Should().Equal("blue", "red", "yellow", "green");
    }

    [Fact]
    public void Jpeg_KeepsItsCompressedPicture_AndLosesItsMetadata()
    {
        var picture = Quadrants(400, 200, SKEncodedImageFormat.Jpeg);
        var jpeg = InsertAfterSoi(picture,
            Exif(1, "GPSMARKERWORD"),
            Segment(0xED, "IPTCMARKERWORD"u8.ToArray()),
            Segment(0xFE, "COMMENTMARKERWORD"u8.ToArray()));
        jpeg = [.. jpeg, .. "MOTIONVIDEOMARKERWORD"u8];

        var pdf = Convert("photo.jpg", jpeg);

        var saved = File.ReadAllBytes(pdf);
        SavedPdfLeakScanner.FindTerm(saved, "MARKERWORD").Should().BeEmpty("where a photo was taken must not travel in the PDF");
        JpegMetadata.Strip(jpeg).Should().Equal(picture, "only the metadata goes; the picture is not recompressed");
        saved.AsSpan().IndexOf(picture).Should().BeGreaterThan(0, "the JPEG is embedded as it is");
    }

    [Fact]
    public void Jpeg_CutShort_StillMakesAPage()
    {
        var jpeg = Quadrants(400, 200, SKEncodedImageFormat.Jpeg);
        using var page = Render(Convert("cut.jpg", jpeg[..^40]));
        Nearest(page, .25, .25).Should().Be("red");
    }

    [Fact]
    public void Png_KeepsItsTransparency()
    {
        using var bitmap = new SKBitmap(100, 100);
        using (var canvas = new SKCanvas(bitmap))
        using (var paint = new SKPaint { Color = Blue })
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawRect(0, 0, 50, 100, paint);
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);

        using var page = Render(Convert("logo.png", data.ToArray()));

        Nearest(page, .25, .5).Should().Be("blue");
        Nearest(page, .75, .5).Should().Be("white");
    }

    [Fact]
    public void SavedFile_PassesQpdf()
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        foreach (var (name, format) in new[] { ("a.jpg", SKEncodedImageFormat.Jpeg), ("a.png", SKEncodedImageFormat.Png), ("a.webp", SKEncodedImageFormat.Webp) })
        {
            var pdf = Convert(name, Quadrants(300, 200, format));
            QpdfReferenceTool.Check(pdf)!.Value.Success.Should().BeTrue(name);
            QpdfReferenceTool.PageCount(pdf).Should().Be(1);
        }
    }

    [Fact]
    public void PageSize_TrustsAScannersResolution_NotAPhones()
    {
        ImagePages.PageSize(1700, 2200, (200, 200)).Should().Be((612, 792), "a 200-dpi Letter scan is a Letter page");
        ImagePages.PageSize(3508, 4961, (300, 300)).Width.Should().BeApproximately(841.92, 0.01, "an A3 scan stays A3");
        ImagePages.PageSize(4032, 3024, (72, 72)).Should().Be((792, 594), "a phone photo fits a Letter page, not a 56-inch one");
        ImagePages.PageSize(3024, 4032, null).Should().Be((594, 792));
        ImagePages.PageSize(200, 100, null).Should().Be((150, 75), "a small image is not blown up");
    }

    [Fact]
    public void Density_IsReadFromJfifAndPhys()
    {
        byte[] Jfif(byte units, ushort dpi) =>
            [0xFF, 0xD8, .. Segment(0xE0, [.. "JFIF\0"u8, 1, 1, units, (byte)(dpi >> 8), (byte)dpi, (byte)(dpi >> 8), (byte)dpi, 0, 0])];
        ImageFileDensity.Read(Jfif(1, 300)).Should().Be((300.0, 300.0));
        ImageFileDensity.Read(Jfif(2, 100)).Should().Be((254.0, 254.0));
        ImageFileDensity.Read(Jfif(0, 1)).Should().BeNull();

        var png = Quadrants(10, 10, SKEncodedImageFormat.Png);
        byte[] phys = [0, 0, 0, 9, .. "pHYs"u8, 0, 0, 0x2E, 0x23, 0, 0, 0x2E, 0x23, 1, 0, 0, 0, 0];
        var withPhys = (byte[])[.. png[..33], .. phys, .. png[33..]]; // after signature and IHDR
        ImageFileDensity.Read(withPhys)!.Value.X.Should().BeApproximately(300, 0.1);
        ImageFileDensity.Read(png).Should().BeNull();
    }

    [Fact]
    public void AFileThatIsNotAnImage_SaysSo()
    {
        var path = Path.Combine(_dir, "notes.png");
        File.WriteAllText(path, "not an image");
        FluentActions.Invoking(() => ImagePages.ToDocument(path)).Should().Throw<InvalidDataException>()
            .WithMessage("notes.png is not an image Excise can read.");
        FluentActions.Invoking(() => ImagePages.CountPages(path)).Should().Throw<InvalidDataException>();
    }
}
