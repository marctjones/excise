using AwesomeAssertions;
using Excise.Objects.Filters;
using Excise.Objects.Filters.Ccitt;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.Objects.Tests.Filters;

/// <summary>
/// CCITT fax streams encoded by hand from ITU-T T.4 and T.6 code tables. Each expected
/// sample row was derived from the code words and checked against mutool's decoder
/// (<c>mutool show -b</c>), not against this decoder.
/// </summary>
public class CcittFaxFilterDecoderTests
{
    /// <summary>
    /// Group 4, 16 x 4. Row 1 against the all-white reference: horizontal mode, white 4
    /// and black 8, then V0. Row 2 repeats it: three V0 codes. Row 3 moves both edges two
    /// pixels out: VL2, VR2, V0. Row 4 is white: pass mode over row 3's black run, then V0.
    /// The code to read past a vertical code that keeps the colour of the run before it
    /// (row 2's second V0) is the changing-element search this covers.
    /// </summary>
    [Fact]
    public void Group4_ModesAgainstTheReferenceRow_DecodeAsEncoded()
    {
        var data = Pack("001 1011 000101 1" + "111" + "000010 000011 1" + "0001 1");

        var samples = Decode(data, k: -1, columns: 16, rows: 4);

        samples.Should().Equal(
            0xF0, 0x0F,
            0xF0, 0x0F,
            0xC0, 0x03,
            0xFF, 0xFF);
    }

    /// <summary>
    /// Group 4, one 200-pixel row: horizontal mode with white 70 (makeup 64, terminating
    /// 6) and black 130 (makeup 128, terminating 2). The last code, two bits, is read
    /// with fewer than 13 bits left in the data.
    /// </summary>
    [Fact]
    public void Group4_MakeupCodes_AndAShortCodeAtTheEndOfTheData()
    {
        var data = Pack("001 11011 1110 000011001000 11");

        var samples = Decode(data, k: -1, columns: 200, rows: 1);

        samples.Should().HaveCount(25);
        samples.Take(8).Should().AllSatisfy(b => b.Should().Be(0xFF));
        samples[8].Should().Be(0xFC);
        samples.Skip(9).Should().AllSatisfy(b => b.Should().Be(0x00));
    }

    /// <summary>
    /// Group 3 one-dimensional (K = 0) with /BlackIs1 true: the same runs as above, white
    /// 70 then black 130, so black samples are 1 bits.
    /// </summary>
    [Fact]
    public void Group3OneDimensional_BlackIs1_InvertsTheSamples()
    {
        var data = Pack("11011 1110 000011001000 11");

        var samples = Decode(data, k: 0, columns: 200, rows: 1, blackIs1: true);

        samples.Should().HaveCount(25);
        samples.Take(8).Should().AllSatisfy(b => b.Should().Be(0x00));
        samples[8].Should().Be(0x03);
        samples.Skip(9).Should().AllSatisfy(b => b.Should().Be(0xFF));
    }

    /// <summary>
    /// A Group 3 stream starts with an end-of-line code (T.4 §4.1.2) and has one after each row,
    /// with fill bits before it. ISO 32000-2 §7.4.6: they are accepted whatever /EndOfLine says (#2380).
    /// Rows of 16: white 4, black 8, white 4; then white 16.
    /// </summary>
    [Fact]
    public void Group3OneDimensional_StartingWithAnEndOfLine_IsDecoded()
    {
        const string Eol = "000000000001";
        var data = Pack(Eol + "1011 000101 1011" + "0000" + Eol + "101010" + Eol);

        Decode(data, k: 0, columns: 16, rows: 2).Should().Equal(0xF0, 0x0F, 0xFF, 0xFF);
    }

    /// <summary>/EncodedByteAlign (§7.4.6, Table 11): each row starts on a byte. The first is 14 bits long.</summary>
    [Fact]
    public void Group3OneDimensional_ByteAligned_StartsEachRowOnAByte()
    {
        var data = Pack("1011 000101 1011" + "00" + "1011 000101 1011");

        Decode(data, k: 0, columns: 16, rows: 2, byteAlign: true).Should().Equal(0xF0, 0x0F, 0xF0, 0x0F);
    }

    /// <summary>With an EOL before each row, it is the EOL that starts on a byte, and the row follows it at once.</summary>
    [Fact]
    public void Group3OneDimensional_ByteAlignedWithEndOfLines_ReadsTheRowRightAfterIt()
    {
        const string Eol = "000000000001";
        var data = Pack(Eol + "1011 000101 1011" + "000000" + Eol + "101010" + "000000" + Eol + "1011 000101 1011");

        Decode(data, k: 0, columns: 16, rows: 3, byteAlign: true).Should().Equal(0xF0, 0x0F, 0xFF, 0xFF, 0xF0, 0x0F);
    }

