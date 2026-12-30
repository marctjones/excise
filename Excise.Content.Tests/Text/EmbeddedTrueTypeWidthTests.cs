using System.IO;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Fonts;
using Excise.TestSupport;
using Excise.TestSupport.Fixtures;
using Xunit;

namespace Excise.Content.Tests.Text;

/// <summary>
/// #1102 — a simple TrueType font with an embedded program (/FontFile2) but NO
/// /Widths array. The width cascade used to fall through to a flat 600 for
/// every glyph; now it reads the real advance from the embedded program.
/// </summary>
public class EmbeddedTrueTypeWidthTests
{
    /// <summary>
    /// One page, one line of text in a /TrueType font whose /FontDescriptor
    /// embeds DejaVuSans via /FontFile2, with NO /Widths on the font dict.
    /// </summary>
    private static byte[] BuildPdf(byte[] ttf)
    {
        var content = "BT /F1 100 Tf 50 700 Td (HII) Tj ET\n";
        // Font: NO /Widths. WinAnsi so 'H'/'I' map by ASCII.
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> "
                + "/Contents 4 0 R >>",
            RawPdf.Stream(content),
            "<< /Type /Font /Subtype /TrueType /BaseFont /DejaVuSans /FirstChar 32 /LastChar 255 "
                + "/Encoding /WinAnsiEncoding /FontDescriptor 6 0 R >>",
            "<< /Type /FontDescriptor /FontName /DejaVuSans /Flags 32 /FontBBox [-1021 -463 1793 1233] "
                + "/ItalicAngle 0 /Ascent 928 /Descent -236 /CapHeight 928 /StemV 80 /FontFile2 7 0 R >>",
            // The embedded program (raw ttf).
            RawPdf.Stream(ttf, $"/Length1 {ttf.Length}"),
        ]);
    }

    [Fact]
    public void SimpleTrueTypeWithoutWidths_UsesTheEmbeddedProgramAdvance_NotFlat600()
    {
        var ttf = TestFontFixtures.LoadDejaVuSansBytes();
        var font = TrueTypeFontFile.Parse(ttf);

        // Ground truth from the font itself: 'H' advance in text-space points
        // at 100pt.
        var gid = font.GidForCodepoint('H');
        gid.Should().BeGreaterThan(0, "DejaVuSans must contain 'H'");
        var expectedH = font.AdvanceWidth(gid) * 100.0 / font.UnitsPerEm;
        // Sanity: DejaVuSans 'H' is much wider than 'I'; both differ from the
        // flat-600 guess (60pt at 100pt), so the test can tell them apart.
        var flat600 = 600.0 / 1000.0 * 100.0;
        expectedH.Should().NotBeApproximately(flat600, 1.0,
            "the fixture only proves something if the real advance differs from 600");

        using var doc = PdfDocument.Open(BuildPdf(ttf));
        var letters = doc.GetPage(1).Letters.Where(l => l.Value == "H").ToList();
        letters.Should().NotBeEmpty("the 'H' must extract");

        letters[0].Width.Should().BeApproximately(expectedH, 1.0,
            "the advance must come from the embedded /FontFile2 program, not the flat-600 " +
            "fallback the cascade used before #1102");
    }
}
