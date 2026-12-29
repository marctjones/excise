using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Tests.Fixtures;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Redaction;

/// <summary>
/// Fonts whose letters are numbered in the order in which the text first uses them, as LibreOffice and cairo write them.
/// The proof is that two documents that differ only in the removed word are the same afterwards. That the word is gone is
/// checked with <see cref="SavedPdfLeakScanner"/>.
/// </summary>
public class FontCodeRenumbererTests
{
    private const string OnPage = "The buyer NAME signed, said NAME. A café opens";
    private const string OnForm = "Form by NAME, jazz";
    private const string OnNote = "Vexed note";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheFontAndTheText_DoNotDependOnTheRemovedWord(bool cid)
    {
        using var one = Redacted("Quigley", cid);
        using var other = Redacted("Marlowe", cid);

        Parts(one, cid).Should().Equal(Parts(other, cid));
        one.GetPage(1).Text.Should().Contain("signed, said").And.Contain("A café opens").And.Contain("jazz");
        // The kept text is the text it was, read with the new numbers.
        var glyphs = Letters(one);
        glyphs.Should().Be(string.Concat(glyphs.Order()), "the numbers follow the alphabet");
    }

    [Fact]
    public void AKeptLetter_KeepsItsOutlineAndWidth()
    {
        using var before = PdfDocument.Open(PdfOf("Quigley", cid: false));
        using var after = Redacted("Quigley", cid: false);

        var (was, now) = (Drawn(before), Drawn(after));
        now.Keys.Should().NotContain("Q").And.Contain(["é", "T", "z"]);
        foreach (var (letter, look) in now) look.Should().Be(was[letter], letter);
    }