    /// <summary>
    /// A row whose width is not a multiple of 8 pads its last sample byte with white bits,
    /// whichever polarity the samples use.
    /// </summary>
    [Theory]
    [InlineData(false, 0x0F)]
    [InlineData(true, 0xF0)]
    public void Group4_PartialLastByte_PadsWithWhite(bool blackIs1, int expected)
    {
        // Columns 4, all black: horizontal mode, white 0 then black 4, against white.
        var data = Pack("001 00110101 011");

        var samples = Decode(data, k: -1, columns: 4, rows: 1, blackIs1: blackIs1);

        samples.Should().Equal((byte)expected);
    }

    /// <summary>
    /// Data that ends before the second run of a horizontal pair ends the row there: the
    /// pair is not applied and the row stays white (this decoder's recovery, #878).
    /// </summary>
    [Fact]
    public void Group4_TruncatedRunCode_EndsTheRowWhite()
    {
        // Horizontal mode, white 77 (makeup 64, terminating 13), then two zero bits: no black code.
        var data = Pack("001 11011 0000110");

        var samples = Decode(data, k: -1, columns: 200, rows: 1);

        samples.Should().HaveCount(25);
        samples.Should().AllSatisfy(b => b.Should().Be(0xFF));
    }

    /// <summary>
    /// Mixed Group 3 (K > 0), 40 x 12, written by libtiff: with end-of-line codes, and with fill before
    /// them so that each ends on a byte. The other two are the same rows without the codes: a tag bit alone
    /// starts each row, and the last has each row on a byte. mutool decodes all four to these samples.
    /// </summary>
    [Theory]
    [InlineData("0018304b40022043600380eac005c006a03d8008f071800c31138008d98973800cc1f20017800cd49e020010864506", false)]
    [InlineData("00018304b400011021b001c07560017001a80f60011e0e3001862270011b312e7001983e40017800019a93c0400108645060", false)]
    [InlineData("00018304b400011021b001c07560017001a80f60011e0e3001862270011b312e7001983e40017800019a93c0400108645060", true)]
    [InlineData("8304b42043780eadea03d8f071c31138d98973cc1f27cd49e020864506", false)]
    [InlineData("8304b41021b0c0756070a80f601e0e308622701b312e70983e40789a93c04008645060", true)]
    public void Group3Mixed_WithAndWithoutFillAndEndOfLines_IsDecodedWhole(string hex, bool byteAlign)
    {
        var samples = Decode(Convert.FromHexString(hex), k: 4, columns: 40, rows: 12, blackIs1: true, byteAlign: byteAlign);

        Convert.ToHexString(samples).Should().BeEquivalentTo(
            "000003ffe100000007f01ffe0000001ffe000000000000fff003ffc000000007fc00000f8000f8000000000f810000000f81fce0000000003fc00000");
    }

    /// <summary>Fill can be any length (T.4 §4.1.3): here 20 zeros between two rows of white 4, black 8, white 4.</summary>
    [Fact]
    public void Group3OneDimensional_LongFillBeforeAnEndOfLine_IsSkipped()
    {
        const string Eol = "000000000001", Row = "1011 000101 1011";

        Decode(Pack(Eol + Row + new string('0', 20) + Eol + Row), k: 0, columns: 16, rows: 2)
            .Should().Equal(0xF0, 0x0F, 0xF0, 0x0F);
    }

    /// <summary>
    /// Byte-aligned rows without end-of-line codes, 2550 wide (Letter at 300 dpi): two white and one black.
    /// The four padding zeros and the code for white 2496 together look like an end-of-line. mutool agrees.
    /// </summary>
    [Fact]
    public void Group3OneDimensional_ByteAligned_WhiteRowOfAWidePage_IsNotAnEndOfLine()
    {
        const string White = "000000011110 00100101 0000", Black = "00110101 000000011110 000000111000";

        var samples = Decode(Pack(White + White + Black), k: 0, columns: 2550, rows: 3, byteAlign: true);

        samples.Should().HaveCount(3 * 319);
        samples.Take(2 * 319).Should().OnlyContain(b => b == 0xFF);
        samples.Skip(2 * 319).Take(318).Should().OnlyContain(b => b == 0x00);
        samples[^1].Should().Be(0x03);
    }

