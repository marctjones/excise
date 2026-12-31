using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Fonts;
using Excise.Objects.Primitives;
using Excise.Redaction.Fonts;
using Excise.TestSupport;
using Excise.TestSupport.Fixtures;
using Xunit;

namespace Excise.Redaction.Tests;

/// <summary>Fonts that hold every plain letter whether the text uses it or not, as ReportLab and tFPDF write them.</summary>
public class FontStandingLettersTests
{
    private const string Plain = " !\"#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~";
    private static readonly TrueTypeFontFile Typeface = TrueTypeFontFile.Parse(TestFontFixtures.LoadDejaVuSansBytes());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARemovedNamesSpecialLetters_LeaveTheFont(bool cid)
    {
        var original = Page("Шуша", "Kept Łódź", cid);
        using var document = PdfDocument.Open(original);
        HeldBy(document, cid).Should().Contain("Шуша").And.Contain("Łódź");
        HasOutline(SavedPdfLeakScanner.StreamBodies(original), 'Ш').Should().BeTrue("the check below has to be able to find it");

        document.RedactText("Шуша", RedactionOptions.Default);

        var bytes = document.SaveToBytes();
        var bodies = SavedPdfLeakScanner.StreamBodies(bytes);
        HasOutline(bodies, 'Ш').Should().BeFalse();
        HasOutline(bodies, 'ш').Should().BeFalse();
        HasOutline(bodies, 'ź').Should().BeTrue();
        using var saved = PdfDocument.Open(bytes);
        var held = HeldBy(saved, cid);
        held.Should().NotContainAny("Ш", "у", "ш", "а");
        held.Should().Contain("Łódź").And.Contain("Q", "nothing says that it was ever drawn or not");
        saved.GetPage(1).Text.Should().Contain("Kept Łódź");
    }

    [Fact]
    public void ARemovedPlainLetter_StaysAmongTheOthersThatNothingDraws()
    {
        var original = Page("Quigley", "Kept Łódź", false);
        SavedPdfLeakScanner.FindTerm(original, "Quigley").Should().NotBeEmpty();
        using var document = PdfDocument.Open(original);
        var before = Program(document);

        document.RedactText("Quigley", RedactionOptions.Default);

        var bytes = document.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(bytes, "Quigley").Should().BeEmpty();
        using var saved = PdfDocument.Open(bytes);
        Program(saved).Should().Equal(before);
        saved.GetPage(1).Text.Should().NotContain("Quigley").And.Contain("Kept Łódź");
    }

    /// <summary>Whether one of the streams holds the bytes that draw the letter.</summary>
    private static bool HasOutline(IReadOnlyList<string> bodies, char letter)
    {
        var tables = SfntTables.Read(Typeface.Data);
        byte[] Table(string tag) => tables.Bytes(tables.All.Single(t => t.Tag == tag)).ToArray();
        var loca = Table("loca");
        var wide = Table("head")[51] == 1;
        int Offset(int glyph) => wide
            ? BinaryPrimitives.ReadInt32BigEndian(loca.AsSpan(4 * glyph))
            : 2 * BinaryPrimitives.ReadUInt16BigEndian(loca.AsSpan(2 * glyph));
        var gid = Typeface.Cmap[letter];
        var outline = Encoding.Latin1.GetString(Table("glyf")[Offset(gid)..Offset(gid + 1)]);
        outline.Length.Should().BeGreaterThan(20);
        return bodies.Any(body => body.Contains(outline, StringComparison.Ordinal));
    }

