using Excise.App.Models;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Redaction;
using Excise.TestSupport;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// #2242: pdfTeX sets word space as TJ kerning with no space glyph
/// (<c>[(and)-235(DEX)]TJ</c>, a 0.235 em blank). MuPDF and poppler read a word
/// break there; Find read none, so a phrase showed no hit while redaction by the
/// same term removes it. Search must find what redaction removes, and must keep
/// finding the fused spelling it found before.
/// </summary>
public sealed class KernedWordGapSearchTests : IDisposable
{
    // Helvetica 9 pt from x = 72: "and" ends at 87.012, the -235 kern moves "DEX"
    // to 89.127; "doing" ends at 146.871 and "work" starts at 148.986.
    private const string Line =
        "BT /F1 9 Tf 72 700 Td [(and)-235(DEX)-234(are)-235(doing)-235(w)10(ork)-235(in)-234(this)-235(stage)]TJ ET";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"excise-2242-{Guid.NewGuid():N}");

    public KernedWordGapSearchTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch (IOException) { }
    }

    private static List<Models.SearchMatch> Find(PdfDocument doc, string term, bool wholeWord = false) =>
        new PdfSearchService(NullLogger<PdfSearchService>.Instance)
            .SearchInPage(doc.GetPage(1), term, new MatchRules(CaseSensitive: true, wholeWord, SeparatorMatching.Default))
            .Where(m => !m.Context.EndsWith("[in annotation]", StringComparison.Ordinal)).ToList();

    [Fact]
    public void Search_PhraseAcrossKernedWordGaps_FindsItWhereRedactionRemovesIt()
    {
        var pdf = Fixture();
        using var doc = PdfDocument.Open(new MemoryStream(pdf));

        var hit = Find(doc, "DEX are doing").Should().ContainSingle("MuPDF reads 'and DEX are doing work'").Subject;
        hit.X.Should().BeApproximately(89.127, 0.1, "the box starts at the D, not at the fused run's 'and'");
        (hit.X + hit.Width).Should().BeApproximately(146.871, 0.2, "the box ends at the g, not after 'stage'");
        Find(doc, "and DEX", wholeWord: true).Should().ContainSingle("a kerned gap bounds a whole word");

        // Search shows one; redaction removes one, judged by MuPDF.
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        doc.RedactText("DEX are doing", RedactionOptions.Default with { DrawBox = false })
            .VerifiedRemovals.Should().Be(1);
        var path = Path.Combine(_tempDir, "redacted.pdf");
        File.WriteAllBytes(path, doc.SaveToBytes());
        var after = Regex.Replace(MutoolTextExtractor.ExtractPage(path, 1) ?? "", @"\s+", " ");
        after.Should().NotContain("DEX").And.NotContain("doing", "MuPDF must not read the phrase search found");
        after.Should().Contain("work in this stage");
    }

    [Fact]
    public void Search_KernedLine_StillFindsTheFusedSpellingAndWholeWords()
    {
        using var doc = PdfDocument.Open(new MemoryStream(Fixture()));
        Find(doc, "DEXare").Should().ContainSingle("the second pass only adds matches");
        Find(doc, "work").Should().ContainSingle("the 10-unit kern inside 'work' is not a word gap");
        Find(doc, "DEX").Should().ContainSingle();
    }

    [Fact]
    public void AWholeWordBetweenKernedGaps_IsFound_AndRedactionRemovesIt()
    {
        var pdf = Fixture();
        using var doc = PdfDocument.Open(new MemoryStream(pdf));
        Find(doc, "DEX", wholeWord: true).Should().ContainSingle("MuPDF reads 'and DEX are'");
        Find(doc, "do", wholeWord: true).Should().BeEmpty("it is only a part of 'doing'");
        new PdfSearchService(NullLogger<PdfSearchService>.Instance)
            .SearchInPage(doc.GetPage(1), @"\bDEX are\b", MatchRules.Default, useRegex: true).Should().ContainSingle();

        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        doc.RedactText("DEX", RedactionOptions.Default with { DrawBox = false, WholeWord = true }).VerifiedRemovals.Should().Be(1);
        var path = Path.Combine(_tempDir, "whole.pdf");
        File.WriteAllBytes(path, doc.SaveToBytes());
        var after = Regex.Replace(MutoolTextExtractor.ExtractPage(path, 1) ?? "", @"\s+", " ");
        after.Should().NotContain("DEX").And.Contain("doing work in this stage");
    }

    [Fact]
    public void Search_PhraseOnOrdinarySpacedText_IsReportedOnce()
    {
        // A term with a space is searched twice; an occurrence both passes find
        // is one hit, not two.
        using var doc = PdfDocument.Open(new MemoryStream(Fixture("BT /F1 9 Tf 72 700 Td (top secret plan) Tj ET")));
        Find(doc, "top secret").Should().ContainSingle();
    }

    [Fact]
    public void Search_RealPdfTexReport_FindsKernedPhrase()
    {
        // The producer-sample page #2242 was found on (pdfTeX-0.14h, p6).
        var fixture = Excise.TestSupport.TestRepoLayout.FindFile("test-pdfs", "producer-sample", "govdocs1", "500018.pdf");
        Assert.SkipWhen(fixture == null, Excise.TestSupport.TestRepoLayout.AbsenceReason(
            "500018.pdf producer-sample fixture", "test-pdfs/producer-sample/govdocs1/500018.pdf"));
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        Regex.Replace(MutoolTextExtractor.ExtractPage(fixture!, 6) ?? "", @"\s+", " ")
            .Should().Contain("DEX are doing", "control: MuPDF reads the phrase on page 6");

        using var doc = PdfDocument.Open(fixture!);
        new PdfSearchService(NullLogger<PdfSearchService>.Instance)
            .SearchInPage(doc.GetPage(6), "DEX are doing", MatchRules.Default with { CaseSensitive = true })
            .Should().ContainSingle();
    }

    private static byte[] Fixture(string content = Line)
    {
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(content),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        ], version: "1.4");
    }
}
