using System.Text;
using AwesomeAssertions;
using Excise.Assembly;
using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Encryption;
using Excise.Objects.Parsing;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>What a damaged file keeps when it is read and saved, and what Excise says about the rest (#2726-#2728).</summary>
public class DamagedFileSaveTests
{
    /// <summary>As pdfium's embedded_attachments_with_desc.pdf has it: the quotes cost the whole attached file.</summary>
    [Fact]
    public void AValueInDoubleQuotes_DoesNotCostItsObject()
    {
        using var document = PdfDocument.Open(Pdf(
            "<< /Params << /CheckSum \"72AFCDDE\" /Size 3 >> /Length 3 >>\nstream\n345\nendstream"));
        document.DescribeUnreadableObjects().Should().BeNull();

        using var saved = PdfDocument.Open(document.SaveToBytes());

        var file = saved.Resolve(saved.Catalog.GetOptional("Extra")!).Should().BeOfType<PdfStream>().Subject;
        file.DecodedData.Should().Equal("345"u8.ToArray());
        var values = file.GetOptional("Params").Should().BeOfType<PdfDictionary>().Subject;
        values.GetOptional("CheckSum").Should().BeOfType<PdfString>().Which.Bytes.Should().Equal("\"72AFCDDE\""u8.ToArray());
        values.GetDirectInt("Size").Should().Be(3);
    }

    [Fact]
    public void AnObjectThatCannotBeRead_IsReportedUntilASaveLeavesItOut()
    {
        using var document = PdfDocument.Open(Pdf("[ /Lab 4< /WhitePoint [1 1 1] >> ]"));

        document.DescribeUnreadableObjects().Should().StartWith("One part of this file is damaged");
        using var saved = PdfDocument.Open(document.SaveToBytes());
        saved.DescribeUnreadableObjects().Should().BeNull("nothing more is lost by saving again");
    }

    [Theory]
    [InlineData("<< /Fine true >>", "4 0 R")]
    [InlineData("<< /Fine true >>", "99 0 R")]
    public void AFileWithNothingUnreadable_IsNotReported(string extra, string reference)
    {
        using var document = PdfDocument.Open(Pdf(extra, reference));

        document.DescribeUnreadableObjects().Should().BeNull();
    }

    /// <summary>As in pdfium's bug_440028542.pdf: written without its point, the number was an integer out of range.</summary>
    [Fact]
    public void AVeryLargeNumber_IsStillANumberAfterASecondSave()
    {
        using var document = PdfDocument.Open(Pdf("[ 0 1 -340282346600000016151267322115014000640.000000 ]"));
        using var once = PdfDocument.Open(document.SaveToBytes());
        using var twice = PdfDocument.Open(once.SaveToBytes());

        twice.DescribeUnreadableObjects().Should().BeNull();
        twice.Resolve(twice.Catalog.GetOptional("Extra")!).Should().BeOfType<PdfArray>()
            .Which[2].GetNumber().Should().Be(-340282346600000016151267322115014000640.0);
    }

    [Theory]
    [InlineData("(one\rtwo)", "one\ntwo")]
    [InlineData("(one\r\ntwo)", "one\ntwo")]
    [InlineData("(one\ntwo)", "one\ntwo")]
    [InlineData("(one\r\rtwo)", "one\n\ntwo")]
    [InlineData("(one\n\rtwo)", "one\n\ntwo")]
    [InlineData("(one\\rtwo)", "one\rtwo")]
    [InlineData("(one\\015two)", "one\rtwo")]
    [InlineData("(one\\\rtwo)", "onetwo")]
    [InlineData("(one\\\r\ntwo)", "onetwo")]
    public void AnEndOfLineInAString_IsOneLineFeed(string written, string read)
    {
        using var document = PdfDocument.Open(Pdf(written));

        document.Resolve(document.Catalog.GetOptional("Extra")!).Should().BeOfType<PdfString>()
            .Which.Bytes.Should().Equal(Encoding.Latin1.GetBytes(read));
        using var saved = PdfDocument.Open(document.SaveToBytes());
        saved.Resolve(saved.Catalog.GetOptional("Extra")!).Should().BeOfType<PdfString>()
            .Which.Bytes.Should().Equal(Encoding.Latin1.GetBytes(read));
    }

    /// <summary>Encrypted bytes and keys: a writer may have left a carriage return in them unescaped.</summary>
    [Fact]
    public void WhereNothingSaysOtherwise_AStringKeepsItsBytes()
    {
        using var parser = new PdfParser("(\r\n\r)"u8.ToArray());

        parser.ParseObject().Should().BeOfType<PdfString>().Which.Bytes.Should().Equal("\r\n\r"u8.ToArray());
    }

    [Fact]
    public void ACarriageReturnThatIsMeant_SurvivesEncryption()
    {
        using var document = PdfDocument.Open(Pdf("(one\\rtwo)"));
        var bytes = document.SaveToBytes(new PdfEncryptionOptions { UserPassword = "secret" });

        using var saved = PdfDocument.Open(bytes, new PdfOpenOptions { UserPassword = "secret" });
        saved.Resolve(saved.Catalog.GetOptional("Extra")!).Should().BeOfType<PdfString>()
            .Which.Bytes.Should().Equal("one\rtwo"u8.ToArray());
    }

    [Fact]
    public void ExtractingAPageTheListDoesNotHave_SaysSo()
    {
        using var document = PdfDocument.Open(Pdf("null", kids: "3 0 R", count: 3));
        document.PageCount.Should().Be(3, "the file says so");

        var extract = () => PdfDocumentSplitter.ExtractPages(document, [0, 2]);

        extract.Should().Throw<PdfParseException>()
            .WithMessage("Page 3 is missing from this damaged file: it claims 3 pages, but its page list has 1");
    }

    /// <summary>As in pdfium's bug_1229106.pdf.</summary>
    [Fact]
    public void APageListedTwice_IsExtractedTwice()
    {
        using var document = PdfDocument.Open(Pdf("null", kids: "3 0 R 3 0 R", count: 2));

        using var copy = PdfDocumentSplitter.ExtractPages(document, [1, 0]);

        using var saved = PdfDocument.Open(copy.SaveToBytes());
        saved.PageCount.Should().Be(2);
        saved.GetPages().Select(page => page.Width).Should().Equal(100, 100);
    }

    /// <summary>One page, and an object 4 that the catalog names as /Extra.</summary>
    private static byte[] Pdf(string extra, string reference = "4 0 R", string kids = "3 0 R", int count = 1)
    {
        string[] objects =
        [
            $"<< /Type /Catalog /Pages 2 0 R /Extra {reference} >>",
            $"<< /Type /Pages /Kids [{kids}] /Count {count} >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 200] >>",
            extra,
        ];
        var text = new StringBuilder("%PDF-1.7\n");
        var table = new StringBuilder($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        for (var i = 0; i < objects.Length; i++)
        {
            table.Append(text.Length.ToString("D10")).Append(" 00000 n \n");
            text.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");
        }
        var start = text.Length;
        text.Append(table).Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(text.ToString());
    }
}