    [Theory]
    // The word space widens the code 32, which is a letter here.
    [InlineData("5 Tw ", false)]
    // An appearance that takes its fonts from the page can be drawn with others.
    [InlineData("", true)]
    public void TextThatHangsOnTheOldNumbers_KeepsThem(string state, bool inherits)
    {
        using var document = PdfDocument.Open(PdfOf("Quigley", cid: false, state, inherits, pad: "abcdefghijklmnopqrstuvwxyzABCDEFGHIJ"));
        var first = Codes(document)["T"];

        document.RedactText("Quigley", RedactionOptions.Default);

        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "Quigley").Should().BeEmpty();
        Codes(document)["T"].Should().Be(first);
    }

    [Fact]
    public void AFontWithTheNumbersOfItsTypeface_KeepsThem()
    {
        using var document = PdfDocument.Open(PdfOf("Quigley", cid: true, byUse: false));
        var before = Codes(document);

        document.RedactText("Quigley", RedactionOptions.Default);

        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "Quigley").Should().BeEmpty();
        Codes(document).Should().BeSubsetOf(before);
    }

    private static PdfDocument Redacted(string name, bool cid)
    {
        using var document = PdfDocument.Open(PdfOf(name, cid));
        document.RedactText(name, RedactionOptions.ForProfile(RedactionProfile.Maximum))
            .IsCleanSuccess.Should().BeTrue();
        var saved = document.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, name).Should().BeEmpty();
        return PdfDocument.Open(saved);
    }

    private static PdfDictionary Font(PdfDocument document) =>
        document.GetPage(1).Resources!.ResolveDictionary(document, "Font")!.ResolveDictionary(document, "F1")!;

    private static PdfDictionary Descendant(PdfDocument document) =>
        Font(document).ResolveArray(document, "DescendantFonts") is { } fonts ? (PdfDictionary)document.Resolve(fonts[0]) : Font(document);

    private static byte[] Program(PdfDocument document) =>
        Descendant(document).ResolveDictionary(document, "FontDescriptor")!.ResolveStream(document, "FontFile2")!.DecodedData;

    /// <summary>Everything that holds codes: the texts, the font program and the font's lists.</summary>
    private static List<string> Parts(PdfDocument document, bool cid) =>
    [
        Convert.ToHexString(document.GetPage(1).GetContentStreamBytes()),
        Convert.ToHexString(Program(document)),
        Encoding.Latin1.GetString(Font(document).ResolveStream(document, "ToUnicode")!.DecodedData),
        Descendant(document).ResolveArray(document, cid ? "W" : "Widths")!.ToString()!,
    ];

    private static Dictionary<string, int> Codes(PdfDocument document) =>
        ToUnicodeCMapParser.Parse(Font(document).ResolveStream(document, "ToUnicode")!.DecodedData).ToDictionary(e => e.Value, e => e.Key);

    private static string Letters(PdfDocument document) => string.Concat(Codes(document).OrderBy(e => e.Value).Select(e => e.Key));

    /// <summary>The width and the size of the outline of each letter.</summary>
    private static Dictionary<string, (double, int, double)> Drawn(PdfDocument document)
    {
        var program = Program(document);
        var glyphs = SfntRenumberer.SymbolCodes(program)!;
        var parsed = TrueTypeFontFile.Parse(program);
        var widths = Font(document).ResolveArray(document, "Widths")!;
        var first = (int)Font(document).ResolveNumber(document, "FirstChar", 0);
        return Codes(document).ToDictionary(e => e.Key, e => (widths.NumberAt(e.Value - first, document),
            SfntRenumberer.Outline(program, glyphs[e.Value]).Length, (double)parsed.AdvanceWidth(glyphs[e.Value])));
    }

    private static byte[] PdfOf(string name, bool cid, string state = "", bool noteInherits = false, string pad = "", bool byUse = true)
    {
        var typeface = TrueTypeFontFile.Parse(TestFontFixtures.LoadDejaVuSansBytes());
        var texts = new[] { pad + OnPage, OnForm, OnNote }.Select(t => t.Replace("NAME", name, StringComparison.Ordinal)).ToList();
        var letters = string.Concat(texts).Distinct().ToList();
        var glyphs = letters.Select(c => typeface.Cmap[c]).ToList();
        var codes = letters.Select((c, i) => (c, Code: byUse ? i + 1 : glyphs[i])).ToDictionary(e => e.c, e => e.Code);
        var program = byUse ? SfntRenumberer.Renumber(typeface.Data, glyphs, cid ? null : codes.Values.ToDictionary(c => c, c => c))
            : TrueTypeSubsetter.Subset(typeface.Data, glyphs.ToHashSet());
        string Show(string text) => "<" + string.Concat(text.Select(c => codes[c].ToString(cid ? "X4" : "X2"))) + "> Tj";
        double Width(char c) => typeface.AdvanceWidth(typeface.Cmap[c]) * 1000.0 / typeface.UnitsPerEm;
        FormattableString widths = $"{string.Join(" ", letters.Select(c => cid ? FormattableString.Invariant($"{codes[c]} [{Width(c)}]") : FormattableString.Invariant($"{Width(c)}")))}";

        const string fonts = "/Resources << /Font << /F1 5 0 R >> >>";
        const string descriptor = "/FontDescriptor << /Type /FontDescriptor /FontName /AAAAAA+Test /Flags 4 /FontBBox [0 0 1000 1000] /ItalicAngle 0 /Ascent 800 /Descent -200 /CapHeight 700 /StemV 80 /FontFile2 7 0 R >>";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 900 400] /Contents 4 0 R /Annots [10 0 R] /Resources << /Font << /F1 5 0 R >> /XObject << /X 8 0 R >> >> >>",
            RawPdf.Stream($"BT /F1 12 Tf {state}20 200 Td {Show(texts[0])} ET /X Do"),
            cid ? "<< /Type /Font /Subtype /Type0 /BaseFont /AAAAAA+Test /Encoding /Identity-H /DescendantFonts [9 0 R] /ToUnicode 6 0 R >>"
                : $"<< /Type /Font /Subtype /TrueType /BaseFont /AAAAAA+Test /FirstChar 1 /LastChar {letters.Count} /Widths [{widths}] {descriptor} /ToUnicode 6 0 R >>",
            RawPdf.Stream(Encoding.Latin1.GetString(ToUnicodeCMapEditor.Write(codes.Select(e => KeyValuePair.Create(e.Value, e.Key.ToString())), cid ? 2 : 1))),
            RawPdf.Stream(Encoding.Latin1.GetString(program), $"/Length1 {program.Length}"),
            RawPdf.Stream($"BT /F1 12 Tf 20 100 Td {Show(texts[1])} ET", "/Type /XObject /Subtype /Form /BBox [0 0 900 400] " + fonts),
            $"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /AAAAAA+Test /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /CIDToGIDMap /Identity /DW 1000 /W [{(cid ? widths : $"")}] {descriptor} >>",
            "<< /Type /Annot /Subtype /Stamp /Rect [20 20 300 60] /F 4 /AP << /N 11 0 R >> >>",
            RawPdf.Stream($"BT /F1 12 Tf 5 5 Td {Show(texts[2])} ET", "/Type /XObject /Subtype /Form /BBox [0 0 280 40] " + (noteInherits ? "" : fonts))]);
    }
}
