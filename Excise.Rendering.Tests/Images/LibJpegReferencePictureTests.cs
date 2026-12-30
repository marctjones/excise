using System.Security.Cryptography;
using AwesomeAssertions;
using BitMiracle.LibJpeg.Classic;
using Excise.Objects.Pictures;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// Excise.LibJpeg against the C libjpeg it was ported from. Images/libjpeg/generate.c wrote each JPEG with
/// IJG libjpeg 9e and decoded it with the same library; the hashes are the SHA-256 of those samples, so a
/// decoder that is off by one in one sample fails. The kinds include those that went wrong before (#2585).
/// The two arithmetic ones are baseline-420 rewritten by libjpeg-turbo's jpegtran, which keeps every sample.
/// </summary>
public sealed class LibJpegReferencePictureTests
{
    [Theory]
    [InlineData("arithmetic-420", "8B8D166D131A970358E02C88762BB30782CF057C554959B9644236F9CD68C9A4")]
    [InlineData("arithmetic-progressive-420-restarts", "8B8D166D131A970358E02C88762BB30782CF057C554959B9644236F9CD68C9A4")]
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
        => Hash(Decode(name, 1, triangleUpsampling: false)).Should().Be(expected);

    /// <summary>
    /// The way Excise draws a JPEG picture, at full size and at 1/2, 1/4 and 1/8. The hashes are the first half of the
    /// SHA-256 of what <c>djpeg -scale 1/n</c> of libjpeg-turbo 2.1.5 writes for the same files.
    /// </summary>
    [Theory]
    [InlineData("arithmetic-420",
        "36B4A562A020F90DC176AC1EA5730641", "2285AAC8FB28E486E32DD19980E9FB32",
        "156D274D6392284105700CA9E68C3E72", "C40D6C938AB09F2C4178029B1D6027F0")]
    [InlineData("arithmetic-progressive-420-restarts",
        "36B4A562A020F90DC176AC1EA5730641", "2285AAC8FB28E486E32DD19980E9FB32",
        "156D274D6392284105700CA9E68C3E72", "C40D6C938AB09F2C4178029B1D6027F0")]
    [InlineData("baseline-3x1",
        "DBC3AE0A335D7A275282FD4332A91630", "21B6E4D75F3FB2970C392EA3D80E00CD",
        "77DB87169B298B83C92EBC4950203C74", "20036B2E1D181815A394DE7B776F4D4E")]
    [InlineData("baseline-411",
        "7389980CEF2F92FFA1EBB51B96A883B0", "925490EF225534B73017FF33E5A7CEEF",
        "5FBCC4040C277E6F714575F3A38C9940", "CA649F0E3A77B966AF91CA7FAEFDC554")]
    [InlineData("baseline-420",
        "36B4A562A020F90DC176AC1EA5730641", "2285AAC8FB28E486E32DD19980E9FB32",
        "156D274D6392284105700CA9E68C3E72", "C40D6C938AB09F2C4178029B1D6027F0")]
    [InlineData("baseline-422",
        "4E041A0CE353EEF7F98EEB219B2E7A6B", "B2A260E069C413918755061BA6E4A295",
        "6FC9EE4F9E1ACD86B6440B8715078982", "9C37413DD885CE69AA93412F6E038633")]
    [InlineData("baseline-440",
        "01C15DF990731793972C6F4A172DD343", "14DC1DD265E12E31A9F15626A2CF5A65",
        "B7FF18CDB7A50585BCBAAB1D2B705F9C", "1533BF71596006F6737BDD2FE569A07B")]
    [InlineData("baseline-444",
        "73A1A763A89259DC7DCD6317EEAD0663", "46BE317BF674FCAA4C71C918CFCD6282",
        "FF284333DE4D15348AEC13B1AB5B97EB", "95480C84548F32E4D7DA9061AFA4F053")]
    [InlineData("gray",
        "68F43C587208BE0C409EA10AFA39F0E9", "1E3B8959D9443B2E898AF0643B9B8AB9",
        "5A5372B1F7A9FFBD26728F1576F5C562", "082C931A99F1C88451740C5259DCF6B7")]
    [InlineData("progressive-420-restarts",
        "36B4A562A020F90DC176AC1EA5730641", "2285AAC8FB28E486E32DD19980E9FB32",
        "156D274D6392284105700CA9E68C3E72", "C40D6C938AB09F2C4178029B1D6027F0")]
    [InlineData("progressive-420",
        "36B4A562A020F90DC176AC1EA5730641", "2285AAC8FB28E486E32DD19980E9FB32",
        "156D274D6392284105700CA9E68C3E72", "C40D6C938AB09F2C4178029B1D6027F0")]
    [InlineData("quantization-16-bit",
        "D89E056FB4E72FD34F29F1B6CB5FBB66", "1F9B6E85D55DCEEE8DB9A78063EC6AAF",
        "0D9634349451A8CE3E22CE2CAA9DFE05", "51FA321634F85CCB789948A63BD5D7FD")]
    [InlineData("rgb-untransformed",
        "BA046C089086F72E0765BFC3668843A6", "0B0F9EA2073DD9483DF6558D705251A7",
        "922FF8F17568ABF9C2B46CA821A63274", "E5ECF6AB03F4DA4A7D0185D3C617243A")]
    public void DecodesToTheSamplesOfLibjpegTurboAtEverySize(
        string name, string full, string half, string quarter, string eighth)
    {
        string[] expected = [full, half, quarter, eighth];
        var actual = new[] { 1, 2, 4, 8 }.Select(denominator => Hash(Decode(name, denominator, triangleUpsampling: true))[..32]);

        actual.Should().Equal(expected);
    }

