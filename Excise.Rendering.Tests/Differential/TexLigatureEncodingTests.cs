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
/// #2200 on the document it was found in: foss-primer.pdf is LaTeX output whose
/// Computer Modern Type 1 subsets carry no <c>/Encoding</c>, so their ligature
/// codes 11-15 mean the program's ff/fi/fl/ffi/ffl (ISO 32000-2 §9.6.5). Excise
/// decoded them through WinAnsi and drew and extracted nothing: "nonprot",
/// "ocer". Judged against MuPDF and Poppler, never against excise's own reading.
/// </summary>
[Trait("Kind", "Oracle")]
public class TexLigatureEncodingTests
{
    private const int Page = 24;
    private const int Dpi = 100;

    [Fact]
    public void Extraction_ReadsTheLigatureWords_AsMuPdfDoes()
    {
        var path = Fixture();
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");

        using var doc = PdfDocument.Open(path);
        var excise = Plain(string.Concat(new TextExtractor(doc.GetPage(Page)).ExtractLetters().Select(l => l.Value)));
        var mutool = Plain(MutoolTextExtractor.ExtractPage(path, Page)!);

        foreach (var word in new[] { "nonprofit", "officer", "different", "certificate", "first" })
        {
            mutool.Should().Contain(word, "fixture sanity: MuPDF reads it");
            excise.Should().Contain(word, $"excise must read \"{word}\" where MuPDF does");
        }
    }

    [Fact]
    public void RedactingALigatureWord_RemovesEveryOccurrence_AndNothingElse()
    {
        var path = Fixture();
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        OracleTools.Require(PdftotextTextExtractor.IsAvailable, "pdftotext not installed [requires: tool:pdftotext]");
        var before = Count(All(path, MutoolTextExtractor.ExtractPage), "nonprofit");
        before.Should().BeGreaterThan(20, "fixture sanity: the book says nonprofit throughout");
        var officeBefore = Count(All(path, MutoolTextExtractor.ExtractPage), "office");

        using var doc = PdfDocument.Open(path);
        var report = doc.RedactText("nonprofit", RedactionOptions.Default);
        var saved = doc.SaveToBytes();
        var output = Path.Combine(Path.GetTempPath(), $"excise-2200-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(output, saved);
        try
        {
            report.VerifiedRemovals.Should().Be(before, report.ToString());
            SavedPdfLeakScanner.FindTerm(saved, "nonprofit").Should().BeEmpty();
            Count(All(output, MutoolTextExtractor.ExtractPage), "nonprofit").Should().Be(0, "mutool must not read the term");
            Count(All(output, PdftotextTextExtractor.ExtractPage), "nonprofit").Should().Be(0, "pdftotext must not read the term");
            Count(All(output, MutoolTextExtractor.ExtractPage), "office").Should().Be(officeBefore, "other ligature words stay");
        }
        finally
        {
            File.Delete(output);
        }
    }

    [Fact]
    public void Rendering_DrawsTheLigatureGlyphs_WhereMuPdfPlacesThem()
    {
        var path = Fixture();
        OracleTools.Require(MutoolStextGeometry.IsAvailable, "mutool not installed [requires: tool:mutool]");
        // MuPDF splits a ligature glyph into one box per letter; "fi" in "nonprofit".
        var boxes = MutoolStextGeometry.Read(path, Page).FindChars("nonprofit").SelectMany(h => h.Skip(6).Take(2)).ToList();
        boxes.Should().NotBeEmpty("fixture sanity: MuPDF places the word on this page");

        using var reference = MutoolReferenceRenderer.RenderPage(path, Page, Dpi)!;
        using var doc = PdfDocument.Open(path);
        using var excise = new SkiaRenderer().RenderPage(doc.GetPage(Page),
            new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });

        var referenceInk = Ink(reference, boxes);
        referenceInk.Should().BeGreaterThan(0.05, "fixture sanity: MuPDF draws the ligature");
        Ink(excise, boxes).Should().BeGreaterThan(referenceInk * 0.5, "excise must draw the fi ligature, not a gap");
    }

    private static string Fixture()
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "local-real-world", "foss-primer.pdf");
        Assert.SkipWhen(path == null, "gitignored local-real-world corpus not present (test-pdfs/local-real-world/foss-primer.pdf)."); // [requires: corpus:local-real-world]
        return path!;
    }

    private static string All(string path, Func<string, int, int, string?> extractPage)
    {
        int pages;
        using (var doc = PdfDocument.Open(path))
            pages = doc.PageCount;
        var text = new StringBuilder();
        for (var page = 1; page <= pages; page++)
            text.Append(extractPage(path, page, 30_000) ?? throw new InvalidOperationException($"no text for page {page} of {path}")).Append('\n');
        return text.ToString();
    }

    private static string Plain(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text.Normalize(NormalizationForm.FormKC), @"\s+", " ");

    private static int Count(string text, string word)
    {
        // RedactText matches case-insensitively ("Nonprofit" opens sentences).
        var plain = Plain(text).ToLowerInvariant();
        var n = 0;
        for (var at = plain.IndexOf(word, StringComparison.Ordinal); at >= 0; at = plain.IndexOf(word, at + 1, StringComparison.Ordinal))
            n++;
        return n;
    }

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
