using System.Security.Cryptography;
using AwesomeAssertions;
using BitMiracle.LibJpeg.Classic;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// Excise.LibJpeg against the C libjpeg it was ported from. Images/libjpeg/generate.c wrote each JPEG with
/// IJG libjpeg 9e and decoded it with the same library; the hashes are the SHA-256 of those samples, so a
/// decoder that is off by one in one sample fails. The kinds are those that went wrong before (#2585) and
/// those Excise sends to this library instead of Skia.
/// </summary>
public sealed class LibJpegReferencePictureTests
{
    [Theory]
    [InlineData("baseline-3x1", "DBC3AE0A335D7A275282FD4332A916307644E5F62089AB02A1B81DDDFA7C3516")]
    [InlineData("baseline-411", "4D92059D94EA7BAB05449503E0F8154916222D22D95FBA71173D2FC0C415AA49")]
    [InlineData("baseline-420-restarts", "8B8D166D131A970358E02C88762BB30782CF057C554959B9644236F9CD68C9A4")]
    [InlineData("baseline-420-truncated", "A438228BCE00C2E4119435F2C983A284684F4604AFDCB10B1E3C8A59E33F6F2F")]
    [InlineData("baseline-420", "8B8D166D131A970358E02C88762BB30782CF057C554959B9644236F9CD68C9A4")]
    [InlineData("baseline-422", "24D3BB9AC704BBB5EF9C042C2F251E306E7FA65A8200CD5931C01D19B1320F05")]
    [InlineData("baseline-440", "E3EE531312D47E2FBFC8CFFD24517DD56D3388FDF64B44BA603808BC05835C95")]
    [InlineData("baseline-444", "73A1A763A89259DC7DCD6317EEAD0663F36B25A2F78E8A82611D8050DD56C627")]
    [InlineData("cmyk", "42AF7876A47546D38EB3A76BDB6DF75B89B2E765FE12F1B6383F3676D81FDC35")]
    [InlineData("gray", "68F43C587208BE0C409EA10AFA39F0E9CF442A8E0178959E151564E75213B360")]
    [InlineData("progressive-420-restarts", "8B8D166D131A970358E02C88762BB30782CF057C554959B9644236F9CD68C9A4")]
    [InlineData("progressive-420-truncated", "C23A793325D264A7460309A26D08D97815CA401BC5BA31E322D42EBA3D4F8C65")]
    [InlineData("progressive-420", "8B8D166D131A970358E02C88762BB30782CF057C554959B9644236F9CD68C9A4")]
    [InlineData("quantization-16-bit", "511E17D394FE28DFA19E2350B88109DF03AD8130177FB026BD56EBB164A9D7F9")]
    [InlineData("rgb-untransformed", "BA046C089086F72E0765BFC3668843A6E04447DFD1364F413B53FD07D052E27E")]
    [InlineData("ycck-420-progressive", "ADDB80E535E139A953C8E6067FC3D7256550B9868A16868F1EF6750DEE4F9B9E")]
    public void DecodesToTheSamplesOfTheCLibrary(string name, string expected)
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Images", "libjpeg", name + ".jpg"));
        var decompressor = new jpeg_decompress_struct();
        decompressor.jpeg_stdio_src(file);
        decompressor.jpeg_read_header(true);
        decompressor.Out_color_space = decompressor.Num_components switch
        {
            1 => J_COLOR_SPACE.JCS_GRAYSCALE,
            3 => J_COLOR_SPACE.JCS_RGB,
            _ => J_COLOR_SPACE.JCS_CMYK,
        };
        decompressor.Do_block_smoothing = false; // as Excise does
        decompressor.jpeg_start_decompress();

        using var samples = new MemoryStream();
        var row = new[] { new byte[decompressor.Output_width * decompressor.Output_components] };
        while (decompressor.Output_scanline < decompressor.Output_height)
        {
            decompressor.jpeg_read_scanlines(row, 1);
            samples.Write(row[0]);
        }

        Convert.ToHexString(SHA256.HashData(samples.ToArray())).Should().Be(expected);
    }
}
