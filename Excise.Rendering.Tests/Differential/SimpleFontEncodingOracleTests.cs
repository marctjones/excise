using System;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Tests.Content;
using Excise.Core.Text;
using Excise.Core.Redaction;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential;

/// <summary>
/// A simple font's effective encoding (ISO 32000-2 §9.6.5, Table 112, Annex D)
/// decides the glyph drawn, the text read and therefore what redaction can
/// find (#2212-#2215). Every page here is judged against MuPDF (and Poppler
/// for text), never against excise's own reading.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class SimpleFontEncodingOracleTests
{
    private const int Dpi = 100;

    private readonly ITestOutputHelper _out;

    public SimpleFontEncodingOracleTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void NoEncoding_RedactingALigatureWord_LeavesNoTrace()
    {
        // #2213: in a non-embedded Times-Roman with no /Encoding, 0xAE is the fi
        // ligature (StandardEncoding). mutool reads "profile"; excise read
        // "pro®le" and redacted nothing.
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        OracleTools.Require(PdftotextTextExtractor.IsAvailable, "pdftotext not installed [requires: tool:pdftotext]");
        var input = Write(ContentStreamFixture.Build(
            "BT /F1 24 Tf 1 0 0 1 72 600 Tm (pro\\256le SECRET) Tj ET",
            fontObject: "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman >>\nendobj\n"));
        var output = Path.ChangeExtension(input, ".out.pdf");
        try
        {
            Plain(MutoolTextExtractor.ExtractPage(input, 1)!).Should().Contain("profile", "fixture sanity: MuPDF reads the ligature");

            using var doc = PdfDocument.Open(input);
            var report = doc.RedactText("profile", RedactionOptions.Default);
            var saved = doc.SaveToBytes();
            File.WriteAllBytes(output, saved);

            report.VerifiedRemovals.Should().Be(1, report.ToString());
            SavedPdfLeakScanner.FindTerm(saved, "profile").Should().BeEmpty();
            Plain(MutoolTextExtractor.ExtractPage(output, 1) ?? "").Should().NotContain("profile", "mutool must not read the redacted word");
            Plain(PdftotextTextExtractor.ExtractPage(output, 1) ?? "").Should().NotContain("profile", "pdftotext must not read the redacted word");
            Plain(MutoolTextExtractor.ExtractPage(output, 1) ?? "").Should().Contain("SECRET", "only the matched word goes");
        }
        finally
        {
            File.Delete(input);
            File.Delete(output);
        }
    }

    [Theory]
    // Thresholds sit between the fixed and the faulted render of the text
    // line: substitute faces differ from MuPDF's in shape, wrong glyphs differ
    // more. #2213: StandardEncoding glyphs, not WinAnsi's (fixed 1.6%,
    // WinAnsi 6.8%).
    [InlineData("<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman >>", "(A\\047B\\140C\\251D\\256E\\351F\\341G\\361H)", 0.03)]
    // #2214: Symbol's built-in encoding, not .notdef boxes (fixed 2.6% and
    // 0.8%). macOS's Symbol face also maps these bytes through its own Mac
    // cmap, so on macOS the extraction test is the one that sees the encoding.
    [InlineData("<< /Type /Font /Subtype /Type1 /BaseFont /Symbol >>", "(abgp\\243\\263\\305\\326)", 0.035)]
    [InlineData("<< /Type /Font /Subtype /TrueType /BaseFont /Symbol /Flags 4 /FirstChar 97 /LastChar 99 /Widths [631 549 549] >>", "(abc)", 0.015)]
    // #2215: WinAnsi's unused codes draw bullets (fixed 0.97%, gaps 1.43%).
    [InlineData("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>", "(A\\177B\\201C\\215D\\217E\\220F\\235G\\225H)", 0.012)]
    // Annex D.6: ZapfDingbats 0x48-0x7E were drawn one dingbat to the right
    // (fixed 0.58%, the old table 4.1%).
    [InlineData("<< /Type /Font /Subtype /Type1 /BaseFont /ZapfDingbats >>", "(HIlnp|~)", 0.02)]
    public void NonEmbeddedFont_DrawsTheGlyphsMuPdfDraws(string fontDict, string bytes, double maxDiffering)
    {
        _out.WriteLine(fontDict + " " + bytes);
        var report = CompareWithMutool(ContentStreamFixture.Build(
            $"BT /F1 36 Tf 1 0 0 1 72 600 Tm {bytes} Tj ET",
            fontObject: $"5 0 obj\n{fontDict}\nendobj\n"));
        report.DifferingPixelFraction.Should().BeLessThan(maxDiffering, "excise must draw the glyphs the encoding names");
    }

    [Fact]
    public void EmbeddedType1_WithANamedEncoding_DrawsByGlyphName()
    {
        // #2212: issue14462's DejaVuSansMono Type 1 program (built-in encoding
        // not in standard order) re-embedded with /Encoding /WinAnsiEncoding.
        // Drawn by Unicode through the program's charmap it read 'k□□" ZJq name';
        // mutool and Ghostscript draw "Fire DBS 0123".
        var source = TestRepoLayout.FindFile("test-pdfs", "pdfjs", "issue14462_reduced.pdf");
        Assert.SkipWhen(source == null, TestRepoLayout.AbsenceReason("pdf.js fixture", Path.Combine("test-pdfs", "pdfjs", "issue14462_reduced.pdf"))); // [requires: corpus:pdfjs]
        var (program, lengths) = Type1Program(source!);

        var widths = string.Join(' ', Enumerable.Repeat("602", 95));
        var pdf = ContentStreamFixture.Build(
            "BT /F1 36 Tf 1 0 0 1 72 600 Tm (Fire DBS 0123) Tj ET",
            fontObject: $"5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /MPDFAA+DejaVuSansMono /FirstChar 32 /LastChar 126 /Widths [{widths}] /FontDescriptor 6 0 R /Encoding /WinAnsiEncoding >>\nendobj\n",
            extraObjects:
                "6 0 obj\n<< /Type /FontDescriptor /FontName /MPDFAA+DejaVuSansMono /Ascent 928 /Descent -236 /CapHeight 928 /Flags 32 /FontBBox [-558 -375 718 1042] /ItalicAngle 0 /StemV 70 /FontFile 7 0 R >>\nendobj\n"
                + $"7 0 obj\n<< /Length {program.Length} {lengths} >>\nstream\n" + System.Text.Encoding.Latin1.GetString(program) + "\nendstream\nendobj\n");

        // Fixed 1.0%; drawn by Unicode through the program's charmap 6.1%.
        CompareWithMutool(pdf).DifferingPixelFraction.Should().BeLessThan(0.03,
            "a Type 1 code selects the CharStrings glyph its encoding names (§9.6.5.2)");
    }

    private DifferentialReport CompareWithMutool(byte[] pdf)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        var path = Write(pdf);
        try
        {
            using var doc = PdfDocument.Open(path);
            using var excise = new SkiaRenderer().RenderPage(
                doc.GetPage(1), new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
            using var mutool = MutoolReferenceRenderer.RenderPage(path, 1, Dpi);
            mutool.Should().NotBeNull();
            using var aligned = DifferentialMetrics.ResizeMatch(excise, mutool!.Width, mutool.Height);
            // The text line only (baseline at y = 600pt): a fraction of the
            // whole page would hide a few wrong glyphs.
            var band = SKRectI.Create(0, (int)((792 - 650) * Dpi / 72.0), mutool.Width, (int)(80 * Dpi / 72.0));
            using var ours = new SKBitmap();
            using var theirs = new SKBitmap();
            aligned.ExtractSubset(ours, band).Should().BeTrue();
            mutool.ExtractSubset(theirs, band).Should().BeTrue();
            var report = DifferentialMetrics.Compare(ours, theirs);
            _out.WriteLine($"differing {report.DifferingPixelFraction:P3}, MAE {report.MeanAbsoluteError:F2}");
            return report;
        }
        finally
        {
            File.Delete(path);
        }
    }

    // The /FontFile program of issue14462_reduced.pdf, decoded, with its /Length1-3.
    private static (byte[] Program, string Lengths) Type1Program(string path)
    {
        using var doc = PdfDocument.Open(path);
        var fonts = (PdfDictionary)doc.Resolve(doc.GetPage(1).Resources!.GetOptional("Font")!);
        var font = doc.Resolve(fonts.Values.First()) as PdfDictionary;
        var descriptor = doc.Resolve(font!.GetOptional("FontDescriptor")!) as PdfDictionary;
        var stream = (PdfStream)doc.Resolve(descriptor!.GetOptional("FontFile")!);
        var lengths = $"/Length1 {stream.GetDirectInt("Length1", 0)} /Length2 {stream.GetDirectInt("Length2", 0)} /Length3 {stream.GetDirectInt("Length3", 0)}";
        return (stream.DecodedData, lengths);
    }

    private static string Write(byte[] pdf)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-encoding-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        return path;
    }

    private static string Plain(string text) => text.Replace("ﬁ", "fi").Replace("\n", " ");
}
