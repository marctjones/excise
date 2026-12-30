using System.Linq;
using AwesomeAssertions;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.TestSupport.Content;
using Xunit;

namespace Excise.Content.Tests;

/// <summary>
/// #2184: ISO 32000-2 §9.2.4. A simple font WITH /Widths gives every code outside
/// FirstChar..LastChar the FontDescriptor's /MissingWidth, whose default is 0. The
/// walker applied /MissingWidth only when it was above 0 and otherwise used the
/// standard-14 metrics or 600, so an undefined code pushed every later glyph on
/// the line (and the redaction bounds built from them) to the right. The fixtures
/// OMIT /MissingWidth on purpose (CLAUDE.md rule 7). mutool agrees: in
/// pdf.js Type3WordSpacing.pdf it advances the undefined space by 0.
/// </summary>
public class MissingWidthDefaultTests
{
    private const double FontSize = 12;
    private const double TextX = 100;

    // Helvetica is standard-14, so the old fallback had a real width (x = 500)
    // to wrongly substitute. /Widths covers only "A" (500).
    private static byte[] HelveticaWithWidthsFor(string missingWidthEntry) => ContentStreamFixture.Build(
        content: $"BT /F1 {FontSize} Tf {TextX} 700 Td (AxA) Tj ET\n",
        fontObject:
            "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica "
          + "/FirstChar 65 /LastChar 65 /Widths [500] /FontDescriptor 6 0 R >>\nendobj\n",
        extraObjects:
            "6 0 obj\n<< /Type /FontDescriptor /FontName /Helvetica /Flags 32 "
          + $"/FontBBox [0 0 1000 1000] /ItalicAngle 0 /Ascent 718 /Descent -207 /CapHeight 718 /StemV 88 {missingWidthEntry}>>\nendobj\n");

    [Theory]
    [InlineData("", 0.0)]                   // absent: the spec default 0
    [InlineData("/MissingWidth 250 ", 3.0)] // stated: 250/1000 * 12
    public void CodeOutsideWidths_AdvancesByMissingWidth(string missingWidthEntry, double expectedAdvance)
    {
        using var doc = PdfDocument.Open(HelveticaWithWidthsFor(missingWidthEntry));
        var letters = ContentStreamFixture.ExtractLetters(doc.GetPage(1)).OrderBy(l => l.StartX).ToList();

        letters.Should().HaveCount(3);
        letters[1].StartX.Should().BeApproximately(TextX + 6, 0.01, "A advances 500/1000 * 12 = 6pt");
        letters[2].StartX.Should().BeApproximately(TextX + 6 + expectedAdvance, 0.01,
            "x is outside /Widths, so it advances by /MissingWidth (default 0), not Helvetica's 500");
    }

    [Fact]
    public void Type3CodeOutsideWidths_WithNoDescriptor_AdvancesZero()
    {
        // The pdf.js Type3WordSpacing shape: a space with no width entry.
        var pdf = ContentStreamFixture.Build(
            content: $"BT /F1 10 Tf {TextX} 700 Td ( a) Tj ET\n",
            fontObject:
                "5 0 obj\n<< /Type /Font /Subtype /Type3 /FontBBox [0 0 750 750] "
              + "/FontMatrix [0.001 0 0 0.001 0 0] /CharProcs 6 0 R /Encoding 7 0 R "
              + "/FirstChar 97 /LastChar 97 /Widths [1000] /Resources << >> >>\nendobj\n",
            extraObjects:
                "6 0 obj\n<< /a 8 0 R >>\nendobj\n"
              + "7 0 obj\n<< /Type /Encoding /Differences [97 /a] >>\nendobj\n"
              + "8 0 obj\n<< /Length 27 >>\nstream\n1000 0 d0\n0 0 700 700 re f\nendstream\nendobj\n");

        using var doc = PdfDocument.Open(pdf);
        var a = ContentStreamFixture.ExtractLetters(doc.GetPage(1)).Single(l => l.Value == "a");

        a.StartX.Should().BeApproximately(TextX, 0.01, "the width-less space advances 0, as mutool draws it");
    }
}
