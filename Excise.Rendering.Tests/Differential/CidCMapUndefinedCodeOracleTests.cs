using System;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential;

/// <summary>
/// #2181: code→CID for an embedded, non-identity /Encoding CMap, checked
/// against independent tools. The font is a non-embedded Adobe-Japan1
/// CIDFont with no /ToUnicode, so every reader derives text from the CID
/// (Japan1 CID 34..59 = 'A'..'Z'), and a wrong CID shows up as wrong text.
///
/// Each oracle is used where it follows ISO 32000-2 §9.7.6.2–9.7.6.3, as probed
/// on this fixture:
/// - pdftotext and Ghostscript give CID 0 to a 1-byte code whose only mapping
///   is the 2-byte code of equal value. mutool (1.28) keys mappings by value,
///   reads 'H' there, and is not used for that case.
/// - All three give CID 0 to a code with no mapping.
/// - Only Ghostscript applies notdefrange; mutool and pdftotext ignore it.
/// - All three skip ONE byte for a first byte no codespace range claims.
/// </summary>
[Trait("Kind", "Oracle")]
public class CidCMapUndefinedCodeOracleTests
{
    private const int Dpi = 150;

    // 1-byte codes 00..80 and 2-byte codes [81..FE][40..FE], non-overlapping.
    // A..Z are mapped as 1-byte <41>..<5A> and as 2-byte <8141>..<815A>.
    // <0029> is a 2-byte mapping to CID 41 ('H'), outside the 2-byte
    // codespace: a 1-byte <29> must not reach it.
    private const string EncodingCMapTemplate = """
        /CIDInit /ProcSet findresource begin
        12 dict begin
        begincmap
        /CIDSystemInfo << /Registry (Adobe) /Ordering (Japan1) /Supplement 0 >> def
        /CMapName /Test-2181 def
        /CMapType 1 def
        2 begincodespacerange
        <00> <80>
        <8140> <FEFE>
        endcodespacerange
        2 begincidrange
        <41> <5A> 34
        <8141> <815A> 34
        endcidrange
        1 begincidchar
        <0029> 41
        endcidchar
        1 beginnotdefrange
        <00> <1F> NOTDEF
        endnotdefrange
        endcmap
        CMapName currentdict /CMap defineresource pop
        end
        end
        """;

    private const string Keep = "4B454550";   // K E E P, 1-byte codes
    private const string Done = "444F4E45";   // D O N E

    // The glyph after KEEP sits at x = 72 + 4 × 0.6 × 24 = 129.6 (W 600 for
    // CIDs 34..59). The box stays inside it, clear of P and of the next glyph.
    private static readonly PdfRectangle FifthGlyphBox = new(131, 701, 142, 716);

