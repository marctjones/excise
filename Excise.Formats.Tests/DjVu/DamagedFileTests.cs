using System.Diagnostics;
using System.Text;
using AwesomeAssertions;
using Xunit;
using Excise.Formats.DjVu;

namespace Excise.Formats.Tests.DjVu;

/// <summary>A file that is not right is refused with a message of ours, soon, and nothing else goes wrong.</summary>
public class DamagedFileTests
{
    [Theory]
    [InlineData("")]
    [InlineData("AT&T")]
    [InlineData("AT&TFORM")]
    [InlineData("%PDF-1.7")]
    public void What_is_not_DjVu_is_refused(string start)
    {
        var open = () => DjVuDocument.Open(Encoding.ASCII.GetBytes(start));
        open.Should().Throw<DjVuFormatException>();
    }

    [Theory]
    [InlineData("book.djvu")]
    [InlineData("layers.djvu")]
    [InlineData("palette.djvu")]
    [InlineData("fax-and-jpeg.djvu")]
    public void A_file_cut_off_anywhere_is_read_or_refused(string name)
    {
        var whole = Sample.Read(name);
        for (var length = 0; length < whole.Length; length += 7)
            ReadAll(whole[..length]);
    }

    [Theory]
    [InlineData("book.djvu")]
    [InlineData("layers.djvu")]
    [InlineData("palette.djvu")]
    public void A_file_with_a_wrong_byte_is_read_or_refused(string name)
    {
        var whole = Sample.Read(name);
        for (var at = 0; at < whole.Length; at += 3)
        {
            var damaged = (byte[])whole.Clone();
            damaged[at] ^= 0xFF;
            ReadAll(damaged);
        }
    }

    [Fact]
    public void A_huge_page_is_refused() => Refused(Sample.Build("DJVU", ("INFO", Sample.Info(65535, 65535))));

    [Fact]
    public void A_page_without_a_size_is_refused() => Refused(Sample.Build("DJVU", ("Sjbz", [1, 2, 3])));

    [Fact]
    public void Shared_shapes_that_are_missing_are_reported()
    {
        // Page 1 of the book without the part that it includes.
        var page = Sample.Read("indirect/p0.djvu");
        var decode = () => DjVuDocument.Open(page).Pages[0].DecodeMask();
        decode.Should().Throw<DjVuFormatException>().WithMessage("*shared shapes*");
    }

    [Fact]
    public void Annotations_that_nest_without_end_are_refused()
    {
        var file = Sample.Build("DJVU", ("INFO", Sample.Info(10, 10)), ("ANTa", Encoding.ASCII.GetBytes(new string('(', 100_000))));
        var read = () => DjVuDocument.Open(file).Pages[0].ReadLinks();
        read.Should().Throw<DjVuFormatException>();
    }

    /// <summary>Found by fuzzing: the background is 111 pixels wide and 65,535 high, and a JPEG holds 65,500.</summary>
    [Fact]
    public void A_background_too_long_for_a_JPEG_is_refused()
    {
        var file = Convert.FromHexString(
            "41542654464F524D000000C1444A5655494E464F0000000A00C90085180096001601424734340000006F0048010200FFFFFFFF0000000000000000EF" +
            "000000000000000000000000000000000000000000007F4247343400000011020AEA82AB2B067985D1B098431C4B2EF3");
        var read = () => DjVuPageLayers.Read(DjVuDocument.Open(file).Pages[0]);
        read.Should().Throw<DjVuFormatException>().WithMessage("*too large*");
    }

    [Theory]
    [InlineData("Sjbz")]
    [InlineData("TXTz")]
    [InlineData("BG44")]
    public void Zeros_and_ones_as_compressed_data_end_soon(string chunk)
    {
        var clock = Stopwatch.StartNew();
        foreach (var filler in new byte[] { 0x00, 0xFF, 0x55 })
        {
            var data = new byte[200_000];
            Array.Fill(data, filler);
            ReadAll(Sample.Build("DJVU", ("INFO", Sample.Info(1000, 1000)), (chunk, data)));
        }
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(20));
    }

    private static void Refused(byte[] file)
    {
        var open = () => DjVuDocument.Open(file);
        open.Should().Throw<DjVuFormatException>();
    }

    /// <summary>Reads everything a file has. Any exception but ours fails the test.</summary>
    private static void ReadAll(byte[] file)
    {
        DjVuDocument document;
        try
        {
            document = DjVuDocument.Open(file);
        }
        catch (DjVuFormatException)
        {
            return;
        }
        foreach (var page in document.Pages)
        {
            Try(() => page.DecodeMask()?.Draw());
            Try(page.DecodeBackground);
            Try(page.DecodeForeground);
            Try(page.ReadPalette);
            Try(page.ReadText);
            Try(page.ReadLinks);
        }
    }

    private static void Try(Func<object?> read)
    {
        try
        {
            read();
        }
        catch (DjVuFormatException)
        {
        }
    }
}
