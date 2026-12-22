using AwesomeAssertions;
using Excise.Core.Filters;
using Excise.Core.Filters.Ccitt;
using Excise.Core.Primitives;
using Xunit;

namespace Excise.Core.Tests.Filters;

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
