using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Text;
using Excise.Core.Redaction;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential;

/// <summary>
/// The two other cases of ISO 32000-2 §9.6.5 after #2200: a font dictionary
/// that leaves the base encoding to its embedded program means that program's
/// own encoding, never WinAnsi.
/// <list type="bullet">
/// <item>A CFF program (<c>/FontFile3 /Type1C</c>) and its CFF Encoding:
/// pdfium's bug_1029.pdf, whose Times-Roman subset puts "fi" at a code WinAnsi
/// leaves undefined; excise read "notication" with a control character in it.</item>
/// <item>A Type 1 program that says <c>/Encoding StandardEncoding def</c>: no
/// corpus file has one without <c>/Encoding</c> or <c>/ToUnicode</c>, so the
/// PDF is built at test time around the full JansonText-Bold program embedded in
/// pdf.js's issue3207r.pdf, with no <c>/Encoding</c>. StandardEncoding and
/// WinAnsi disagree at 0x60 (quoteleft / grave), 0xAE (fi / registered), 0x27
/// (quoteright / quotesingle) and 0xE9 (Oslash / eacute).</item>
/// </list>
/// Judged against MuPDF and Poppler, never against excise's own reading.
/// </summary>
[Trait("Kind", "Oracle")]
public class BuiltInEncodingOracleTests
{
    private const int Dpi = 100;

    // `official' Ø in StandardEncoding codes; "fi" is one code (0xAE).
    private const string StandardEncodedText = "(\\140of\\256cial\\047 \\351)";

    [Fact]
    public void Cff_Extraction_ReadsTheLigatureWord_AsMuPdfDoes()
    {
        var path = CffFixture();
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");

        using var doc = PdfDocument.Open(path);
        var excise = Plain(string.Concat(new TextExtractor(doc.GetPage(1)).ExtractLetters().Select(l => l.Value)));
        var mutool = Plain(MutoolTextExtractor.ExtractPage(path, 1)!);

        mutool.Should().Contain("notification", "fixture sanity: MuPDF reads it");
        excise.Should().Contain("notification", "excise must read the CFF program's own fi code");
    }

    [Fact]
    public void Cff_RedactingTheLigatureWord_LeavesNoTrace()
    {
        var path = CffFixture();
        RequireTextOracles();

        using var doc = PdfDocument.Open(path);
        AssertRedactionLeavesNoTrace(doc, "notification", expected: 1);
    }

    [Fact]
    public void Cff_Rendering_DrawsTheLigature_WhereMuPdfPlacesIt()
    {
        var path = CffFixture();
        OracleTools.Require(MutoolStextGeometry.IsAvailable, "mutool not installed [requires: tool:mutool]");

        // MuPDF splits a ligature glyph into one box per letter: "fi" in "notification".
        AssertInkWhereMuPdfDraws(path, "notification", skip: 4, take: 2);
    }