    /// <summary>Every character that the program has an outline of or that a list of the font names.</summary>
    private static string HeldBy(PdfDocument document, bool cid)
    {
        var font = (PdfDictionary)document.GetObject(5)!;
        var outlines = SfntGlyphEditor.OutlineGids(Program(document))!;
        var text = ToUnicodeCMapParser.Parse(((PdfStream)document.GetObject(7)!).DecodedData);
        var drawn = Enumerable.Range(0, Typeface.GlyphCount).Where(outlines.Contains).ToHashSet();
        var letters = Typeface.Cmap.Where(entry => drawn.Contains(entry.Value) && entry.Key < 0x500).Select(entry => (char)entry.Key);
        var listed = text.Values.ToHashSet();
        if (cid)
        {
            var descendant = (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(font["DescendantFonts"]))[0]);
            listed.UnionWith(FontGlyphWidthEditor.ReadW(document, descendant)!.Keys.Select(c => ((char)c).ToString()));
            var map = ((PdfStream)document.GetObject(8)!).DecodedData;
            listed.UnionWith(Enumerable.Range(0, map.Length / 2).Where(c => (map[2 * c] | map[2 * c + 1]) != 0).Select(c => ((char)c).ToString()));
        }
        else
        {
            var widths = (PdfArray)document.Resolve(font["Widths"]);
            var first = (int)((PdfInteger)document.Resolve(font["FirstChar"])).Value;
            listed.UnionWith(Codes.Where(code => code.Value >= first && code.Value < first + widths.Count
                && widths[code.Value - first] is not PdfInteger { Value: 0 }).Select(code => code.Key.ToString()));
        }
        var all = letters.Select(c => c.ToString()).Union(listed).ToHashSet();
        // The words the tests ask for, with only the letters that are there.
        return string.Join(" ", new[] { "Шуша", "Łódź", Plain }.Select(word => string.Concat(word.Where(c => all.Contains(c.ToString())))));
    }

    private static byte[] Program(PdfDocument document) => ((PdfStream)document.GetObject(6)!).DecodedData;

    private static readonly Dictionary<char, int> Codes =
        Plain.Select(c => (c, (int)c)).Concat("ШушаŁódź".Where(c => c > 0x7F).Distinct().Select((c, i) => (c, i + 1))).ToDictionary(e => e.Item1, e => e.Item2);

    private static byte[] Page(string removed, string kept, bool cid)
    {
        int Code(char c) => cid ? c : Codes[c];
        int Glyph(int c) => Typeface.Cmap[c];
        var letters = (Plain + removed + kept).Distinct().OrderBy(c => c).ToList();
        var program = TrueTypeSubsetter.Subset(Typeface.Data, letters.Select(c => Glyph(c)).ToHashSet());
        if (!cid) program = WithCodes(program, letters.ToDictionary(Code, c => Glyph(c)));
        string Width(char c) => (Typeface.AdvanceWidth(Glyph(c)) * 1000 / Typeface.UnitsPerEm).ToString(CultureInfo.InvariantCulture);
        string Show(string text) => "<" + string.Concat(text.Select(c => Code(c).ToString(cid ? "X4" : "X2", CultureInfo.InvariantCulture))) + "> Tj";
        const string descriptor = "/FontDescriptor << /Type /FontDescriptor /FontName /AAAAAA+DejaVuSans /Flags 4 /FontBBox [-1021 -463 1793 1232] /ItalicAngle 0 /Ascent 928 /Descent -236 /CapHeight 729 /StemV 80 /FontFile2 6 0 R >>";
        var map = new byte[2 * 0x500];
        foreach (var c in letters) (map[2 * c], map[2 * c + 1]) = ((byte)(Glyph(c) >> 8), (byte)Glyph(c));
        var byCode = letters.ToDictionary(Code);
        var font = cid
            ? "<< /Type /Font /Subtype /Type0 /BaseFont /AAAAAA+DejaVuSans /Encoding /Identity-H /ToUnicode 7 0 R /DescendantFonts [<< /Type /Font /Subtype /CIDFontType2 /BaseFont /AAAAAA+DejaVuSans "
                + $"/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> /CIDToGIDMap 8 0 R /W [{string.Join(" ", letters.Select(c => $"{(int)c} [{Width(c)}]"))}] {descriptor} >>] >>"
            : $"<< /Type /Font /Subtype /TrueType /BaseFont /AAAAAA+DejaVuSans /ToUnicode 7 0 R /FirstChar 0 /LastChar 126 /Widths [{string.Join(" ", Enumerable.Range(0, 127).Select(i => byCode.TryGetValue(i, out var c) ? Width(c) : "0"))}] {descriptor} >>";
        var digits = cid ? "X4" : "X2";
        var toUnicode = $"begincmap 1 begincodespacerange <{0.ToString(digits, null)}> <{(cid ? "FFFF" : "FF")}> endcodespacerange "
            + $"{letters.Count} beginbfchar {string.Join(" ", letters.Select(c => $"<{Code(c).ToString(digits, CultureInfo.InvariantCulture)}> <{(int)c:X4}>"))} endbfchar endcmap";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            RawPdf.Stream($"BT /F1 12 Tf 72 700 Td {Show(removed)} 0 -30 Td {Show(kept)} ET"),
            font,
            RawPdf.Stream(Encoding.Latin1.GetString(program)),
            RawPdf.Stream(toUnicode),
            RawPdf.Stream(Encoding.Latin1.GetString(map))]);
    }

    /// <summary>The program with one cmap, from the codes of the font to its glyphs.</summary>
    private static byte[] WithCodes(byte[] program, Dictionary<int, int> glyphs)
    {
        var tables = SfntTables.Read(program);
        var cmap = new byte[12 + 10 + 2 * 256];
        (cmap[3], cmap[5], cmap[11], cmap[13]) = (1, 1, 12, 6);
        (cmap[14], cmap[15]) = ((10 + 512) >> 8, (10 + 512) & 0xFF);
        cmap[20] = 1;
        foreach (var (code, glyph) in glyphs) (cmap[22 + 2 * code], cmap[23 + 2 * code]) = ((byte)(glyph >> 8), (byte)glyph);
        var all = tables.All.ToDictionary(t => t.Tag, t => tables.Bytes(t).ToArray(), StringComparer.Ordinal);
        all["cmap"] = cmap;
        return SfntWriter.Write(tables.Version, all);
    }
}
