using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Redaction;

/// <summary>
/// The width and character lists of a font after a redaction look as if the removed letters had never been in them,
/// whatever form the producer gave the lists. That the word itself is gone is checked with <see cref="SavedPdfLeakScanner"/>.
/// </summary>
public class FontListsAfterRedactionTests
{
    private const string Kept = "cab d";     // c, a, b, space, d
    private const string Word = "gef";

    [Theory]
    [InlineData("[ 32 32 250 97 [ 11 12 13 14 15 16 17 ] ]", "5 beginbfchar <0020> <0020> <0061> <0061> <0062> <0062> <0063> <0063> <0064> <0064> endbfchar 1 beginbfrange <0065> <0067> <0065> endbfrange")]
    [InlineData("[ 32 [ 250 0 ] 97 [ 11 12 13 14 ] 101 104 15 ]", "2 beginbfrange <0061> <0067> <0061> <0020> <0020> [ <0020> ] endbfrange")]
    [InlineData("[ 101 [ 15 16 17 ] 32 [ 250 ] 97 [ 11 12 13 14 ] ]", "8 beginbfchar <0067> <0067> <0065> <0065> <0063> <0063> <0061> <0061> <0066> <0066> <0062> <0062> <0020> <0020> <0064> <0064> endbfchar")]
    public void ACidFontsLists_DoNotShowThePlaceOfARemovedLetter(string widths, string map)
    {
        var text = Convert.ToHexString(System.Text.Encoding.BigEndianUnicode.GetBytes(Word + " " + Kept));
        using var document = PdfDocument.Open(PdfOf($"BT /F1 12 Tf 60 200 Td <{text}> Tj ET",
            "<< /Type /Font /Subtype /Type0 /BaseFont /AAAAAA+Test /Encoding /Identity-H /DescendantFonts [6 0 R] /ToUnicode 7 0 R >>",
            "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /AAAAAA+Test /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> " +
                $"/DW 500 /W {widths} /FontDescriptor << /Type /FontDescriptor /FontName /AAAAAA+Test /Flags 4 >> >>",
            RawPdf.Stream($"begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange {map} endcmap")));

        document.RedactText(Word, RedactionOptions.Default).VerifiedRemovals.Should().Be(1);

        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), Word).Should().BeEmpty();
        var font = Font(document);
        var cidFont = (PdfDictionary)document.Resolve(font.ResolveArray(document, "DescendantFonts")![0]);
        Flat(cidFont.ResolveArray(document, "W")!, document).Should().Be("32 [250] 97 [11 12 13 14]");
        System.Text.Encoding.Latin1.GetString(font.ResolveStream(document, "ToUnicode")!.DecodedData).ReplaceLineEndings(" ").Should()
            .Contain("5 beginbfchar <0020> <0020> <0061> <0061> <0062> <0062> <0063> <0063> <0064> <0064> endbfchar endcmap");
    }

    [Fact]
    public void ASimpleFontsWidths_EndWhereTheKeptLettersDo()
    {
        using var document = PdfDocument.Open(PdfOf($"BT /F1 12 Tf 60 200 Td ({Word} ac) Tj ET",
            "<< /Type /Font /Subtype /TrueType /BaseFont /AAAAAA+Test /Encoding /WinAnsiEncoding /FirstChar 32 /LastChar 103 /Widths [250 " +
                string.Concat(Enumerable.Repeat("0 ", 64)) + "11 12 13 14 15 16 17] /FontDescriptor << /Type /FontDescriptor /FontName /AAAAAA+Test /Flags 32 >> >>"));

        document.RedactText(Word, RedactionOptions.Default).VerifiedRemovals.Should().Be(1);

        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), Word).Should().BeEmpty();
        var font = Font(document);
        font.ResolveInt(document, "FirstChar", -1).Should().Be(32);
        font.ResolveInt(document, "LastChar", -1).Should().Be('c');
        Flat(font.ResolveArray(document, "Widths")!, document).Should().Be("250 " + string.Concat(Enumerable.Repeat("0 ", 64)) + "11 0 13",
            "b is drawn nowhere, like the removed letters");
    }

    private static PdfDictionary Font(PdfDocument document) =>
        document.GetPage(1).Resources!.ResolveDictionary(document, "Font")!.ResolveDictionary(document, "F1")!;

    private static string Flat(PdfArray array, PdfDocument document) => string.Join(" ", array.Select(item =>
        document.Resolve(item) is PdfArray inner ? "[" + Flat(inner, document) + "]"
            : document.Resolve(item).TryGetNumber(out var number) ? number.ToString(System.Globalization.CultureInfo.InvariantCulture) : "?"));

    private static byte[] PdfOf(string content, params string[] objects) => RawPdf.FromObjects([
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 400] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
        RawPdf.Stream(content),
        .. objects]);
}
