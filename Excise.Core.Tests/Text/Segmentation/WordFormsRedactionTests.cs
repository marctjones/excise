using System.Collections.Generic;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Text.Segmentation;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Text.Segmentation;

/// <summary>
/// #2067: a term redaction with <see cref="RedactionOptions.MatchWordForms"/> on removes every
/// form of the term, from the page and from the carriers, and with it off removes exactly what
/// it removed before. Asserted with oracles excise is not (CLAUDE.md rule 4): the saved bytes,
/// decompressed (<see cref="SavedPdfLeakScanner"/>), and MuPDF's text.
/// </summary>
public class WordFormsRedactionTests
{
    // 'Geese' starts a line after one that ends in a letter: the page matcher's text has no
    // separator there (#1834). The title and subject carry forms too.
    private static byte[] Fixture(IReadOnlyList<string>? lines = null)
    {
        using var doc = PdfDocument.CreateNew();
        var page = doc.Pages.AddBlank(612, 792);
        using (var g = page.GetGraphics())
        {
            var font = PdfFont.Helvetica(12);
            var y = 700.0;
            foreach (var line in lines ?? ["Line A wild", "Geese flew over", "Line B the goose's egg", "Line C GOOSE here", "Line D moose stays"])
            {
                g.DrawString(line, font, PdfBrush.Black, 72, y);
                y -= 30;
            }
            g.Flush();
        }
        if (lines == null)
        {
            doc.SetTitle("Notes on Geese");
            doc.SetSubject("A goose and the geese");
        }
        return doc.SaveToBytes();
    }

    private static (byte[] Saved, RedactionReport Report) Redact(byte[] pdf, bool wordForms)
    {
        using var doc = PdfDocument.Open(pdf);
        var report = doc.RedactText("goose",
            RedactionOptions.Default with { MatchWordForms = wordForms, StripDocumentMetadata = false });
        return (doc.SaveToBytes(), report);
    }

    private static void RequireMutool() =>
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed [requires: tool:mutool]");

    private static readonly string[] Spellings = ["Geese", "geese", "goose", "GOOSE"];

    [Fact]
    public void TheControl_TheOraclesSeeEveryFormInTheInput()
    {
        RequireMutool();
        var input = Fixture();
        foreach (var spelling in Spellings)
            SavedPdfLeakScanner.FindTerm(input, spelling).Should().NotBeEmpty($"'{spelling}' is in the input");
        var mutool = MutoolTextOracle.ExtractAllPages(input);
        mutool.Should().Contain("Geese").And.Contain("goose's").And.Contain("GOOSE");
    }

    [Fact]
    public void On_RedactingGoose_LeavesNoFormInTheFile()
    {
        RequireMutool();
        var (saved, report) = Redact(Fixture(), wordForms: true);

        report.MatchWordForms.Should().BeTrue("the rule that ran is part of the result");
        report.ToString().Should().Contain("word forms matched");
        report.VerifiedRemovals.Should().Be(3, "Geese, goose and GOOSE on the page");
        report.Survived.Should().Be(0);

        foreach (var spelling in Spellings)
            SavedPdfLeakScanner.FindTerm(saved, spelling).Should().BeEmpty($"'{spelling}' must be gone from the file");
        var mutool = MutoolTextOracle.ExtractAllPages(saved);
        mutool.Should().NotContainEquivalentOf("geese").And.NotContainEquivalentOf("goose");
        mutool.Should().Contain("moose stays", "a word that only looks alike stays")
            .And.Contain("wild").And.Contain("flew over").And.Contain("'s egg");

        using var doc = PdfDocument.Open(saved);
        doc.Title.Should().NotContainEquivalentOf("geese").And.Contain("Notes on");
    }

    [Fact]
    public void Off_RedactingGoose_RemovesOnlyTheTerm_SoTheOraclesCanSeeALeak()
    {
        // The counterfactual: without the option, Geese stays, and the same oracles see it.
        RequireMutool();
        var (saved, report) = Redact(Fixture(), wordForms: false);

        report.MatchWordForms.Should().BeFalse();
        report.VerifiedRemovals.Should().Be(2, "goose and GOOSE, case-insensitively, as before");
        SavedPdfLeakScanner.FindTerm(saved, "goose").Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(saved, "GOOSE").Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(saved, "Geese").Should().NotBeEmpty("a form the option was not asked for");
        MutoolTextOracle.ExtractAllPages(saved).Should().Contain("Geese flew over");
    }

    [Fact]
    public void On_AFormSplitAcrossALineByAHyphen_IsReported_NotCalledClean()
    {
        // As the term itself is (#1372): a readable occurrence is left, so the run is not clean.
        var (_, off) = Redact(Fixture(["Two Gee-", "se flew over"]), wordForms: false);
        off.HyphenatedCandidates.Should().BeEmpty("the control: without the option there is nothing to find");

        var (_, on) = Redact(Fixture(["Two Gee-", "se flew over"]), wordForms: true);
        on.HyphenatedCandidates.Should().ContainSingle();
        on.IsCleanSuccess.Should().BeFalse("a form is left on the page, and the report must say so");
    }

    [Fact]
    public void On_AFormGluedToItsNeighbourByAKernedGap_IsRemoved()
    {
        // #2242: pdfTeX sets word space as TJ kerning. The strict search text reads
        // 'andgeese', where a form is no whole word; the loose pass reads 'and geese'.
        RequireMutool();
        var input = RawPdf("BT /F1 9 Tf 72 700 Td [(and)-235(geese)-235(flew)-235(over)]TJ ET");
        Normalize(MutoolTextOracle.ExtractAllPages(input)).Should().Contain("and geese flew",
            "the control: MuPDF reads a word break at each kern");

        using var doc = PdfDocument.Open(input);
        var report = doc.RedactText("goose", RedactionOptions.Default with { MatchWordForms = true, DrawBox = false });
        report.VerifiedRemovals.Should().Be(1);

        var saved = doc.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, "geese").Should().BeEmpty();
        Normalize(MutoolTextOracle.ExtractAllPages(saved)).Should().NotContain("geese").And.Contain("flew over");
    }

    [Fact]
    public void On_ATwoLetterTerm_IsUnderTheCarrierFloor_AndTheReportSaysSo()
    {
        // 'go' is under the 3-character carrier scrub floor, so its forms are not cut out
        // of the title either: each carrier is reported, and the run is not clean.
        using var doc = PdfDocument.Open(Fixture(["They went home"]));
        doc.SetTitle("They went home");
        var report = doc.RedactText("go",
            RedactionOptions.Default with { MatchWordForms = true, StripDocumentMetadata = false });

        report.VerifiedRemovals.Should().Be(1, "'went' on the page");
        report.Carriers.Should().Contain(c => c.RefusedReason != null && c.RefusedReason.Contains("carrier scrub floor"));
        report.IsCleanSuccess.Should().BeFalse();
    }

    private static string Normalize(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");

    private static byte[] RawPdf(string content)
    {
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ];
        var sb = new System.Text.StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(sb.Length);
            sb.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");
        }
        var xref = sb.Length;
        sb.Append("xref\n0 ").Append(objects.Length + 1).Append("\n0000000000 65535 f \n");
        foreach (var offset in offsets) sb.Append(offset.ToString("D10")).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(objects.Length + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF");
        return System.Text.Encoding.Latin1.GetBytes(sb.ToString());
    }
}
