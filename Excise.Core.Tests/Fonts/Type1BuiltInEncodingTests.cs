using System;
using System.Collections.Generic;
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

    private const string NoEncodingProgram =
        "%!PS-AdobeFont-1.0: Plain 001.000\n/FontName /Plain def\ncurrentdict end\ncurrentfile eexec\n";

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

    [Fact]
    public void Parse_AProgramThatNamesStandardEncoding_AnswersItsNames()
    {
        var names = Type1BuiltInEncoding.Parse(Encoding.Latin1.GetBytes(StandardEncodingProgram));

        names.Should().NotBeNull();
        names![39].Should().Be("quoteright");
        names[0xAE].Should().Be("fi");
        names[0xE9].Should().Be("Oslash", "StandardEncoding, not WinAnsi's eacute");
    }

    [Theory]
    [InlineData(NoEncodingProgram)]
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
    public void NoEncoding_AProgramThatNamesStandardEncoding_DecodesByStandardEncoding()
    {
        // 0x27 quoteright, 0x60 quoteleft, 0xAE fi, 0xE9 Oslash: four codes where
        // StandardEncoding and the old WinAnsi default disagree.
        Extract(fontEncoding: null, "<2760AEE9>", program: StandardEncodingProgram)
            .Should().Be("’‘ﬁØ");
    }

    [Fact]
    public void AProgramThatNamesNoReadableEncoding_IsStandardEncoding()
    {
        // A Type 1 program is a Latin-text program unless it says otherwise, and
        // StandardEncoding is "the built-in encoding defined in Type 1 Latin-text
        // font programs" (ISO 32000-2 Annex D; FreeType defaults the same way).
        // 0x27 is quoteright there, not WinAnsi's quotesingle (#2213).
        Extract(fontEncoding: null, "<27>", program: NoEncodingProgram).Should().Be("’");
    }

    [Fact]
    public void Cff_CustomEncoding_DecodesByTheProgramsCodes()
    {
        // Glyph 1 "fi" at code 12, glyph 2 "A" at code 65; supplement: code 200 is "ffi".
        var cff = BuildCff(["fi", "A"], encoding: [12, 65], supplement: (200, "ffi"));

        Extract(fontEncoding: null, "<0C41C8>", program: cff, cff: true).Should().Be("ﬁAﬃ");
    }

    [Fact]
    public void Cff_DifferencesWithoutBaseEncoding_FallBackToTheCffEncoding()
    {
        var cff = BuildCff(["fi", "A"], encoding: [12, 65]);

        Extract("<< /Differences [65 /B] >>", "<410C>", program: cff, cff: true).Should().Be("Bﬁ");
    }

    [Fact]
    public void Cff_NoEncodingOperator_IsThePredefinedStandardEncoding()
    {
        var cff = BuildCff(["fi", "A"], encoding: null);

        CffParser.Parse(Encoding.Latin1.GetBytes(cff))!.BuiltInEncodingNames![0xAE].Should().Be("fi");
        Extract(fontEncoding: null, "<AE27>", program: cff, cff: true).Should().Be("ﬁ’");
    }

    [Fact]
    public void Cff_ADeclaredBaseEncoding_StillWins()
    {
        var cff = BuildCff(["fi", "A"], encoding: [12, 65]);

        Extract("/WinAnsiEncoding", "<0C>", program: cff, cff: true).Should().NotContain("ﬁ");
    }

    [Fact]
    public void ANonEmbeddedFont_DecodesAsBefore()
    {
        Extract(fontEncoding: null, "<0C>", program: null).Should().NotContain("ﬁ");
    }

    private static string Extract(string? fontEncoding, string hexString, string? program = TexProgram, bool cff = false)
    {
        using var doc = PdfDocument.Open(BuildPdf(fontEncoding, $"BT /F1 12 Tf 100 700 Td {hexString} Tj ET", program, cff));
        var letters = new TextExtractor(doc.GetPage(1)).ExtractLetters();
        return string.Concat(letters.Select(l => l.Value));
    }

    private static byte[] BuildPdf(string? fontEncoding, string content, string? program, bool cff = false)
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
                        $"/ItalicAngle 0 /Ascent 750 /Descent -250 /CapHeight 680 /StemV 80 {(cff ? "/FontFile3" : "/FontFile")} 7 0 R >>");
            objects.Add(cff
                ? $"<< /Length {program.Length} /Subtype /Type1C >>\nstream\n{program}\nendstream"
                : $"<< /Length {program.Length} /Length1 {program.Length} /Length2 0 /Length3 0 >>\nstream\n{program}\nendstream");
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

    /// <summary>
    /// A minimal CFF: .notdef plus <paramref name="glyphs"/> (custom strings,
    /// SID 391 on), each charstring a bare endchar; a format 0 custom Encoding
    /// giving glyph i + 1 the code <paramref name="encoding"/>[i], or no Encoding
    /// operator at all (the predefined Standard encoding) when null. Latin-1
    /// string for the PDF builder.
    /// </summary>
    private static string BuildCff(string[] glyphs, byte[]? encoding, (byte Code, string Name)? supplement = null)
    {
        var strings = glyphs.Concat(supplement is { } s ? [s.Name] : Array.Empty<string>()).ToList();
        var header = new byte[] { 1, 0, 4, 1 };
        var name = Index([Encoding.ASCII.GetBytes("F")]);
        var stringIndex = Index(strings.Select(Encoding.ASCII.GetBytes).ToList());
        var gsubrs = Index([]);
        var charset = new List<byte> { 0 };
        for (var i = 0; i < glyphs.Length; i++)
            charset.AddRange([(byte)((391 + i) >> 8), (byte)(391 + i)]);
        var enc = new List<byte>();
        if (encoding != null)
        {
            enc.Add((byte)(supplement != null ? 0x80 : 0));
            enc.Add((byte)encoding.Length);
            enc.AddRange(encoding);
            if (supplement is { } sup)
            {
                var sid = 391 + glyphs.Length;
                enc.AddRange([1, sup.Code, (byte)(sid >> 8), (byte)sid]);
            }
        }

        var charStrings = Index(Enumerable.Range(0, glyphs.Length + 1).Select(_ => new byte[] { 14 }).ToList());
        var dictLength = 12 + (encoding != null ? 6 : 0);
        var charsetAt = header.Length + name.Length + (2 + 1 + 2 + dictLength) + stringIndex.Length + gsubrs.Length;
        var encodingAt = charsetAt + charset.Count;
        var charStringsAt = encodingAt + enc.Count;
        var dict = new List<byte>();
        dict.AddRange(Int(charsetAt)); dict.Add(15);
        if (encoding != null) { dict.AddRange(Int(encodingAt)); dict.Add(16); }
        dict.AddRange(Int(charStringsAt)); dict.Add(17);
        var all = header.Concat(name).Concat(Index([dict.ToArray()])).Concat(stringIndex).Concat(gsubrs)
            .Concat(charset).Concat(enc).Concat(charStrings).ToArray();
        return Encoding.Latin1.GetString(all);

        static byte[] Int(int v) => [29, (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];

        static byte[] Index(IReadOnlyList<byte[]> items)
        {
            if (items.Count == 0) return [0, 0];
            var o = new List<byte> { (byte)(items.Count >> 8), (byte)items.Count, 1, 1 };
            var at = 1;
            foreach (var it in items) { at += it.Length; o.Add((byte)at); }
            foreach (var it in items) o.AddRange(it);
            return [.. o];
        }
    }
}
