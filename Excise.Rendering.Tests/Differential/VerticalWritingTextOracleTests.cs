using System;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Xunit;

namespace Excise.Rendering.Tests.Differential;

/// <summary>
/// #1902 — whole-page text of vertical (Identity-V) writing against Poppler.
/// Two columns read right-to-left must come out one line per column, not one
/// line per glyph. pdftotext is the oracle: mutool (1.2x) places every
/// vertical glyph on its own stext line, which is the defect this pins.
/// </summary>
[Trait("Kind", "Oracle")]
public class VerticalWritingTextOracleTests
{
    [Fact]
    public void IdentityV_TwoColumns_PageTextLinesMatchPdftotext()
    {
        Excise.TestSupport.OracleTools.Require(PdftotextTextExtractor.IsAvailable, "pdftotext not present");

        var path = Path.Combine(Path.GetTempPath(), $"excise-vertical-oracle-{Guid.NewGuid():N}.pdf");
        try
        {
            File.WriteAllBytes(path, TwoColumnIdentityVPdf());

            string pageText;
            using (var doc = PdfDocument.Open(path))
                pageText = doc.GetPage(1).Text;
            var poppler = PdftotextTextExtractor.ExtractPage(path, 1);
            poppler.Should().NotBeNull("pdftotext must read the fixture");

            Lines(pageText).Should().Equal(new[] { "日本語", "漢字、" });
            Lines(pageText).Should().Equal(Lines(poppler!),
                "each vertical column is one line of text, as Poppler reads it");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string[] Lines(string text) =>
        text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();

    /// <summary>
    /// Identity-V Type0 font, /ToUnicode /Identity-H so codes decode as
    /// UTF-16BE, and a FontDescriptor so independent tools accept the font.
    /// The second column stands <paramref name="secondColumnX"/> across the page.
    /// </summary>
    internal static byte[] TwoColumnIdentityVPdf(int secondColumnX = 200)
    {
        var content =
            $"BT /F0 24 Tf 1 0 0 1 300 700 Tm <65E5672C8A9E> Tj 1 0 0 1 {secondColumnX} 700 Tm <6F225B573001> Tj ET";
        return RawPdf.FromObjects([
            "<</Type/Catalog/Pages 2 0 R>>",
            "<</Type/Pages/Count 1/Kids[3 0 R]>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/Resources<</Font<</F0 4 0 R>>>>/Contents 5 0 R>>",
            "<</Type/Font/Subtype/Type0/BaseFont/Test/Encoding/Identity-V/ToUnicode/Identity-H/DescendantFonts[<</Type/Font/Subtype/CIDFontType2/BaseFont/Test/CIDSystemInfo<</Registry(Adobe)/Ordering(Identity)/Supplement "
                + "0>>/DW 1000/FontDescriptor<</Type/FontDescriptor/FontName/Test/Flags 4/FontBBox[0 -120 1000 "
                + "880]/ItalicAngle 0/Ascent 880/Descent -120/CapHeight 700/StemV 80>>>>]>>",
            RawPdf.Stream(content),
        ]);
    }
}