    [Theory]
    [InlineData("baseline-420", J_COLOR_SPACE.JCS_EXT_RGBA)]
    [InlineData("baseline-420", J_COLOR_SPACE.JCS_EXT_BGRA)]
    [InlineData("gray", J_COLOR_SPACE.JCS_EXT_RGBA)]
    [InlineData("rgb-untransformed", J_COLOR_SPACE.JCS_EXT_BGRA)]
    public void FourByteOutputHoldsTheSameColorsAndNoTransparency(string name, J_COLOR_SPACE output)
    {
        var rgb = Decode(name, 1, triangleUpsampling: true);
        if (name == "gray")
            rgb = rgb.SelectMany(value => new[] { value, value, value }).ToArray();
        var expected = rgb.Chunk(3).SelectMany(pixel => output == J_COLOR_SPACE.JCS_EXT_RGBA
            ? new byte[] { pixel[0], pixel[1], pixel[2], 255 }
            : [pixel[2], pixel[1], pixel[0], 255]);

        Decode(name, 1, triangleUpsampling: true, output).AsSpan().SequenceEqual(expected.ToArray()).Should().BeTrue();
    }

    /// <summary>The frames of a Motion JPEG leave out the tables that the JPEG standard suggests.</summary>
    [Fact]
    public void AFileWithoutHuffmanTablesIsReadWithTheStandardOnes()
    {
        var file = File.ReadAllBytes(PathOf("baseline-420"));
        using var stripped = new MemoryStream();
        stripped.Write(file, 0, 2);
        var from = 2;
        var reader = new JpegSegmentReader(file);
        while (reader.Read())
        {
            if (reader.Marker != 0xC4)
                stripped.Write(file, from, reader.End - from);
            from = reader.End;
        }

        stripped.Length.Should().BeLessThan(file.Length, "precondition: the file had tables");
        stripped.Position = 0;
        Decode(stripped, 1, triangleUpsampling: false).Should().Equal(Decode("baseline-420", 1, triangleUpsampling: false));
    }

    private static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "Images", "libjpeg", name + ".jpg");

    private static string Hash(byte[] samples) => Convert.ToHexString(SHA256.HashData(samples));

    private static byte[] Decode(string name, int denominator, bool triangleUpsampling, J_COLOR_SPACE? output = null)
    {
        using var file = File.OpenRead(PathOf(name));
        return Decode(file, denominator, triangleUpsampling, output);
    }

    private static byte[] Decode(Stream file, int denominator, bool triangleUpsampling, J_COLOR_SPACE? output = null)
    {
        var decompressor = new jpeg_decompress_struct();
        decompressor.jpeg_stdio_src(file);
        decompressor.jpeg_read_header(true);
        decompressor.Scale_num = 1;
        decompressor.Scale_denom = denominator;
        decompressor.Triangle_upsampling = triangleUpsampling;
        decompressor.Out_color_space = output ?? decompressor.Num_components switch
        {
            1 => J_COLOR_SPACE.JCS_GRAYSCALE,
            3 => J_COLOR_SPACE.JCS_RGB,
            _ => J_COLOR_SPACE.JCS_CMYK,
        };
        decompressor.Do_block_smoothing = false; // as the reference did
        decompressor.jpeg_start_decompress();

        using var samples = new MemoryStream();
        var row = new[] { new byte[decompressor.Output_width * decompressor.Output_components] };
        while (decompressor.Output_scanline < decompressor.Output_height)
        {
            decompressor.jpeg_read_scanlines(row, 1);
            samples.Write(row[0]);
        }

        return samples.ToArray();
    }
}