    /// <summary>
    /// Every run-length code of both colours, written by libtiff: a row each for the lengths 1 to 63 and the
    /// multiples of 64 up to 2560, that many white pixels, as many black ones, then white to the end.
    /// </summary>
    [Fact]
    public void EveryRunLengthCode_IsDecoded()
    {
        const int Columns = 5136;
        int[] lengths = [.. Enumerable.Range(1, 63), .. Enumerable.Range(1, 40).Select(n => n * 64)];

        var samples = Decode(Convert.FromBase64String(EveryRunLength), k: 0, Columns, lengths.Length, blackIs1: true);

        samples.Should().HaveCount(Columns / 8 * lengths.Length);
        for (var row = 0; row < lengths.Length; row++)
        {
            var length = lengths[row];
            var black = Enumerable.Range(0, Columns).Where(x => (samples[(row * Columns / 8) + (x / 8)] & (0x80 >> (x % 8))) != 0);
            black.Should().Equal(Enumerable.Range(length, length), $"the run length is {length}");
        }
    }

    private const string EveryRunLength =
        "ABHQD4D+gAL4D4D5AAMQD4D5wAbYD4D8wAcMB8B/gAeIB8B+wAfGA+A+4AMxQHwHzUAGggD4DxmACcIA+A8lgAoCgPgPLYAJAcB8B5ZABDBAHw" +
        "HiUAHQHAfAeVQAdQwA+A8pgA1AuA+A8FgA1gwA+A8CgApwIAfAeLQARgZwHwHisAEQGgB8B4pABLhsAfAeFwAQYNwHwHhUAEICgB8B4TABUAXA" +
        "fAeGwAVYGAHwHgMAEmGUA+A8YABSBlgPgPEwATAZgD4DygAECDNAfAeBgAgYNAD4DwgAEaBpAfAeTgAjYNQD4D1QAIkDWA+A9oACJhpAPgPEAA" +
        "igaYD4DxwARUNQB8B6YAIsGqA+A9wAIuGsA+A9YAJQGuA+A84AJSDYA+A8agAlQNoD4DpmACVhtAPgOpYAJYG2A+A6tgAloKgD4DqyACCAqgPg" +
        "OkoAIKCsA+A6qgAhQK4D4DqmACFgyAPgOhYAKkDKA+A6CgAqYKQD4DpaACqApgPgOlYAKqBIA+A6UgAkgG4D4DouACSgcAPgOioAKwBOA+A6Jg" +
        "ArIFAD4Do2ACtAsAPgOgYAK2CyA+A6YABSgKwHwHSYAKWBYA+A6oABMgWgHwHQYAJmDMA+A6IABNAZwHwHU4AOzUDw3AfAdqABkahkBuA+AvUA" +
        "CuahkhuA+ArUAC3NQWw3AfATqABNjUDMNwHwG1AAm5qBoG4D4CKgAWQ1A1DcB9ioAFlNQNgbgPpmoAFoNQNobgPtuoAFnNQJQbgPtmoAFmGoEs" +
        "NwH2vUACzTUCYG4D7VqABaRqBNDcB9p1AAtM1A5BuA+zagAWoagcw3AfZ6gAWqagdA3AfZagAWsagdQ3AfN6gAWuagdg3Afb1AAtg1A7huA/Ko" +
        "AFsmoFINwH6gAW0agUw3AdqABbZqBUDcBeoAFMGoFUNwFagAUyagWg3ATqABTRqBbDcBtQALBqBkDcBFQAKbNQMobsVAAgINQEBumagAQGGoDA" +
        "3bdQAIDTUBobtmoAEBI1ASDdr1AAgJmoCYbtWoAEBQ1AUDdp1AAgKmoCobs2oAEBY1AWDdnqABAXNQFw3ZagAQHDUBwNzeoAEB01AdDdvUACA8" +
        "agPBvKoAEB81AfDeoA==";

    private static byte[] Decode(byte[] data, int k, int columns, int rows, bool blackIs1 = false, bool byteAlign = false)
    {
        var parms = new PdfDictionary();
        parms.SetInt("K", k);
        parms.SetInt("Columns", columns);
        parms.SetInt("Rows", rows);
        if (blackIs1)
            parms.Set("BlackIs1", PdfBoolean.True);
        if (byteAlign)
            parms.Set("EncodedByteAlign", PdfBoolean.True);
        return new CcittFaxFilterDecoder().Decode(data, new PdfFilterDecodeContext(parms, null));
    }

    private static byte[] Pack(string bits)
    {
        bits = bits.Replace(" ", string.Empty, StringComparison.Ordinal);
        bits += new string('0', (8 - (bits.Length % 8)) % 8);
        var bytes = new byte[bits.Length / 8];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = Convert.ToByte(bits.Substring(i * 8, 8), 2);
        return bytes;
    }
}
