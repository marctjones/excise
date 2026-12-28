using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Rendering.Fonts;
using Xunit;

namespace Excise.Rendering.Tests.Fonts;

/// <summary>
/// #2241: what a non-embedded simple font asks of its substitute, from its name, its font
/// descriptor and its /Widths (<see cref="SubstituteFontTraits"/>), and how a substitute glyph
/// is fitted to its width. The fonts are named with an invented family no system has.
/// </summary>
[Trait("Kind", "Unit")]
public sealed class SubstituteFontTraitsTests
{
    [Fact]
    public void StemV_FromPdfium_DecidesWeight_WhenNothingElseDoes()
    {
        // PDFium's weight: StemV 181 → 181 × 4 + 140 = 864 ≥ 700, bold; StemV 92 → 460, regular.
        SubstituteFontFixture.Traits("Zqxwvut", 32, "/StemV 181").Bold.Should().BeTrue();
        SubstituteFontFixture.Traits("Zqxwvut", 32, "/StemV 92").Bold.Should().BeFalse();
        SubstituteFontFixture.Traits("Zqxwvut", 32, "/StemV 140").Bold.Should().BeTrue("140 × 4 + 140 = 700");
        SubstituteFontFixture.Traits("Zqxwvut", 32, "/StemV 139").Bold.Should().BeFalse("139 × 5 = 695");
        SubstituteFontFixture.Traits("Zqxwvut", 32, "/StemV 181 /FontWeight 400").Bold.Should().BeFalse("/FontWeight wins over StemV");
    }

    [Fact]
    public void DescriptorFlags_SelectTheSubstituteClass()
    {
        SubstituteFontFixture.Traits("Zqxwvut,Bold", 32, "").Bold.Should().BeTrue("the ,Bold style suffix (§9.6.3)");
        SubstituteFontFixture.Traits("Zqxwvut", 32 | (1 << 18), "").Bold.Should().BeTrue("ForceBold, flag bit 19");
        SubstituteFontFixture.Traits("Zqxwvut", 32, "/FontWeight 700").Bold.Should().BeTrue("700 \"shall indicate bold\" (§9.8.1)");
        SubstituteFontFixture.Traits("Zqxwvut", 32 | 2, "").Serif.Should().BeTrue();
        SubstituteFontFixture.Traits("Zqxwvut", 32 | 1, "").FixedPitch.Should().BeTrue();
        SubstituteFontFixture.Traits("Zqxwvut", 32 | 64, "").Italic.Should().BeTrue();
        SubstituteFontFixture.Traits("Zqxwvut", 32, "/ItalicAngle -12").Italic.Should().BeTrue();
        SubstituteFontFixture.Traits("Zqxwvut", 4, "").Symbolic.Should().BeTrue();
        SubstituteFontFixture.Traits("Zqxwvut", 32, "/FontStretch /Condensed").Condensed.Should().BeTrue();
        SubstituteFontFixture.Traits("Zqxwvut", 32, "").Should().Be(new SubstituteFontTraits(false, false, false, false, false, false),
            "Verdana's /Widths are wider than Helvetica's, not condensed");
    }

    [Fact]
    public void Widths_RecogniseAFixedPitchFont_NotAWidthClass()
    {
        // Every letter one width is a monospaced font, flag or not (Lucida Console without
        // FixedPitch): it takes the Courier class.
        SubstituteFontFixture.Traits("Zqxwvut", 32, "", SubstituteFontFixture.MonospacedWidths(602)).FixedPitch.Should().BeTrue();
        // Narrow widths are not a width class: each glyph is fitted to its width, and the face
        // keeps its class. Calibri averages narrower than Helvetica in bold, not in regular.
        var narrow = SubstituteFontFixture.Traits("Zqxwvut", 32, "", SubstituteFontFixture.ScaledHelveticaWidths(0.82));
        narrow.Condensed.Should().BeFalse();
        narrow.FixedPitch.Should().BeFalse();
        // /FontStretch names the class, for a sans font only.
        SubstituteFontFixture.Traits("Zqxwvut", 32 | 2, "/FontStretch /Condensed").Condensed.Should().BeFalse();
        SubstituteFontFixture.Traits("Zqxwvut", 32 | 1, "/FontStretch /Condensed").Condensed.Should().BeFalse();
    }

    [Theory]
    [InlineData(32, "Helvetica")]
    [InlineData(32 | 2, "Times")]
    [InlineData(32 | 1, "Courier")]
    public void UnknownTextFamily_ResolvesToTheStandardFaceOfItsClass_OnAnyPlatform(int flags, string familyName)
    {
        var family = Enum.Parse<BundledStandardFonts.Family>(familyName);
        SubstituteTypefaces.GetTypeface("Zqxwvut", traits: SubstituteFontFixture.Traits("Zqxwvut", flags, "")).FamilyName.Should()
            .Match(name => BundledStandardFonts.IsAcceptedSystemMatch(family, name));
    }

