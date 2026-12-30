using System.Linq;
using AwesomeAssertions;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Fonts;
using Excise.Objects.Primitives;
using Excise.TestSupport.Fixtures;
using Xunit;

namespace Excise.Core.Tests.Graphics;

/// <summary>
/// Tests for CFF-based OpenType ('OTTO') font embedding + Unicode text (#393).
/// CFF fonts are embedded as a retain-GID bare CFF subset with a CIDFontType0
/// descendant and FontFile3 stream (unlike TrueType which uses FontFile2 +
/// CIDFontType2).
/// Uses the Libertinus Serif fixture embedded in this assembly (#603) rather
/// than a system font path.
/// </summary>
public class CffOpenTypeEmbeddingTests
{
    private static string ExtractAll(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        return string.Join("\n", doc.GetPages().Select(p => new TextExtractor(p).ExtractText()));
    }

    private static byte[] AuthorWith(string text, out PdfFont font)
    {
        font = PdfFont.FromTrueType(TestFontFixtures.LoadLibertinusSerifCffBytes(), 18);
        var doc = PdfDocument.CreateNew();
        var page = doc.Pages.AddBlank(400, 200);
        using (var g = page.GetGraphics())
            g.DrawString(text, font, PdfBrush.Black, 40, 120);
        return doc.SaveToBytes();
    }

    [Fact]
    public void FromFile_CffFont_ProducesType0EmbeddedFont()
    {
        var font = PdfFont.FromTrueType(TestFontFixtures.LoadLibertinusSerifCffBytes(), 12);
        font.Should().BeOfType<PdfTrueTypeFont>();
        // Identity-H encodes 2-byte glyph ids as a hex string.
        font.EncodeString("AB").Should().StartWith("<").And.EndWith(">");
        font.EncodeString("AB").Should().HaveLength(10); // <XXXXXXXX>
    }

    [Fact]
    public void CffFont_DictionaryUsesCIDFontType0AndFontFile3()
    {
        var pdf = AuthorWith("Hello CFF", out _);
        using var doc = PdfDocument.Open(pdf);
        var page = doc.GetPage(1);

        var (_, fontDict) = page.GetFonts().First();
        fontDict.GetDirectNameOrNull("Subtype").Should().Be("Type0");
        fontDict.GetDirectNameOrNull("Encoding").Should().Be("Identity-H");
        doc.Resolve(fontDict.GetOptional("ToUnicode")!).Should().BeOfType<PdfStream>();

        var descendants = doc.Resolve(fontDict.GetOptional("DescendantFonts")!) as PdfArray;
        var cid = doc.Resolve(descendants![0]) as PdfDictionary;
        cid!.GetDirectNameOrNull("Subtype").Should().Be("CIDFontType0", "CFF uses CIDFontType0, not CIDFontType2");
        var fd = doc.Resolve(cid.GetOptional("FontDescriptor")!) as PdfDictionary;
        doc.Resolve(fd!.GetOptional("FontFile3")!).Should().BeOfType<PdfStream>("CFF is embedded in FontFile3");
    }

    [Fact]
    public void CffFont_FontFile3HasType1CSubtype()
    {
        var pdf = AuthorWith("OpenType Test", out _);
        using var doc = PdfDocument.Open(pdf);
        var page = doc.GetPage(1);

        var (_, fontDict) = page.GetFonts().First();
        var descendants = doc.Resolve(fontDict.GetOptional("DescendantFonts")!) as PdfArray;
        var cid = doc.Resolve(descendants![0]) as PdfDictionary;
        cid.Should().NotBeNull("CID font dictionary should be present");
        var fd = doc.Resolve(cid!.GetOptional("FontDescriptor")!) as PdfDictionary;
        fd.Should().NotBeNull("CFF font descriptor should be present");
        var ff3Stream = doc.Resolve(fd!.GetOptional("FontFile3")!) as PdfStream;

        // PdfStream is a PdfDictionary, so we can call GetDirectNameOrNull directly on it.
        ff3Stream!.GetDirectNameOrNull("Subtype").Should().Be("Type1C",
            "the OTTO wrapper is extracted and written as a bare CFF subset");
    }

