using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Parsing;

/// <summary>Kinds of damage from real files that other PDF tools read better than Excise did.</summary>
public class DamagedDataReadingTests
{
    /// <summary>A transfer took line ends out, so objects follow each other as in "endobj3 0 obj".</summary>
    [Fact]
    public void ObjectsWithoutALineEndBetweenThem_AreRead()
    {
        var pdf = RawPdf.Text(new RawPdf("Ordinary page text").Build());

        using var document = PdfDocument.Open(RawPdf.Latin1(pdf.Replace("endobj\n", "endobj")));

        document.PageCount.Should().Be(1);
        document.GetPage(1).Text.Should().Contain("Ordinary page text");
    }

    /// <summary>A # that no two hex digits follow is part of the name.</summary>
    [Theory]
    [InlineData("F#")]
    [InlineData("F#1")]
    [InlineData("F#zz")]
    public void ANameWithALoneNumberSign_IsRead(string name)
    {
        var pdf = new RawPdf();
        pdf.Set(3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /{name} 6 0 R >> >> /Contents 5 0 R >>");
        pdf.SetStream(5, "", $"BT /{name} 12 Tf 72 720 Td (Some words) Tj ET");

        using var document = PdfDocument.Open(pdf.Build());

        document.GetPage(1).Letters.Should().OnlyContain(letter => letter.FontName == name).And.HaveCount(10);
        using var saved = PdfDocument.Open(document.SaveToBytes());
        saved.GetPage(1).Text.Should().Contain("Some words");
    }

    /// <summary>Malicious files do this too, and what their catalog starts by itself has to be seen.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACatalogWrittenInTheTrailer_IsRead(bool withTable)
    {
        const string Catalog = "<< /Type /Catalog /Pages 2 0 R /OpenAction << /S /JavaScript /JS (1;) >> >>";
        var text = RawPdf.Text(new RawPdf("Ordinary page text").Build()).Replace("/Root 1 0 R", "/Root " + Catalog);
        text = text.Replace("/Type /Catalog /Pages 2 0 R >>", "/Type /Nothing /Pages 2 0 R >>");
        if (!withTable)
            text = text.Replace("startxref", "startxxxx");

        using var document = PdfDocument.Open(RawPdf.Latin1(text));

        document.GetPage(1).Text.Should().Contain("Ordinary page text");
        document.Catalog.ContainsKey("OpenAction").Should().BeTrue();
        using var saved = PdfDocument.Open(document.SaveToBytes());
        saved.Catalog.ContainsKey("OpenAction").Should().BeTrue();
        saved.GetPage(1).Text.Should().Contain("Ordinary page text");
    }

    /// <summary>Damage in an object stream gave one of its objects the number of the page's content, and the page came out empty.</summary>
    [Fact]
    public void ADamagedObjectInAnObjectStream_DoesNotReplaceTheRealOne()
    {
        var pdf = new RawPdf("Ordinary page text");
        pdf.SetStream(7, "/Type /ObjStm /N 1 /First 4", "5 0 >> /Half");
        var withoutTable = RawPdf.Text(pdf.Build()).Replace("startxref", "startxxxx").Replace("xref\n0", "xxxx\n0");

        using var document = PdfDocument.Open(RawPdf.Latin1(withoutTable));

        document.GetPage(1).Text.Should().Contain("Ordinary page text");
        document.LoadWarnings.Should().Contain(warning => warning.Contains("Object 5 in object stream 7 is damaged"));
    }

    [Theory]
    [InlineData("ASCIIHexDecode")]
    [InlineData("ASCII85Decode")]
    public void StrayBytesInTextEncodedData_AreLeftOut(string filter)
    {
        var content = Encoding.ASCII.GetBytes(RawPdf.ShowText("First words") + "\n" + RawPdf.ShowText("Last words", 600));
        var encoded = filter == "ASCIIHexDecode" ? Convert.ToHexString(content) + ">" : Ascii85(content) + "~>";
        var half = encoded.Length / 2 / 10 * 10;
        var pdf = new RawPdf();
        pdf.SetStream(5, $"/Filter /{filter}", encoded[..half] + "\u00FF\u0001\u00E9" + encoded[half..]);

        using var document = PdfDocument.Open(pdf.Build());
        var stream = (PdfStream)document.GetObject(5)!;

        stream.ReadableData.Should().Equal(content);
        FluentActions.Invoking(() => stream.DecodedData).Should().Throw<InvalidOperationException>("redaction has to notice the damage");
    }

    private static string Ascii85(byte[] data)
    {
        var text = new StringBuilder();
        for (var i = 0; i < data.Length; i += 4)
        {
            var count = Math.Min(4, data.Length - i);
            var value = 0u;
            for (var j = 0; j < 4; j++)
                value = value << 8 | (j < count ? data[i + j] : 0u);
            var digits = new char[5];
            for (var j = 4; j >= 0; j--, value /= 85)
                digits[j] = (char)(33 + value % 85);
            text.Append(digits, 0, count + 1);
        }
        return text.ToString();
    }
}
