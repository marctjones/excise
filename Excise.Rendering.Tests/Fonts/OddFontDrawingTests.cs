using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Fonts;

/// <summary>Fonts from real files that other PDF tools drew better than Excise did.</summary>
[Trait("Kind", "Unit")]
public class OddFontDrawingTests
{
    /// <summary>The second code names no glyph. It once cost the whole line its /Widths, so spaces closed up.</summary>
    [Fact]
    public void ACodeWithoutACharacter_KeepsItsWidth()
    {
        var program = LiberationSans();
        var pdf = new RawPdf();
        pdf.SetStream(5, "", "BT /F1 20 Tf 10 20 Td (A\\001A) Tj ET");
        pdf.Set(6, "<< /Type /Font /Subtype /TrueType /BaseFont /ABCDEF+Test /Encoding << /Differences [1 /nosuchglyph 65 /A] >> "
            + $"/FirstChar 1 /LastChar 65 /Widths [3000 {string.Join(' ', Enumerable.Repeat(667, 64))}] /FontDescriptor 7 0 R >>");
        pdf.Set(7, "<< /Type /FontDescriptor /FontName /ABCDEF+Test /Flags 32 /FontBBox [0 -200 1000 900] /ItalicAngle 0 "
            + "/Ascent 900 /Descent -200 /CapHeight 700 /StemV 80 /FontFile2 8 0 R >>");
        pdf.SetStream(8, $"/Length1 {program.Length}", program);

        using var page = Render(pdf);

        // The second A starts at 10 + 20 * (0.667 + 3).
        LastInkedColumn(page).Should().BeInRange(94, 98);
    }

    /// <summary>The names stand for the ohm, increment and micro signs, which symbol faces have as Greek letters.</summary>
    [Fact]
    public void GreekNamesOfASymbolFont_AreDrawn()
    {
        var missing = new List<string>();
        var pdf = new RawPdf();
        pdf.SetStream(5, "", "BT /F1 20 Tf 10 20 Td <010203> Tj ET");
        pdf.Set(6, "<< /Type /Font /Subtype /Type1 /BaseFont /Symbol /Encoding << /Differences [1 /mu /Omega /Delta] >> >>");

        using var page = Render(pdf, new RenderOptions { Dpi = 72, MissingFontSink = missing });

        missing.Should().BeEmpty();
    }

    /// <summary>The program can't be read, so another face draws the text; most have no Chinese letters.</summary>
    [Fact]
    public void ADamagedChineseFont_IsDrawnInAFaceWithItsLetters()
    {
        using var chinese = SKFontManager.Default.MatchCharacter(0x4E2D);
        Assert.SkipWhen(chinese == null, "the system has no Chinese font.");
        var missing = new List<string>();
        var pdf = new RawPdf();
        pdf.SetStream(5, "", "BT /F1 20 Tf 10 20 Td <00010002> Tj ET");
        pdf.Set(6, "<< /Type /Font /Subtype /Type0 /BaseFont /ABCDEF+Lost /Encoding /Identity-H /DescendantFonts [7 0 R] /ToUnicode 10 0 R >>");
        pdf.Set(7, "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /ABCDEF+Lost /DW 1000 /FontDescriptor 8 0 R "
            + "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> >>");
        pdf.Set(8, "<< /Type /FontDescriptor /FontName /ABCDEF+Lost /Flags 4 /FontBBox [0 0 1000 1000] /ItalicAngle 0 "
            + "/Ascent 900 /Descent -100 /CapHeight 700 /StemV 80 /FontFile2 9 0 R >>");
        pdf.SetStream(9, "", "not a font");
        pdf.SetStream(10, "", "1 begincodespacerange <0000> <FFFF> endcodespacerange "
            + "2 beginbfchar <0001> <4E2D> <0002> <56FD> endbfchar");

        using var page = Render(pdf, new RenderOptions { Dpi = 72, MissingFontSink = missing });

        missing.Should().BeEmpty();
        LastInkedColumn(page).Should().BeGreaterThan(30, "both letters are drawn");
    }

    private static SKBitmap Render(RawPdf pdf, RenderOptions? options = null)
    {
        using var document = PdfDocument.Open(pdf.Build());
        return new SkiaRenderer().RenderPage(document.GetPage(1), options ?? new RenderOptions { Dpi = 72 });
    }

    private static int LastInkedColumn(SKBitmap page)
    {
        for (var x = page.Width - 1; x >= 0; x--)
            for (var y = 0; y < page.Height; y++)
                if (page.GetPixel(x, y).Red < 128)
                    return x;
        return -1;
    }

    private static byte[] LiberationSans()
    {
        using var resource = typeof(Excise.Core.Fonts.AdobeGlyphList).Assembly.GetManifestResourceStream("StandardFonts/LiberationSans-Regular.ttf")!;
        using var program = new MemoryStream();
        resource.CopyTo(program);
        return program.ToArray();
    }
}
