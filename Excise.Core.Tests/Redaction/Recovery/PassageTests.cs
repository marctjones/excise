using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction.Recovery;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Redaction.Recovery;

/// <summary>#2982: a passage under a box on every line is one finding, and every one of its boxes counts.</summary>
public sealed class PassageTests
{
    private const string Lines =
        "BT /F1 12 Tf 72 720 Td (Shown before) Tj 100 0 Td (alpha beta) Tj -100 -20 Td (gamma delta epsilon) Tj 0 -20 Td (zeta) Tj 60 0 Td (shown after) Tj ET\n";

    private const string Boxes = "170 716 60 14 re f 70 696 110 14 re f 70 676 26 14 re f\n";

    [Theory]
    [InlineData("0 g " + Lines + Boxes)]              // drawn over the text
    [InlineData("0 g " + Boxes + Lines)]              // black text on black boxes
    [InlineData("0 g 96 Tz " + Lines + Boxes)]        // letters made narrower
    public void EveryBoxOfAPassage_IsRecovered(string content)
    {
        var report = Scan(content);

        report.Marks.Should().HaveCount(3).And.OnlyContain(m => m.Outcome == MarkRecoveryOutcome.Recovered);
        var passage = report.AllFindings.Where(f => f.Channel == RecoveryScanner.Channels.HiddenText).Should().ContainSingle().Which;
        passage.Text.Should().Be("alpha beta\ngamma delta epsilon\nzeta");
        passage.MarkId.Should().Be(report.Marks[0].Mark.Id);
        report.Marks.Select(m => m.Findings.Single().TextUnder(m.Mark.Id))
            .Should().Equal("alpha beta", "gamma delta epsilon", "zeta");
    }

    [Fact]
    public void ABoxWithoutText_DoesNotCount()
    {
        var report = Scan("0 g " + Lines + Boxes + "70 656 60 14 re f\n");

        report.Marks.Select(m => m.Outcome).Should().Equal(
            MarkRecoveryOutcome.Recovered, MarkRecoveryOutcome.Recovered, MarkRecoveryOutcome.Recovered, MarkRecoveryOutcome.NotRecovered);
    }

    [Fact]
    public void TwoBoxesOnOneLine_EachHaveTheirOwnWords()
    {
        var report = Scan("0 g BT /F1 12 Tf 72 720 Td (alpha beta) Tj 80 0 Td (gamma) Tj ET 70 716 62 14 re f 150 716 45 14 re f\n");

        report.Marks.Should().OnlyContain(m => m.Outcome == MarkRecoveryOutcome.Recovered);
        report.Marks.Select(m => m.Findings.Single().TextUnder(m.Mark.Id)).Should().BeEquivalentTo("alpha beta", "gamma");
        report.AllFindings.Should().ContainSingle(f => f.Channel == RecoveryScanner.Channels.HiddenText);
    }

    [Fact]
    public void ATurnedPage_CountsEveryBoxToo()
    {
        var pdf = Pdf("0 g " + Lines + Boxes);
        pdf.Set(3, RawPdf.Page("/Rotate 90"));

        RecoveryScanner.Scan(pdf.Build()).Marks.Should().HaveCount(3).And.OnlyContain(m => m.Outcome == MarkRecoveryOutcome.Recovered);
    }

    [Fact]
    public void TheRestoredCopy_HasEachLineInItsBox()
    {
        using var document = PdfDocument.Open(Pdf("0 g " + Lines + Boxes).Build());
        RestoredCopyBuilder.Apply(document, RecoveryScanner.Scan(document));
        using var restored = PdfDocument.Open(document.SaveToBytes());

        var drawn = restored.GetPage(1).GetContentStream().Operators.Where(op => op.Name == "Tj").Select(op => op.GetString(0)).ToList();
        drawn.Should().Contain("alpha beta").And.Contain("gamma delta epsilon");
        drawn.Count(text => text == "zeta").Should().Be(2);
    }

    private static RawPdf Pdf(string content)
    {
        var pdf = new RawPdf();
        pdf.SetStream(5, "", content);
        return pdf;
    }

    private static RecoveryReport Scan(string content) => RecoveryScanner.Scan(Pdf(content).Build());
}
