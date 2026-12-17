using System.IO;
using System.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Text;
using Xunit;

namespace Excise.Core.Tests.Fonts;

/// <summary>
/// An embedded Type 1 program's own encoding (#2200). ISO 32000-2 §9.6.5: with no
/// <c>/Encoding</c> in the font dictionary, or a <c>/Differences</c> dictionary
/// without <c>/BaseEncoding</c>, the codes mean the glyphs the program's encoding
/// array names. TeX's Computer Modern puts ff, fi, fl, ffi and ffl at codes 11-15;
/// decoding them through WinAnsi dropped every ligature from extraction, so a
/// search for "office" or "nonprofit" in a LaTeX document found nothing and a
/// redaction of those words left them in place. Each fixture omits the key whose
/// default it pins (CLAUDE.md rule 7). The program is only the cleartext part,
/// which is all extraction reads.
/// </summary>
public class Type1BuiltInEncodingTests
{
    private const string TexProgram =
        "%!PS-AdobeFont-1.0: CMR10 003.002\n" +
        "/FontName /CMR10 def\n" +
        "/Encoding 256 array\n0 1 255 {1 index exch /.notdef put} for\n" +
        "dup 11 /ff put\ndup 12 /fi put\ndup 13 /fl put\ndup 14 /ffi put\ndup 15 /ffl put\n" +
        "dup 65 /A put\ndup 111 /o put\ndup 99 /c put\ndup 101 /e put\ndup 114 /r put\n" +
        "readonly def\ncurrentdict end\ncurrentfile eexec\n";

    private const string StandardEncodingProgram =
        "%!PS-AdobeFont-1.0: Plain 001.000\n/FontName /Plain def\n/Encoding StandardEncoding def\n" +
        "currentdict end\ncurrentfile eexec\n";

    [Fact]
    public void Parse_ReadsTheDupPutEntries()
    {
        var names = Type1BuiltInEncoding.Parse(Encoding.Latin1.GetBytes(TexProgram));

        names.Should().NotBeNull();
        names![12].Should().Be("fi");
        names[14].Should().Be("ffi");
        names[65].Should().Be("A");
        names[66].Should().BeNull("the array leaves code 66 at .notdef, which no dup entry names");
    }

    [Theory]
    [InlineData(StandardEncodingProgram)]
    [InlineData("not a font")]
    [InlineData("dup 99999999999999999999 /x put")]
    public void Parse_AnswersNull_WhenTheProgramListsNoCodes(string program)
    {
        Type1BuiltInEncoding.Parse(Encoding.Latin1.GetBytes(program)).Should().BeNull();
    }

    [Fact]
    public void NoEncoding_DecodesTheProgramsLigatures()
    {
        // "o" ffi "c" "e" "r": the word TeX sets for "officer".
        var text = Extract(fontEncoding: null, "<6F0E636572>");

        text.Should().Be("oﬃcer");
    }

    [Fact]
    public void NoEncoding_EveryTexLigatureCode()
    {
        Extract(fontEncoding: null, "<0B0C0D0E0F>").Should().Be("ﬀﬁﬂﬃﬄ");
    }

    [Fact]
    public void DifferencesWithoutBaseEncoding_FallBackToTheProgramsEncoding()
    {
        // /Differences overrides 65; code 12 has no override, so its base is the
        // program's array, not WinAnsi.
        Extract("<< /Differences [65 /B] >>", "<410C>").Should().Be("Bﬁ");
    }

    [Theory]
    [InlineData("/WinAnsiEncoding")]
    [InlineData("<< /BaseEncoding /WinAnsiEncoding /Differences [65 /B] >>")]
    public void ADeclaredBaseEncoding_StillWins(string encoding)
    {
        Extract(encoding, "<0C>").Should().NotContain("ﬁ", "the PDF names its own base encoding");
    }

    [Fact]
    public void AProgramWithoutAnEncodingArray_DecodesAsBefore()
    {
        Extract(fontEncoding: null, "<0C>", program: StandardEncodingProgram)
            .Should().NotContain("ﬁ");
    }

    [Fact]
    public void ANonEmbeddedFont_DecodesAsBefore()
    {
        Extract(fontEncoding: null, "<0C>", program: null).Should().NotContain("ﬁ");
    }

    private static string Extract(string? fontEncoding, string hexString, string? program = TexProgram)
    {
        using var doc = PdfDocument.Open(BuildPdf(fontEncoding, $"BT /F1 12 Tf 100 700 Td {hexString} Tj ET", program));
        var letters = new TextExtractor(doc.GetPage(1)).ExtractLetters();
        return string.Concat(letters.Select(l => l.Value));
    }

    private static byte[] BuildPdf(string? fontEncoding, string content, string? program)
    {
        var encoding = fontEncoding != null ? $" /Encoding {fontEncoding}" : "";
        var descriptor = program != null ? " /FontDescriptor 6 0 R" : "";
        var objects = new System.Collections.Generic.List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            $"<< /Type /Font /Subtype /Type1 /BaseFont /ABCDEF+CMR10 /FirstChar 11 /LastChar 114 /Widths [{string.Join(' ', Enumerable.Repeat("500", 104))}]{encoding}{descriptor} >>",
        };
        if (program != null)
        {
            objects.Add("<< /Type /FontDescriptor /FontName /ABCDEF+CMR10 /Flags 4 /FontBBox [0 -250 1000 750] " +
                        "/ItalicAngle 0 /Ascent 750 /Descent -250 /CapHeight 680 /StemV 80 /FontFile 7 0 R >>");
            objects.Add($"<< /Length {program.Length} /Length1 {program.Length} /Length2 0 /Length3 0 >>\nstream\n{program}\nendstream");
        }

        using var ms = new MemoryStream();
        var offsets = new long[objects.Count + 1];
        void Write(string s) { var b = Encoding.Latin1.GetBytes(s); ms.Write(b, 0, b.Length); }
        Write("%PDF-1.4\n");
        for (var i = 0; i < objects.Count; i++)
        {
            offsets[i + 1] = ms.Position;
            Write($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xref = ms.Position;
        Write($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        for (var i = 1; i <= objects.Count; i++)
            Write($"{offsets[i]:D10} 00000 n \n");
        Write($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return ms.ToArray();
    }
}