    [Fact]
    public void Type1StandardEncoding_Extraction_MatchesMuPdfAndPoppler()
    {
        RequireTextOracles();
        var path = WriteStandardEncodingFixture();
        try
        {
            using var doc = PdfDocument.Open(path);
            var excise = Plain(string.Concat(new TextExtractor(doc.GetPage(1)).ExtractLetters().Select(l => l.Value)));
            var mutool = Plain(MutoolTextExtractor.ExtractPage(path, 1)!);
            var poppler = Plain(PdftotextTextExtractor.ExtractPage(path, 1)!);

            mutool.Should().Contain("‘official’ Ø", "fixture sanity: MuPDF reads StandardEncoding");
            poppler.Should().Contain("official", "fixture sanity: Poppler reads the fi");
            excise.Should().Contain("‘official’ Ø", "excise must decode the program's StandardEncoding, not WinAnsi");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Type1StandardEncoding_RedactingTheWord_LeavesNoTrace()
    {
        RequireTextOracles();
        var path = WriteStandardEncodingFixture();
        try
        {
            using var doc = PdfDocument.Open(path);
            AssertRedactionLeavesNoTrace(doc, "official", expected: 1);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Type1StandardEncoding_Rendering_DrawsTheLigature_WhereMuPdfPlacesIt()
    {
        OracleTools.Require(MutoolStextGeometry.IsAvailable, "mutool not installed [requires: tool:mutool]");
        var path = WriteStandardEncodingFixture();
        try
        {
            AssertInkWhereMuPdfDraws(path, "official", skip: 2, take: 2);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void AssertRedactionLeavesNoTrace(PdfDocument doc, string term, int expected)
    {
        var report = doc.RedactText(term, RedactionOptions.Default);
        var saved = doc.SaveToBytes();
        var output = Path.Combine(Path.GetTempPath(), $"excise-builtin-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(output, saved);
        try
        {
            report.VerifiedRemovals.Should().Be(expected, report.ToString());
            SavedPdfLeakScanner.FindTerm(saved, term).Should().BeEmpty();
            Plain(MutoolTextExtractor.ExtractPage(output, 1) ?? "").Should().NotContain(term, "mutool must not read the term");
            Plain(PdftotextTextExtractor.ExtractPage(output, 1) ?? "").Should().NotContain(term, "pdftotext must not read the term");
        }
        finally
        {
            File.Delete(output);
        }
    }

    private static void AssertInkWhereMuPdfDraws(string path, string word, int skip, int take)
    {
        var boxes = MutoolStextGeometry.Read(path, 1).FindChars(word).SelectMany(h => h.Skip(skip).Take(take)).ToList();
        boxes.Should().NotBeEmpty($"fixture sanity: MuPDF places \"{word}\" on the page");

        using var reference = MutoolReferenceRenderer.RenderPage(path, 1, Dpi)!;
        using var doc = PdfDocument.Open(path);
        using var excise = new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });

        var referenceInk = Ink(reference, boxes);
        referenceInk.Should().BeGreaterThan(0.05, "fixture sanity: MuPDF draws the ligature");
        Ink(excise, boxes).Should().BeGreaterThan(referenceInk * 0.5, "excise must draw the fi ligature, not a gap or another glyph");
    }

    private static void RequireTextOracles()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        OracleTools.Require(PdftotextTextExtractor.IsAvailable, "pdftotext not installed [requires: tool:pdftotext]");
    }

    private static string CffFixture()
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "pdfium", "bug_1029.pdf");
        Assert.SkipWhen(path == null, "gitignored pdfium corpus not present (test-pdfs/pdfium/bug_1029.pdf)."); // [requires: corpus:pdfium]
        return path!;
    }

    /// <summary>
    /// A one-page PDF whose only font is the JansonText-Bold Type 1 program from
    /// issue3207r.pdf, unmodified, with no <c>/Encoding</c> and no <c>/ToUnicode</c>.
    /// </summary>
    private static string WriteStandardEncodingFixture()
    {
        var source = TestRepoLayout.FindFile("test-pdfs", "pdfjs", "issue3207r.pdf");
        Assert.SkipWhen(source == null, "gitignored pdf.js corpus not present (test-pdfs/pdfjs/issue3207r.pdf)."); // [requires: corpus:pdfjs]
        var bytes = File.ReadAllBytes(source!);
        var start = bytes.AsSpan().IndexOf("%!PS-AdobeFont-1.0: JansonText-Bold"u8);
        start.Should().BeGreaterThan(0, "fixture sanity: issue3207r embeds JansonText-Bold");
        const int length1 = 1617, length2 = 46501, length3 = 532;
        var program = bytes.AsSpan(start, length1 + length2 + length3).ToArray();
        Encoding.ASCII.GetString(program, program.Length - 12, 11).Should().Be("cleartomark", "fixture sanity: the whole program");
        Encoding.ASCII.GetString(program, 0, length1).Should().Contain("/Encoding StandardEncoding def");

        var content = $"BT /F1 36 Tf 72 600 Td {StandardEncodedText} Tj ET";
        var widths = string.Join(' ', Enumerable.Repeat("556", 256));
        var objects = new List<byte[]>
        {
            Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>"),
            Ascii($"<< /Length {content.Length} >>\nstream\n{content}\nendstream"),
            Ascii($"<< /Type /Font /Subtype /Type1 /BaseFont /JansonText-Bold /FirstChar 0 /LastChar 255 /Widths [{widths}] /FontDescriptor 6 0 R >>"),
            Ascii("<< /Type /FontDescriptor /FontName /JansonText-Bold /Flags 34 /FontBBox [-156 -272 1136 993] " +
                  "/ItalicAngle 0 /Ascent 759 /Descent -261 /CapHeight 713 /StemV 127 /FontFile 7 0 R >>"),
            Ascii($"<< /Length {program.Length} /Length1 {length1} /Length2 {length2} /Length3 {length3} >>\nstream\n")
                .Concat(program).Concat(Ascii("\nendstream")).ToArray(),
        };

        using var ms = new MemoryStream();
        ms.Write(Ascii("%PDF-1.7\n"));
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(ms.Position);
            ms.Write(Ascii($"{i + 1} 0 obj\n"));
            ms.Write(objects[i]);
            ms.Write(Ascii("\nendobj\n"));
        }

        var xref = ms.Position;
        var table = new StringBuilder($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            table.Append($"{offset:D10} 00000 n \n");
        table.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        ms.Write(Ascii(table.ToString()));

        var path = Path.Combine(Path.GetTempPath(), $"excise-stdenc-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }

    private static byte[] Ascii(string s) => Encoding.Latin1.GetBytes(s);

    private static string Plain(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text.Normalize(NormalizationForm.FormKC), @"\s+", " ");

    private static double Ink(SKBitmap bmp, IReadOnlyList<VisualRegion> boxes)
    {
        const double scale = Dpi / 72.0;
        int ink = 0, total = 0;
        foreach (var b in boxes)
        {
            for (var y = Math.Max(0, (int)(b.Top * scale)); y < Math.Min(bmp.Height, (int)Math.Ceiling(b.Bottom * scale)); y++)
                for (var x = Math.Max(0, (int)(b.Left * scale)); x < Math.Min(bmp.Width, (int)Math.Ceiling(b.Right * scale)); x++)
                {
                    total++;
                    var c = bmp.GetPixel(x, y);
                    if (c.Red < 160 && c.Green < 160 && c.Blue < 160) ink++;
                }
        }

        return total == 0 ? 0 : (double)ink / total;
    }
}
