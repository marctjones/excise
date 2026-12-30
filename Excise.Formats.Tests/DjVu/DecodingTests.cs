using AwesomeAssertions;
using Xunit;
using Excise.Formats.DjVu;
using Excise.Formats.DjVu.Coding;
using Excise.Formats.DjVu.Mask;

namespace Excise.Formats.Tests.DjVu;

/// <summary>Pages against DjVuLibre's drawing of them.</summary>
public class DecodingTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Mask_with_shared_shapes_has_the_same_pixels(int page)
    {
        var mask = Sample.Open("book.djvu").Pages[page - 1].DecodeMask()!.Draw();

        (mask.Width, mask.Height).Should().Be((600, 400));
        mask.Bits.Should().Equal(Sample.Expected($"book-{page}.pbm"));
    }

    [Fact]
    public void Colored_shapes_have_the_same_pixels() =>
        DjVuRaster.Draw(Sample.Open("palette.djvu").Pages[0]).Pixels.Should().Equal(Sample.Expected("palette.ppm"));

    // DjVuLibre takes another midpoint for the finest detail than the reference, and enlarges layers its own way.
    [Theory]
    [InlineData("photo", 9)]
    [InlineData("gray", 9)]
    [InlineData("layers", 14)]
    public void Pictures_have_nearly_the_same_colors(string name, int tolerance)
    {
        var pixels = DjVuRaster.Draw(Sample.Open(name + ".djvu").Pages[0]).Pixels;
        var expected = Sample.Expected(name + ".ppm");

        pixels.Should().HaveCount(expected.Length);
        pixels.Zip(expected, (a, b) => Math.Abs(a - b)).Max().Should().BeLessThanOrEqualTo(tolerance);
    }

    /// <summary>Files of one picture and nothing else, as c44 writes with -photo or an old encoder does.</summary>
    [Theory]
    [InlineData("photo", "PM44")]
    [InlineData("gray", "BM44")]
    public void A_picture_without_a_page_around_it_is_a_page(string name, string form)
    {
        var file = Sample.Read(name + ".djvu");
        var text = System.Text.Encoding.Latin1.GetString(file).Replace("DJVU", form).Replace("BG44", form);
        var page = DjVuDocument.Open(System.Text.Encoding.Latin1.GetBytes(text)).Pages.Should().ContainSingle().Subject;

        page.Info.Dpi.Should().Be(100);
        page.DecodeBackground()!.Pixels.Should().Equal(Sample.Open(name + ".djvu").Pages[0].DecodeBackground()!.Pixels);
        (page.Info.Width, page.Info.Height).Should().Be((page.DecodeBackground()!.Width, page.DecodeBackground()!.Height));
    }

    /// <summary>Four blocks. The size of all but the first is read by another rule than the reference prints.</summary>
    [Fact]
    public void Compressed_text_of_several_blocks_is_read_to_its_end() =>
        System.Text.Encoding.ASCII.GetString(BzzDecoder.Decode(Sample.Read("numbers.bzz")))
            .Should().Be(string.Join('\n', Enumerable.Range(0, 12000).Select(number => number % 100)));

    [Fact]
    public void One_page_of_several_files_finds_its_shared_shapes_beside_it()
    {
        var page = DjVuDocument.Open(Sample.Read("indirect/p0.djvu"), name => Sample.Read("indirect/" + name)).Pages[0];
        page.DecodeMask()!.Draw().Bits.Should().Equal(Sample.Expected("book-1.pbm"));
    }

    [Fact]
    public void A_document_in_several_files_reads_the_others_by_name()
    {
        var asked = new List<string>();
        var document = DjVuDocument.Open(Sample.Read("indirect/index.djvu"), name =>
        {
            asked.Add(name);
            return Sample.Read("indirect/" + name);
        });

        document.Pages.Should().HaveCount(3);
        document.Pages[2].DecodeMask()!.Draw().Bits.Should().Equal(Sample.Expected("book-3.pbm"));
        asked.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Pages_decode_on_several_threads_at_once()
    {
        var document = Sample.Open("book.djvu");
        var expected = Enumerable.Range(1, 3).Select(page => Sample.Expected($"book-{page}.pbm")).ToList();

        Parallel.For(0, 60, i => document.Pages[i % 3].DecodeMask()!.Draw().Bits.Should().Equal(expected[i % 3]));
    }
}