    [Fact]
    public void WrongLengthAndUnmappedCodes_AreCidZero_LikePdftotext()
    {
        OracleTools.Require(PdftotextTextExtractor.IsAvailable, "pdftotext not installed");

        // <29>: only the 2-byte <0029> is mapped (gap 1). <60>: no mapping at all (gap 3).
        var path = WriteFixture($"BT /F0 24 Tf 72 700 Td <{Keep}2960{Done}> Tj ET", notdefCid: 1);
        try
        {
            using (var doc = PdfDocument.Open(path))
                Squash(doc.GetPage(1).Text).Should().Be("KEEP\uFFFD\uFFFDDONE",
                    "neither code has a character or notdef mapping, so both are CID 0 (§9.7.6.3), which has no " +
                    "Unicode: excise keeps a U+FFFD letter for each, so the glyph keeps its bounds");

            Squash(PdftotextTextExtractor.ExtractPage(path, 1)).Should().Be("KEEPDONE",
                "control: Poppler gives both codes CID 0");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void UnmappedCode_IsCidZero_LikeMutool()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var path = WriteFixture($"BT /F0 24 Tf 72 700 Td <{Keep}60{Done}> Tj ET", notdefCid: 1);
        try
        {
            using (var doc = PdfDocument.Open(path))
                Squash(doc.GetPage(1).Text).Replace("\uFFFD", "").Should().Be("KEEPDONE");

            Squash(MutoolTextExtractor.ExtractPage(path, 1)).Should().Be("KEEPDONE",
                "control: MuPDF gives an unmapped code CID 0, not the CID of the code's own value (96)");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MixedOneAndTwoByteCodes_ReadLikeMutoolAndPdftotext()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        OracleTools.Require(PdftotextTextExtractor.IsAvailable, "pdftotext not installed");

        // SECRET with S, C and E as 2-byte codes, E, R and T as 1-byte codes.
        var path = WriteFixture($"BT /F0 24 Tf 72 700 Td <815345814352814554> Tj ET", notdefCid: 1);
        try
        {
            using (var doc = PdfDocument.Open(path))
                Squash(doc.GetPage(1).Text).Should().Be("SECRET");
            Squash(MutoolTextExtractor.ExtractPage(path, 1)).Should().Be("SECRET", "control: MuPDF");
            Squash(PdftotextTextExtractor.ExtractPage(path, 1)).Should().Be("SECRET", "control: Poppler");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void UnclaimedLeadByte_SkipsOneByte_LikeMutoolAndPdftotext()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        OracleTools.Require(PdftotextTextExtractor.IsAvailable, "pdftotext not installed");

        // 0xFF is no codespace range's first byte. §9.7.6.3 (a) would consume
        // 2 bytes (the shortest code length), swallowing <81> and hiding the
        // A and B; mutool, pdftotext and Ghostscript skip one byte and read
        // "AB". excise reads what the viewers show (see CidCMap.InvalidCodeLength).
        var path = WriteFixture($"BT /F0 24 Tf 72 700 Td <FF81418142> Tj ET", notdefCid: 1);
        try
        {
            using (var doc = PdfDocument.Open(path))
                Squash(doc.GetPage(1).Text).Replace("\uFFFD", "").Should().Be("AB");
            Squash(MutoolTextExtractor.ExtractPage(path, 1)).Should().Be("AB", "control: MuPDF");
            Squash(PdftotextTextExtractor.ExtractPage(path, 1)).Should().Be("AB", "control: Poppler");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void NotdefRangeCode_ReadsAndDrawsTheNotdefCid_LikeGhostscript()
    {
        OracleTools.Require(GhostscriptReferenceRenderer.IsAvailable, "Ghostscript not installed");

        // <05> falls in `<00> <1F> 57`: CID 57, 'X' (gap 2). The twins put, in
        // the same place, the wrong-length <29> (gap 1), the unmapped <60>
        // (gap 3) and the 2-byte H <8148> (control).
        var notdef = WriteFixture($"BT /F0 24 Tf 72 700 Td <{Keep}05{Done}> Tj ET", notdefCid: 57, embedLetters: true);
        var wrongLength = WriteFixture($"BT /F0 24 Tf 72 700 Td <{Keep}29{Done}> Tj ET", notdefCid: 57, embedLetters: true);
        var unmapped = WriteFixture($"BT /F0 24 Tf 72 700 Td <{Keep}60{Done}> Tj ET", notdefCid: 57, embedLetters: true);
        var letterH = WriteFixture($"BT /F0 24 Tf 72 700 Td <{Keep}8148{Done}> Tj ET", notdefCid: 57, embedLetters: true);
        try
        {
            using (var doc = PdfDocument.Open(notdef))
                Squash(doc.GetPage(1).Text).Should().Be("KEEPXDONE", "the notdef mapping gives CID 57 ('X')");

            using var gsNotdef = GhostscriptReferenceRenderer.RenderPage(notdef, 1, Dpi);
            using var gsWrongLength = GhostscriptReferenceRenderer.RenderPage(wrongLength, 1, Dpi);
            gsNotdef.Should().NotBeNull();
            gsWrongLength.Should().NotBeNull();
            InkFractionIn(gsNotdef!, FifthGlyphBox).Should().BeGreaterThan(0.02,
                "control: Ghostscript draws the notdef CID's 'X'");
            InkFractionIn(gsWrongLength!, FifthGlyphBox).Should().BeLessThan(0.001,
                "control: Ghostscript draws nothing for the 1-byte <29> (CID 0), not the 2-byte <0029>'s 'H'");

            using var exciseNotdef = RenderWithExcise(notdef);
            InkFractionIn(exciseNotdef, FifthGlyphBox).Should().BeGreaterThan(0.02,
                "excise draws the notdef CID, as Ghostscript does");

            // What CID 0 looks like is the font's business (§9.7.6.3: "the glyph
            // for CID 0"). So the check is that <29> draws what the unmapped <60>
            // draws, and not the 'H' of the 2-byte <0029>.
            using var exciseWrongLength = RenderWithExcise(wrongLength);
            using var exciseUnmapped = RenderWithExcise(unmapped);
            using var exciseH = RenderWithExcise(letterH);
            InkDifferenceIn(exciseH, exciseUnmapped, FifthGlyphBox).Should().BeGreaterThan(0.05,
                "control: excise's 'H' and its CID 0 glyph differ in the box");
            InkDifferenceIn(exciseWrongLength, exciseUnmapped, FifthGlyphBox).Should().BeLessThan(0.001,
                "excise draws the 1-byte <29> as CID 0, as Ghostscript does, not as the 2-byte <0029>'s 'H'");
        }
        finally
        {
            File.Delete(notdef);
            File.Delete(wrongLength);
            File.Delete(unmapped);
            File.Delete(letterH);
        }
    }

    [Fact]
    public void RedactText_SecretSpelledThroughANotdefMapping_IsRemoved()
    {
        OracleTools.Require(PdftotextTextExtractor.IsAvailable, "pdftotext not installed");
        OracleTools.Require(GhostscriptReferenceRenderer.IsAvailable, "Ghostscript not installed");

        // SECRET = 2-byte S, notdef <05> (CID 38, 'E'), 2-byte C, 1-byte R,
        // 2-byte E, 1-byte T. Read with the raw code as CID, the <05> is not
        // an E, "SECRET" is found nowhere and RedactText removes nothing.
        // The secret sits at x = 192 .. 278.4 (6 glyphs × 14.4).
        var secretBox = new PdfRectangle(193, 701, 277, 716);
        var path = WriteFixture(
            $"BT /F0 24 Tf 72 700 Td <{Keep}> Tj 120 0 Td <815305814352814554> Tj 180 0 Td <{Done}> Tj ET",
            notdefCid: 38, embedLetters: true);
        var redacted = Path.Combine(Path.GetTempPath(), $"excise-2181-redacted-{Guid.NewGuid():N}.pdf");
        try
        {
            using var gsBefore = GhostscriptReferenceRenderer.RenderPage(path, 1, Dpi);
            gsBefore.Should().NotBeNull();
            InkFractionIn(gsBefore!, secretBox).Should().BeGreaterThan(0.02, "control: Ghostscript draws the secret");
            Squash(PdftotextTextExtractor.ExtractPage(path, 1)).Should().Contain("SCRET",
                "control: Poppler reads the secret's mapped letters (it ignores the notdef E)");

            using (var doc = PdfDocument.Open(path))
            {
                Squash(doc.GetPage(1).Text).Should().Be("KEEPSECRETDONE");
                doc.RedactText("SECRET", RedactionOptions.Default with { DrawBox = false })
                    .VerifiedRemovals.Should().Be(1);
                doc.Save(redacted);
            }

            var saved = File.ReadAllBytes(redacted);
            SavedPdfLeakScanner.FindTerm(saved, "SECRET").Should().BeEmpty();

            var popplerAfter = Squash(PdftotextTextExtractor.ExtractPage(redacted, 1));
            popplerAfter.Should().NotContain("SCRET", "Poppler must read none of the secret's letters");
            popplerAfter.Should().Contain("KEEP").And.Contain("DONE");

            using var gsAfter = GhostscriptReferenceRenderer.RenderPage(redacted, 1, Dpi);
            gsAfter.Should().NotBeNull();
            InkFractionIn(gsAfter!, secretBox).Should().BeLessThan(0.001,
                "Ghostscript must draw nothing where the secret was, the notdef-mapped E included");
        }
        finally
        {
            File.Delete(path);
            File.Delete(redacted);
        }
    }

    // ── #2260: an /Encoding stream that declares nothing ─────────────────────

    private const string JunkEncoding = "%% not a cmap <<<<[[[ (((";

    [Fact]
    public void JunkEncodingStream_RendersWhatExtractionReads()
    {
        // The walker reads an /Encoding stream that declares nothing as 2-byte
        // identity codes; the renderer must draw the same CIDs (34, 35 = A, B),
        // not the CID 0 an empty CMap gives every code (#2181). The reference
        // tools read and draw nothing for such a font, so the comparison is
        // with the /Identity-H twin.
        var junk = WriteFixture("BT /F0 24 Tf 72 700 Td <00220023> Tj ET", notdefCid: 1, encodingCMap: JunkEncoding);
        var identity = WriteFixture("BT /F0 24 Tf 72 700 Td <00220023> Tj ET", notdefCid: 1, identityH: true);
        try
        {
            using (var doc = PdfDocument.Open(junk))
                Squash(doc.GetPage(1).Text).Should().Be("AB");

            var textBox = new PdfRectangle(72, 698, 101, 718);
            using var junkRender = RenderWithExcise(junk);
            using var identityRender = RenderWithExcise(identity);
            InkFractionIn(identityRender, textBox).Should().BeGreaterThan(0.02, "control: the twin draws A and B");
            InkDifferenceIn(junkRender, identityRender, textBox).Should().BeLessThan(0.001,
                "the renderer draws the identity CIDs extraction reads");
        }
        finally
        {
            File.Delete(junk);
            File.Delete(identity);
        }
    }

    [Fact]
    public void JunkEncodingStream_SegmentsTwoByteCodes_LikePdftotext()
    {
        OracleTools.Require(PdftotextTextExtractor.IsAvailable, "pdftotext not installed");

        // With a code-keyed /ToUnicode, Poppler reads the string as 2-byte
        // codes, as the walker does: <0041> <0042> → "AB", not four 1-byte codes.
        const string toUnicode =
            "/CIDInit /ProcSet findresource begin 12 dict begin begincmap\n" +
            "1 begincodespacerange <0000> <FFFF> endcodespacerange\n" +
            "2 beginbfchar <0041> <0041> <0042> <0042> endbfchar\n" +
            "endcmap end end\n";
        var path = WriteFixture("BT /F0 24 Tf 72 700 Td <00410042> Tj ET", notdefCid: 1,
            encodingCMap: JunkEncoding, toUnicode: toUnicode);
        try
        {
            using (var doc = PdfDocument.Open(path))
                Squash(doc.GetPage(1).Text).Should().Be("AB");
            Squash(PdftotextTextExtractor.ExtractPage(path, 1)).Should().Be("AB", "control: Poppler");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string Squash(string? text) =>
        string.Concat((text ?? "").Where(c => !char.IsWhiteSpace(c)));

    private static SKBitmap RenderWithExcise(string path)
    {
        using var doc = PdfDocument.Open(path);
        return new SkiaRenderer().RenderPage(
            doc.GetPage(1), new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
    }

    private static double InkFractionIn(SKBitmap bmp, PdfRectangle box) =>
        InkCompare(bmp, null, box);

    /// <summary>The fraction of the box's pixels that are ink in one bitmap and not the other.</summary>
    private static double InkDifferenceIn(SKBitmap a, SKBitmap b, PdfRectangle box) =>
        InkCompare(a, b, box);

    private static double InkCompare(SKBitmap bmp, SKBitmap? other, PdfRectangle box)
    {
        const double scale = Dpi / 72.0;
        const double pageHeight = 792;
        int x0 = Math.Max(0, (int)(box.Left * scale));
        int x1 = Math.Min(bmp.Width - 1, (int)(box.Right * scale));
        int y0 = Math.Max(0, (int)((pageHeight - box.Top) * scale));
        int y1 = Math.Min(bmp.Height - 1, (int)((pageHeight - box.Bottom) * scale));
        if (x1 <= x0 || y1 <= y0) return 0;

        int ink = 0, total = 0;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                total++;
                var isInk = IsInk(bmp.GetPixel(x, y));
                if (other == null ? isInk : isInk != IsInk(other.GetPixel(x, y))) ink++;
            }
        return total == 0 ? 0 : (double)ink / total;
    }

    private static bool IsInk(SKColor p) => p.Red < 200 || p.Green < 200 || p.Blue < 200;

    /// <summary>
    /// A Type0 font over a non-embedded Adobe-Japan1 CIDFontType0 (Ryumin-Light),
    /// /Encoding = the embedded CMap above with its notdefrange mapped to
    /// <paramref name="notdefCid"/>, and no /ToUnicode. /W gives CIDs 34..59
    /// width 600; everything else, CID 0 included, takes /DW 1000.
    /// <paramref name="embedLetters"/> puts a font with the letters of CIDs 34..59 in the file, and nothing for
    /// the other CIDs, for the tests that look at what Ghostscript draws: on a system without a Japanese
    /// font it draws a font that isn't in the file as nothing at all.
    /// </summary>
    private static string WriteFixture(
        string content, int notdefCid, string? encodingCMap = null, bool identityH = false, string? toUnicode = null,
        bool embedLetters = false)
    {
        var cmap = encodingCMap ?? EncodingCMapTemplate.Replace("NOTDEF", notdefCid.ToString());
        var encoding = identityH ? "/Identity-H" : "6 0 R";
        var toUnicodeEntry = toUnicode != null ? "/ToUnicode 7 0 R" : "";
        var descriptor =
            "<</Type/FontDescriptor/FontName/Ryumin-Light/Flags 6/FontBBox[-170 -331 1024 903]" +
            $"/ItalicAngle 0/Ascent 723/Descent -241/CapHeight 709/StemV 69{(embedLetters ? "/FontFile2 7 0 R" : "")}>>";
        var descendant = embedLetters ? "/Subtype/CIDFontType2/CIDToGIDMap 8 0 R" : "/Subtype/CIDFontType0";
        string[] objects =
        [
            "<</Type/Catalog/Pages 2 0 R>>",
            "<</Type/Pages/Count 1/Kids[3 0 R]>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/Resources<</Font<</F0 4 0 R>>>>/Contents 5 0 R>>",
            $"<</Type/Font/Subtype/Type0/BaseFont/Ryumin-Light/Encoding {encoding}{toUnicodeEntry}" +
            $"/DescendantFonts[<</Type/Font{descendant}/BaseFont/Ryumin-Light" +
            "/CIDSystemInfo<</Registry(Adobe)/Ordering(Japan1)/Supplement 2>>" +
            $"/DW 1000/W[34 59 600]/FontDescriptor {descriptor}>>]>>",
            $"<</Length {content.Length}>>\nstream\n{content}\nendstream",
            $"<</Type/CMap/CMapName/Test-2181/CIDSystemInfo<</Registry(Adobe)/Ordering(Japan1)/Supplement 0>>" +
            $"/Length {cmap.Length}>>\nstream\n{cmap}\nendstream",
            .. (embedLetters ? new[] { Hex(LettersFont()), Hex(GlyphsOfTheLetters()) } : []),
            .. (toUnicode != null ? new[] { $"<</Length {toUnicode.Length}>>\nstream\n{toUnicode}\nendstream" } : []),
        ];

        var path = Path.Combine(Path.GetTempPath(), $"excise-2181-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, RawPdf.FromObjects(objects));
        return path;
    }

    private static string Hex(byte[] data) =>
        RawPdf.Stream(Convert.ToHexString(data) + ">", $"/Filter /ASCIIHexDecode /Length1 {data.Length}");

    private static byte[] LettersFont()
    {
        using var font = typeof(Excise.Core.Fonts.AdobeGlyphList).Assembly
            .GetManifestResourceStream("StandardFonts/LiberationSans-Regular.ttf")!;
        using var bytes = new MemoryStream();
        font.CopyTo(bytes);
        return bytes.ToArray();
    }

    /// <summary>CIDs 34..59 are A..Z, glyphs 36..61 of Liberation Sans. Every other CID is its space, glyph 3.</summary>
    private static byte[] GlyphsOfTheLetters()
    {
        var map = new byte[2 * 256];
        for (var cid = 0; cid < 256; cid++)
            map[2 * cid + 1] = (byte)(cid is >= 34 and <= 59 ? cid + 2 : 3);
        return map;
    }
}
