using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Text;
using Excise.ReferenceTools;
using Excise.Rendering;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>DjVu files as PDF pages (#2766), against DjVuLibre's drawing of the same pages.</summary>
public sealed class DjVuPagesTests : IDisposable
{
    private const int SampleDpi = 150;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-djvu-{Guid.NewGuid():N}");

    public DjVuPagesTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "Unit", "djvu", name);

    /// <summary>The PDF after saving and opening it, as the app does.</summary>
    private static PdfDocument Convert(string name)
    {
        PageFiles.Opens(name).Should().BeTrue();
        using var document = PageFiles.ToDocument(Sample(name))!;
        return PdfDocument.Open(document.SaveToBytes());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Black_and_white_pages_keep_every_pixel(int number)
    {
        using var document = Convert("book.djvu");
        using var drawn = new SkiaRenderer().RenderPage(document.GetPage(number), new RenderOptions { Dpi = SampleDpi });
        var expected = Expected($"book-{number}.pbm");

        (drawn.Width, drawn.Height).Should().Be((600, 400));
        for (var y = 0; y < drawn.Height; y++)
        {
            for (var x = 0; x < drawn.Width; x++)
                (drawn.GetPixel(x, y).Red < 128).Should().Be((expected[(y * 75) + (x / 8)] & (0x80 >> (x % 8))) != 0);
        }
    }

    [Theory]
    [InlineData("layers")]
    [InlineData("palette")]
    public void Color_pages_keep_their_colors(string name)
    {
        using var document = Convert(name + ".djvu");
        using var drawn = new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = SampleDpi });

        FurthestColor(drawn, Expected(name + ".ppm")).Should().BeLessThan(16);
    }

    [Fact]
    public void Layers_stored_as_fax_and_JPEG_draw_like_the_others()
    {
        // The same page as layers.djvu, coded in the other way.
        using var document = Convert("fax-and-jpeg.djvu");
        using var drawn = new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = SampleDpi });

        FurthestColor(drawn, Expected("layers.ppm")).Should().BeLessThan(24);
    }

    [Fact]
    public void Text_reads_in_order_in_any_script_and_on_turned_pages()
    {
        using var document = Convert("book.djvu");

        Lines(document, 1).Should().Equal("Excise reads scanned", "pages and their text.");
        Lines(document, 2).Should().Equal("Вторая страница", "этой книги.");
        Lines(document, 3).Should().Equal("The third page has", "a link and a rotation.");
        document.GetPage(3).Rotation.Should().Be(270);

        static string[] Lines(PdfDocument document, int page) =>
            document.GetPage(page).Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    [Theory]
    [InlineData(1, "Excise reads scanned\npages and their text.")]
    [InlineData(2, "Вторая страница\nэтой книги.")]
    [InlineData(3, "The third page has\na link and a rotation.")]
    public void Copying_a_page_keeps_words_and_lines_together(int number, string expected)
    {
        using var document = Convert("book.djvu");
        var page = document.GetPage(number);
        var reading = TextSelectionEngine.SortReadingOrder(page.Letters);
        var selection = TextSelectionEngine.BuildSelection(
            reading, page.Letters, reading[0], reading[^1], TextSelectionEngine.EstimateColumnGap(reading));

        var (_, _, text) = CopiedFormatting.Build([new CopiedPart(page, selection.Text, selection.TextLetters)], readLayout: true);

        text.ReplaceLineEndings("\n").TrimEnd().Should().Be(expected);
        // Words with and without letters below the line stand on one line and have one size.
        page.Letters.Select(letter => Math.Round(letter.FontSize, 2)).Distinct().Should().HaveCountLessThanOrEqualTo(2);
    }

    [Theory]
    [InlineData(1, "reads")]
    [InlineData(2, "книги.")]
    [InlineData(3, "third")]
    public void Redacting_a_word_clears_all_of_it_from_the_picture(int number, string word)
    {
        using var document = Convert("book.djvu");
        var letters = document.GetPage(number).Letters;
        var first = string.Concat(letters.Select(letter => letter.Value)).IndexOf(word, StringComparison.Ordinal);
        var boxes = letters.Skip(first).Take(word.Length).Select(letter => letter.GlyphRectangle.Normalize()).ToList();
        var (left, right) = (Pixel(boxes.Min(box => box.Left)), Pixel(boxes.Max(box => box.Right)));
        var (bottom, top) = (Pixel(boxes.Min(box => box.Bottom)), Pixel(boxes.Max(box => box.Top)));
        IsBlock(Painted(document)).Should().BeFalse();
        OracleTools.Require(PdftotextTextExtractor.IsAvailable, "pdftotext not installed");
        TextByPoppler(document.SaveToBytes()).Should().Contain(word);

        document.RedactText(word, RedactionOptions.Default);
        var bytes = document.SaveToBytes();
        using var saved = PdfDocument.Open(bytes);

        TextByPoppler(bytes).Should().NotContain(word);
        // Excise blackens the place in the picture itself. A row of the word left over beside it would show.
        IsBlock(Painted(saved)).Should().BeTrue();

        static int Pixel(double points) => (int)Math.Round(points * SampleDpi / 72);

        string TextByPoppler(byte[] pdf)
        {
            var path = Path.Combine(_dir, "read.pdf");
            File.WriteAllBytes(path, pdf);
            return PdftotextTextExtractor.ExtractPage(path, number)!;
        }

        // With a margin around the word.
        List<(int X, int Y)> Painted(PdfDocument from)
        {
            var paints = PageMask(from, number);
            return (from y in Enumerable.Range(400 - top - 3, top - bottom + 6)
                    from x in Enumerable.Range(left - 3, right - left + 6)
                    where paints(x, y)
                    select (x, y)).ToList();
        }

        static bool IsBlock(List<(int X, int Y)> pixels) =>
            pixels.Count > 0 && pixels.Count == (pixels.Max(p => p.X) - pixels.Min(p => p.X) + 1) * (pixels.Max(p => p.Y) - pixels.Min(p => p.Y) + 1);
    }

    [Fact]
    public void Bookmarks_links_and_labels_come_along()
    {
        using var document = Convert("book.djvu");

        var outline = PdfOutlineParser.Parse(document);
        outline.Select(item => (item.Title, item.PageNumber)).Should().Equal(("First page", 1), ("Вторая", 2), ("Site", null));
        outline[0].Children.Should().ContainSingle().Which.PageNumber.Should().Be(3);

        var links = document.GetPage(3).GetLinks();
        links.Should().HaveCount(2);
        links[0].DestinationPage.Should().Be(1);
        links[1].Uri.Should().Be("https://example.com/a?b=(1)");
        // On the page as shown, 400 x 600 pixels turned a quarter to the left, the first is at 40, 280 and 100 x 40.
        var rect = links[0].Rect.Normalize();
        new[] { rect.Left, rect.Bottom, rect.Width, rect.Height }.Select(points => Math.Round(points / 0.48)).Should().Equal(280, 260, 40, 100);

        document.GetPageLabel(1).Should().Be("1");
        document.GetPageLabel(2).Should().Be("ii");
    }

    [Fact]
    public void A_document_in_several_files_opens_from_its_folder()
    {
        using var document = Convert("indirect/index.djvu");
        document.PageCount.Should().Be(3);

        var alone = Path.Combine(_dir, "index.djvu");
        File.Copy(Sample("indirect/index.djvu"), alone);
        var open = () => PageFiles.ToDocument(alone);
        open.Should().Throw<InvalidDataException>().WithMessage("index.djvu*missing*");
    }

    [Fact]
    public void Damage_is_reported_as_a_file_that_cannot_be_read()
    {
        var bytes = File.ReadAllBytes(Sample("book.djvu"));
        var damaged = Path.Combine(_dir, "cut.djvu");
        File.WriteAllBytes(damaged, bytes[..700]);

        var open = () => PageFiles.ToDocument(damaged);
        open.Should().Throw<InvalidDataException>().WithMessage("cut.djvu*");
    }

    [Fact]
    public void Pages_are_counted_and_a_stop_is_heeded()
    {
        PageFiles.KindOf("BOOK.DJV")!.CountPages(Sample("book.djvu")).Should().Be(3);

        var open = () => PageFiles.ToDocument(Sample("book.djvu"), new CancellationToken(canceled: true));
        open.Should().Throw<OperationCanceledException>();
    }

    /// <summary>The page's one stencil: whether it paints at a pixel, counted from the top left of the page as stored.</summary>
    private static Func<int, int, bool> PageMask(PdfDocument document, int page)
    {
        var images = (PdfDictionary)document.Resolve(document.GetPage(page).Resources!.GetOptional("XObject")!);
        var image = images.Select(entry => document.Resolve(entry.Value)).OfType<PdfStream>()
            .Single(stream => stream.GetNameOrNull("Subtype") == "Image");
        var bits = image.DecodedData;
        var paintsOnes = image.GetOptional("Decode") is PdfArray { Count: 2 } decode && decode.NumberAt(0, document) == 1;
        return (x, y) => ((bits[(y * 75) + (x / 8)] & (0x80 >> (x % 8))) != 0) == paintsOnes;
    }

    private static int FurthestColor(SKBitmap drawn, byte[] expected)
    {
        var furthest = 0;
        for (var y = 0; y < drawn.Height; y++)
        {
            for (var x = 0; x < drawn.Width; x++)
            {
                var (at, pixel) = (3 * ((y * drawn.Width) + x), drawn.GetPixel(x, y));
                furthest = new[] { furthest, Math.Abs(pixel.Red - expected[at]), Math.Abs(pixel.Green - expected[at + 1]), Math.Abs(pixel.Blue - expected[at + 2]) }.Max();
            }
        }
        return furthest;
    }

    /// <summary>The pixels of a .pbm or .ppm file, without its header.</summary>
    private static byte[] Expected(string name)
    {
        using var file = new GZipStream(File.OpenRead(Sample(name + ".gz")), CompressionMode.Decompress);
        using var bytes = new MemoryStream();
        file.CopyTo(bytes);
        var data = bytes.ToArray();
        var lines = name.EndsWith(".pbm", StringComparison.Ordinal) ? 2 : 3;
        return data[(Enumerable.Range(0, data.Length).Where(i => data[i] == '\n').ElementAt(lines - 1) + 1)..];
    }
}