    [Theory]
    [InlineData(500f, 400f, 380f, true, 1.25f)]   // a wide PDF width stretches a text glyph
    [InlineData(300f, 400f, 380f, true, 0.75f)]   // and a narrow one narrows it, by advance
    [InlineData(500f, 400f, 380f, false, 1f)]     // a symbol glyph is never stretched (#1502)
    [InlineData(300f, 400f, 380f, false, 300f / 380f)] // and narrows by the smaller of ink and advance
    [InlineData(0f, 400f, 380f, true, 1f)]
    [InlineData(500f, 0f, 0f, true, 1f)]
    public void SubstituteGlyphScale_FitsTextGlyphsToTheirWidth(
        float pdfWidth, float advance, float ink, bool fit, float expected)
        => RenderContext.SubstituteGlyphScale(pdfWidth, advance, ink, fit).Should().BeApproximately(expected, 1e-5f);
}

/// <summary>One-line PDFs with a non-embedded TrueType font carrying Verdana's /Widths.</summary>
internal static class SubstituteFontFixture
{
    // Verdana's /Widths for codes 32..126, from govdocs1/000270.pdf object 6.
    internal static readonly int[] VerdanaWidths =
    [
        352, 394, 459, 818, 636, 1076, 727, 269, 454, 454, 636, 818, 364, 454, 364, 454, 636, 636, 636, 636,
        636, 636, 636, 636, 636, 636, 454, 454, 818, 818, 818, 545, 1000, 684, 686, 698, 771, 632, 575, 775,
        751, 421, 455, 693, 557, 843, 748, 787, 603, 787, 695, 684, 616, 732, 684, 989, 685, 615, 685, 454,
        454, 454, 818, 636, 636, 601, 623, 521, 623, 596, 352, 623, 633, 274, 344, 592, 274, 973, 633, 607,
        623, 623, 427, 521, 394, 633, 592, 818, 592, 592, 525, 635, 454, 635, 818,
    ];

    internal static int[] ScaledHelveticaWidths(double scale)
    {
        // Helvetica's AFM widths for codes 32..126 (ASCII, the same names under WinAnsi), scaled.
        using var doc = PdfDocument.Open(OneLinePdf("Zqxwvut", 32, "", "x"));
        var font = (PdfDictionary)doc.Resolve(((PdfDictionary)doc.GetPage(1).Resources!["Font"])["F1"]);
        var encoding = Excise.Core.Fonts.SimpleFontEncoding.Build(doc.Resolve, font)!;
        var widths = new int[95];
        for (var code = 32; code <= 126; code++)
        {
            var name = encoding.GlyphName(code);
            widths[code - 32] = name != null && Excise.Core.Fonts.StandardFontAfm.Latin.TryGetValue(name, out var afm)
                ? (int)Math.Round(afm[4] * scale)
                : 500;
        }
        return widths;
    }

    internal static int[] MonospacedWidths(int width) => Enumerable.Repeat(width, 95).ToArray();

    internal static SubstituteFontTraits Traits(string baseFont, int flags, string extra, int[]? widths = null)
    {
        widths ??= VerdanaWidths;
        using var doc = PdfDocument.Open(OneLinePdf(baseFont, flags, extra, "x", widths));
        var font = (PdfDictionary)doc.Resolve(((PdfDictionary)doc.GetPage(1).Resources!["Font"])["F1"]);
        var encoding = Excise.Core.Fonts.SimpleFontEncoding.Build(doc.Resolve, font)!;
        var names = Enumerable.Range(0, 256).Select(encoding.GlyphName).ToArray();
        return SubstituteFontTraits.From(baseFont, font, doc.Resolve, widths.Select(w => (float)w).ToArray(), 32, names);
    }

    internal static string Descriptor(string baseFont, int flags, string extra)
        => $"<< /Type /FontDescriptor /FontName /{baseFont} /Flags {flags} /FontBBox [-250 -210 1800 1005] "
           + $"/ItalicAngle 0 /Ascent 1005 /Descent -210 /CapHeight 727 /StemV 92 {extra} >>";
    internal static byte[] OneLinePdf(string baseFont, int flags, string extra, string text, int[]? widths = null)
    {
        var content = $"BT /F1 24 Tf 10 30 Td ({text}) Tj ET";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 520 80] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            $"<< /Type /Font /Subtype /TrueType /BaseFont /{baseFont} /FirstChar 32 /LastChar 126 "
                + $"/Widths [{string.Join(' ', widths ?? VerdanaWidths)}] /Encoding /WinAnsiEncoding /FontDescriptor 6 0 R >>",
            Descriptor(baseFont, flags, extra),
        };
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
