using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Fonts;
using Excise.TestSupport;
using Excise.TestSupport.Content;
using Xunit;

namespace Excise.Content.Tests;

/// <summary>
/// A non-embedded simple font that is not one of the standard 14 and has no
/// <c>/Widths</c> is priced by the face a reader substitutes for it
/// (<see cref="SubstituteStandardFace"/>), not a flat 600. Each fixture omits
/// /Widths; the expected advances are the substitute's AFM widths, and the
/// oracle test checks the same fixtures against mutool's glyph positions.
/// </summary>
public class SubstituteFaceWidthTests
{
    private const string Text = "Hello wide";

    private static string Font(string baseFont, bool withDescriptor, string subtype = "TrueType")
        => $"5 0 obj\n<< /Type /Font /Subtype /{subtype} /BaseFont /{baseFont} /Encoding /WinAnsiEncoding"
           + (withDescriptor ? " /FontDescriptor 6 0 R" : "") + " >>\nendobj\n";

    private static string Descriptor(string fontName, int flags, string extra = "")
        => $"6 0 obj\n<< /Type /FontDescriptor /FontName /{fontName} /Flags {flags} /FontBBox [0 0 1000 1000] "
           + $"/ItalicAngle 0 /Ascent 800 /Descent -200 /CapHeight 700 /StemV 80 {extra} >>\nendobj\n";

    public static TheoryData<string, string, string, string> Cases => new()
    {
        // name, font object, descriptor object, the standard-14 face whose AFM prices it
        { "no descriptor", Font("Tahoma", false), "", "Times-Roman" },
        { "no descriptor, bold name", Font("Tahoma,Bold", false), "", "Times-Roman" },
        { "Type1, no descriptor", Font("Monaco", false, "Type1"), "", "Times-Roman" },
        { "FixedPitch flag", Font("Monaco", true), Descriptor("Monaco", 33), "Courier" },
        { "sans (no Serif flag)", Font("Tahoma", true), Descriptor("Tahoma", 32), "Helvetica" },
        { "Serif flag", Font("Georgia", true), Descriptor("Georgia", 34), "Times-Roman" },
        { "Serif flag, FontWeight 700 is not bold", Font("Georgia", true), Descriptor("Georgia", 34, "/FontWeight 700"), "Times-Roman" },
        { "bold name", Font("Tahoma,Bold", true), Descriptor("Tahoma,Bold", 32), "Helvetica-Bold" },
        { "ForceBold flag", Font("Georgia", true), Descriptor("Georgia", 34 | (1 << 18)), "Times-Bold" },
        { "Italic flag", Font("Georgia", true), Descriptor("Georgia", 34 | (1 << 6)), "Times-Italic" },
        { "subset prefix, bold italic name", Font("ABCDEF+Verdana-BoldItalic", true), Descriptor("ABCDEF+Verdana-BoldItalic", 32), "Helvetica-BoldOblique" },
        // #2417: /MissingWidth is for codes a /Widths array leaves out; with no /Widths at all,
        // mutool, pdftotext and Ghostscript advance by the face and ignore it.
        { "MissingWidth, no Widths", Font("Tahoma", true), Descriptor("Tahoma", 32, "/MissingWidth 500"), "Helvetica" },
        { "standard 14, MissingWidth, no Widths", Font("Helvetica", true, "Type1"), Descriptor("Helvetica", 32, "/MissingWidth 500"), "Helvetica" },
    };

    private static byte[] Pdf(string font, string descriptor)
        => ContentStreamFixture.Build($"BT /F1 20 Tf 1 0 0 1 72 700 Tm ({Text}) Tj ET", fontObject: font, extraObjects: descriptor);

    private static double AfmWidth(string face, char c)
    {
        StandardFontMetrics.TryGetWidthByGlyphName(face, WinAnsiEncoding.Names[c], out var width).Should().BeTrue();
        return width;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void EveryGlyph_AdvancesByTheSubstituteFacesAfmWidth(string name, string font, string descriptor, string face)
    {
        var letters = ContentStreamFixture.ExtractLetters(PdfDocument.Open(Pdf(font, descriptor)).GetPage(1));

        letters.Should().HaveCount(Text.Length, name);
        for (var i = 0; i < Text.Length; i++)
            letters[i].Width.Should().BeApproximately(AfmWidth(face, Text[i]) * 20 / 1000, 1e-6, $"{name}: '{Text[i]}'");
    }

    [Fact]
    public void Substitutes_AreDistinguishable_SoTheCasesProveTheChoice()
    {
        // "Hello wide" at 1000 units: Times-Roman, Helvetica, Courier and the bold
        // faces each give a different total, so a wrong face fails the theory.
        double Total(string face) => Text.Sum(c => AfmWidth(face, c));
        new[] { "Times-Roman", "Times-Bold", "Times-Italic", "Helvetica", "Helvetica-Bold", "Courier" }
            .Select(Total).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void MissingWidth_PricesOnlyAFontWithNoNameToPriceItBy()
    {
        // #2417: with no /Widths and no name, nothing else prices the glyph; else 600.
        SimpleFontWidths.WithoutWidthsArray(null, 500, null, 'H').Should().Be(500);
        SimpleFontWidths.WithoutWidthsArray(null, 0, null, 'H').Should().Be(600);
        SimpleFontWidths.WithoutWidthsArray("Helvetica", 500, null, 'H').Should().Be(AfmWidth("Helvetica", 'H'));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void WordEdges_MatchMutool(string name, string font, string descriptor, string face)
    {
        OracleTools.Require(MutoolStextOracle.IsAvailable, "mutool not installed");
        _ = face;
        var pdf = Pdf(font, descriptor);
        var letters = ContentStreamFixture.ExtractLetters(PdfDocument.Open(pdf).GetPage(1));
        var words = MutoolStextOracle.Words(pdf, 1, 792);

        words.Select(w => w.Text).Should().Equal(["Hello", "wide"], name);
        // "Hello" ends at letter 4's right edge, "wide" at the last letter's.
        (letters[4].StartX + letters[4].Width).Should().BeApproximately(words[0].Right, 0.05, $"{name}: end of Hello");
        letters[6].StartX.Should().BeApproximately(words[1].Left, 0.05, $"{name}: start of wide");
        (letters[^1].StartX + letters[^1].Width).Should().BeApproximately(words[1].Right, 0.05, $"{name}: end of wide");
    }

    [Theory]
    [InlineData("issue18099_reduced.pdf", "Hello world!")]
    [InlineData("issue2391-2.pdf", "test non-existant base font")]
    public void PdfjsCorpus_NonEmbeddedFontWithoutWidths_MatchesMutool(string file, string text)
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "pdfjs", file);
        Assert.SkipWhen(path == null, $"No pdf.js {file} at test-pdfs/pdfjs (scripts/download-pdfjs-corpus.sh).");
        OracleTools.Require(MutoolStextOracle.IsAvailable, "mutool not installed");

        var bytes = File.ReadAllBytes(path!);
        var page = PdfDocument.Open(bytes).GetPage(1);
        var letters = ContentStreamFixture.ExtractLetters(page);
        string.Concat(letters.Select(l => l.Value)).Should().Be(text);

        var words = MutoolStextOracle.Words(bytes, 1, page.Height);
        var last = words[^1];
        var end = letters[^1].StartX + letters[^1].Width;
        end.Should().BeApproximately(last.Right, 0.05, "the line ends where mutool ends it");
    }
}