    [Fact]
    public void CffFont_FontFile3EmbedsSubsettedBareCff()
    {
        var source = TestFontFixtures.LoadLibertinusSerifCffBytes();
        var sourceCff = SfntTables.Read(source).Copy("CFF ");
        sourceCff.Should().NotBeNull("the fixture is an OTTO font with a CFF table");

        var pdf = AuthorWith("CFF subset", out _);
        using var doc = PdfDocument.Open(pdf);
        var page = doc.GetPage(1);

        var (_, fontDict) = page.GetFonts().First();
        var descendants = doc.Resolve(fontDict.GetOptional("DescendantFonts")!) as PdfArray;
        var cid = doc.Resolve(descendants![0]) as PdfDictionary;
        var fd = doc.Resolve(cid!.GetOptional("FontDescriptor")!) as PdfDictionary;
        var ff3Stream = doc.Resolve(fd!.GetOptional("FontFile3")!) as PdfStream;

        var embedded = ff3Stream!.DecodedData;
        embedded[0].Should().Be(1, "the emitted payload is bare CFF, not an OTTO sfnt wrapper");
        embedded.Length.Should().BeLessThan(sourceCff!.Length,
            "a short authored string should not embed the full source CFF table");
        CffParser.Parse(embedded)!.NumGlyphs.Should().Be(CffParser.Parse(sourceCff)!.NumGlyphs,
            "the subset retains glyph IDs so Identity-H text keeps addressing the same glyph slots");
    }

    [Fact]
    public void CffFont_UnicodeText_RoundTripsThroughExtraction()
    {
        const string text = "Café résumé — Ø € ½";
        var pdf = AuthorWith(text, out _);

        var extracted = ExtractAll(pdf);
        extracted.Should().Contain("Café résumé");
        extracted.Should().Contain("Ø");
        extracted.Should().Contain("€");
    }

    [Fact]
    public void CffFont_RoundTripsThroughOpen_NoErrors()
    {
        var pdf = AuthorWith("CFF round trip Ω", out _);
        var act = () => PdfDocument.Open(pdf).Dispose();
        act.Should().NotThrow();
    }

    [Fact]
    public void CffFont_MeasureWidth_IsPositiveAndScalesWithText()
    {
        var font = PdfFont.FromTrueType(TestFontFixtures.LoadLibertinusSerifCffBytes(), 20);
        double w1 = font.MeasureWidth("i");
        double wLong = font.MeasureWidth("WWWWW");
        w1.Should().BeGreaterThan(0);
        wLong.Should().BeGreaterThan(w1);
    }

    [Fact]
    public void CffFont_MultiplePages_AllEmbedWithCIDFontType0()
    {
        var font = PdfFont.FromTrueType(TestFontFixtures.LoadLibertinusSerifCffBytes(), 14);
        var doc = PdfDocument.CreateNew();

        for (int i = 0; i < 3; i++)
        {
            var page = doc.Pages.AddBlank(300, 200);
            using (var g = page.GetGraphics())
                g.DrawString($"Page {i + 1} with CFF font", font, PdfBrush.Black, 20, 100);
        }

        var pdf = doc.SaveToBytes();

        using var reopened = PdfDocument.Open(pdf);
        foreach (var page in reopened.GetPages())
        {
            var (_, fontDict) = page.GetFonts().First();
            var descendants = reopened.Resolve(fontDict.GetOptional("DescendantFonts")!) as PdfArray;
            var cid = reopened.Resolve(descendants![0]) as PdfDictionary;
            cid!.GetDirectNameOrNull("Subtype").Should().Be("CIDFontType0");
        }
    }
}
