using System;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using Excise.Formats.Pictures;
using Excise.ReferenceTools;
using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Formats.Tests.Pictures;

/// <summary>
/// TIFFs as PDF pages (#2380). Each fixture was written by libtiff; mutool draws the TIFF itself and
/// the PDF made from it, and the two pictures must agree.
/// </summary>
public sealed class TiffFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-tiff-{Guid.NewGuid():N}");
    public TiffFileTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* best effort */ } }

    internal static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Tiff", name);

    private string Convert(string tiff)
    {
        var pdf = Path.Combine(_dir, Path.GetFileName(tiff) + ".pdf");
        using var document = ImagePages.ToDocument(tiff);
        document.Save(pdf);
        return pdf;
    }

    private static SKBitmap Render(string path, int page = 1)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        return MutoolReferenceRenderer.RenderPage(path, page, 200)!;
    }

    /// <summary>The mean difference per channel over a grid of points, taken at the same place on both pages.</summary>
    private static double Difference(SKBitmap a, SKBitmap b)
    {
        const int Across = 60, Down = 60;
        double total = 0;
        for (var y = 0; y < Down; y++)
        {
            for (var x = 0; x < Across; x++)
            {
                SKColor At(SKBitmap image) => image.GetPixel(
                    (int)((x + 0.5) / Across * image.Width), (int)((y + 0.5) / Down * image.Height));
                SKColor p = At(a), q = At(b);
                total += (Math.Abs(p.Red - q.Red) + Math.Abs(p.Green - q.Green) + Math.Abs(p.Blue - q.Blue)) / 3.0;
            }
        }
        return total / (Across * Down);
    }

    [Theory]
    [InlineData("g4.tif")]
    [InlineData("g4-strips.tif")]
    [InlineData("g4-lsb.tif")]
    [InlineData("g3-fax-98dpi.tif")]
    [InlineData("g3-2d.tif")]
    [InlineData("rle.tif")]
    [InlineData("rgb-lzw-predictor.tif")]
    [InlineData("rgb-deflate.tif")]
    [InlineData("rgb-packbits.tif")]
    [InlineData("rgb-tiles.tif")]
    [InlineData("big-endian.tif")]
    [InlineData("palette.tif")]
    [InlineData("gray.tif")]
    [InlineData("gray16.tif")]
    [InlineData("gray16-big-endian.tif")]
    [InlineData("cmyk.tif")]
    [InlineData("rgba.tif")]
    [InlineData("jpeg.tif")]
    [InlineData("jpeg-strips.tif")]
    public void ThePdfLooksLikeTheTiff(string name)
    {
        using var tiff = Render(Fixture(name));
        using var pdf = Render(Convert(Fixture(name)));
        Difference(tiff, pdf).Should().BeLessThan(6);
    }

    /// <summary>mutool cannot draw a TIFF with separate colour planes; this one holds the same picture as another.</summary>
    [Fact]
    public void SeparateColourPlanes_LookLikeInterleavedOnes()
    {
        using var expected = Render(Fixture("big-endian.tif"));
        using var actual = Render(Convert(Fixture("rgb-planar.tif")));
        Difference(expected, actual).Should().BeLessThan(3);
    }

    [Fact]
    public void EveryPageIsAPage_AndTheFilePassesQpdf()
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        ImagePages.CountPages(Fixture("three-pages.tif")).Should().Be(3);
        var pdf = Convert(Fixture("three-pages.tif"));
        QpdfReferenceTool.PageCount(pdf).Should().Be(3);
        QpdfReferenceTool.Check(pdf)!.Value.Success.Should().BeTrue();
        for (var page = 1; page <= 3; page++)
        {
            using var expected = Render(Fixture("three-pages.tif"), page);
            using var actual = Render(pdf, page);
            Difference(expected, actual).Should().BeLessThan(6, $"page {page}");
        }
    }

    [Fact]
    public void AFaxInStandardResolution_KeepsItsShape()
    {
        // 200 x 120 dots at 204 x 98 to the inch: twice as tall as its dots suggest.
        using var page = Render(Convert(Fixture("g3-fax-98dpi.tif")));
        ((double)page.Width / page.Height).Should().BeApproximately(200 / 204.0 / (120 / 98.0), 0.02);
    }

    [Fact]
    public void AScannedPage_KeepsItsFaxCoding()
    {
        var pdf = File.ReadAllText(Convert(Fixture("g4.tif")), System.Text.Encoding.Latin1);
        pdf.Should().Contain("CCITTFaxDecode", "a scan must not grow when it becomes a PDF");
    }

    /// <summary>Like a fax-coded page, a page that is one JPEG is not coded again.</summary>
    [Theory]
    [InlineData("cmyk-jpeg.tif")]
    [InlineData("old-jpeg-stream.tif")]
    public void APageOfOneJpeg_KeepsIt(string name) =>
        File.ReadAllText(Convert(Sample(name)), System.Text.Encoding.Latin1).Should().Contain("DCTDecode");

    /// <summary>mutool cannot draw these TIFFs; it draws the PDFs made from them like that of a sibling.</summary>
    [Theory]
    [InlineData("cmyk-jpeg.tif", "cmyk.tif")]
    [InlineData("cmyk-jpeg-tiles.tif", "cmyk.tif")]
    [InlineData("old-jpeg-headers.tif", "old-jpeg-stream.tif")]
    [InlineData("old-jpeg-tables.tif", "old-jpeg-stream.tif")]
    [InlineData("old-jpeg-levels.tif", "old-jpeg-stream.tif")]
    [InlineData("old-jpeg-tiles.tif", "old-jpeg-stream.tif")]
    public void TheSamePictureStoredInAnotherWay_LooksTheSame(string name, string other)
    {
        using var expected = Render(Convert(Sample(other)));
        using var actual = Render(Convert(Sample(name)));
        Difference(expected, actual).Should().BeLessThan(6);
    }

    private static string Sample(string name) => TestRepoLayout.FindFile("tests/file-types/files/tiff", name)!;

    [Fact]
    public void ATurnedPage_IsShownUpright()
    {
        // Orientation 6: the stored top-left (red) is shown top right, the bottom-left (blue) top left.
        using var page = Render(Convert(Fixture("rotated.tif")));
        page.Width.Should().BeGreaterThan(page.Height);
        var topLeft = page.GetPixel(page.Width / 4, page.Height / 4);
        var topRight = page.GetPixel(page.Width * 3 / 4, page.Height / 4);
        topLeft.Blue.Should().BeGreaterThan(200);
        topRight.Red.Should().BeGreaterThan(200);
    }

    /// <summary>
    /// Found by fuzzing: JPEG tables of a type that is not bytes, more extra samples described than the
    /// pixels have, and a file that ends in its header. Each threw something other than the refusal.
    /// </summary>
    [Fact]
    public void ADamagedDirectory_IsReadOrRefusedCleanly()
    {
        byte[][] files = [File.ReadAllBytes(Fixture("damaged-jpeg-tables.tif")), File.ReadAllBytes(Fixture("damaged-extra-samples.tif")), [.. "II*\0"u8, 86, 2]];
        foreach (var file in files)
        {
            try
            {
                _ = new TiffFile(file).Image(0);
            }
            catch (InvalidDataException)
            {
                // the one refusal the app shows as it is
            }
        }
    }

    /// <summary>Every fixture cut at every length: a refusal or a page, never another exception or a hang.</summary>
    [Fact]
    public void ACutOrCorruptedFile_IsRefusedCleanly()
    {
        foreach (var fixture in Directory.GetFiles(Path.GetDirectoryName(Fixture("g4.tif"))!, "*.tif")
                     .Concat(Directory.GetFiles(Path.GetDirectoryName(Sample("cmyk-jpeg.tif"))!, "*jpeg*.tif")))
        {
            var whole = File.ReadAllBytes(fixture);
            var path = Path.Combine(_dir, "damaged.tif");
            var random = new Random(2380);
            for (var i = 0; i < 40; i++)
            {
                var bytes = (byte[])whole.Clone();
                if (i % 2 == 0)
                    bytes = bytes[..random.Next(8, bytes.Length)];
                else
                    for (var k = 0; k < 4; k++)
                        bytes[random.Next(8, bytes.Length)] = (byte)random.Next(256);
                File.WriteAllBytes(path, bytes);
                try
                {
                    using var document = ImagePages.ToDocument(path);
                    document.PageCount.Should().BeGreaterThan(0);
                }
                catch (InvalidDataException)
                {
                    // the one refusal the app shows as it is
                }
            }
        }
    }
}
