using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.Core.Redaction.Recovery;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Redaction.Recovery;

/// <summary>#3011: a label on a redaction says why it is there. It is no text that was left behind.</summary>
public sealed class RedactionLabelTests
{
    private const string Box = "0 g 70 696 60 14 re f\n";

    [Theory]
    [InlineData("(b)(6)")]
    [InlineData("(b) (6)")]
    [InlineData("(b)(6), (b)(7)(C)")]
    [InlineData("(b)(6); (b)(7)(C); (b)(7)(E)")]
    [InlineData("b6 b7C")]
    [InlineData("b7E -1")]
    [InlineData("(b)(3):50 U.S.C. § 3024(i)")]
    [InlineData("5 U.S.C. § 552(b)(6)")]
    [InlineData("Exemption 6")]
    [InlineData("Ex. 7(C)")]
    [InlineData("(k)(2)")]
    [InlineData("1.4(c)")]
    [InlineData("EO 13526, Sec. 1.4(b)")]
    [InlineData("Art. 4(1)(b)")]
    [InlineData("REDACTED")]
    [InlineData("Filed Under Seal")]
    [InlineData("Attorney-Client Privilege")]
    [InlineData("Non-Responsive")]
    public void ALabel_IsRecognized(string text) => RedactionLabel.Is(text).Should().BeTrue();

    [Theory]
    [InlineData("John Smith")]
    [InlineData("John Smith (b)(6)")]
    [InlineData("REDACTED Smith")]
    [InlineData("555-0100")]
    [InlineData("6")]
    [InlineData("12")]
    [InlineData("$1.4 million")]
    [InlineData("Exhibit 6")]
    [InlineData("B12")]
    [InlineData("")]
    public void OtherText_IsNot(string text) => RedactionLabel.Is(text).Should().BeFalse();

    [Theory]
    [InlineData("1 g")]      // white on black
    [InlineData("1 0 0 rg")] // red on black
    public void ALabelOnABox_IsShownWithItsMark_AndIsNoFinding(string color)
    {
        var report = Scan(Box + $"BT {color} /F1 12 Tf 80 700 Td (\\(b\\)\\(6\\)) Tj ET\n");

        var mark = report.Marks.Should().ContainSingle().Which;
        mark.Label.Should().Be("(b)(6)");
        mark.Outcome.Should().Be(MarkRecoveryOutcome.NotRecovered);
        report.AllFindings.Where(f => f.Channel is RecoveryScanner.Channels.HiddenText or RecoveryScanner.Channels.MarkRegion).Should().BeEmpty();
    }

    [Fact]
    public void TheWordUnderALabeledBox_IsStillFound()
    {
        var report = Scan("0 g BT /F1 12 Tf 72 700 Td (Example) Tj ET\n" + Box + "BT 1 g /F1 12 Tf 80 700 Td (\\(b\\)\\(6\\)) Tj ET\n");

        var mark = report.Marks.Should().ContainSingle().Which;
        mark.Label.Should().Be("(b)(6)");
        mark.Outcome.Should().NotBe(MarkRecoveryOutcome.NotRecovered);
        mark.Findings.Should().ContainSingle(f => f.Text == "Example");
    }

    [Fact]
    public void OtherReadableTextOnABox_IsStillFound()
    {
        var report = Scan(Box + "BT 1 g /F1 12 Tf 80 700 Td (Example) Tj ET\n");

        report.Marks.Should().ContainSingle().Which.Findings.Should().ContainSingle(f => f.Text == "Example");
    }

    [Fact]
    public void ALabelBesideABox_IsOrdinaryText()
    {
        var report = Scan(Box + "BT 0 g /F1 12 Tf 140 700 Td (\\(b\\)\\(6\\)) Tj ET\n");

        var mark = report.Marks.Should().ContainSingle().Which;
        mark.Outcome.Should().Be(MarkRecoveryOutcome.NotRecovered);
        mark.Label.Should().BeNull();
    }

    [Fact]
    public void AWordThatIsMarkedButNotYetRedacted_IsTheText_EvenIfItReadsLikeALabel()
    {
        var pdf = Pdf("0 g BT /F1 12 Tf 72 700 Td (CONFIDENTIAL) Tj ET\n");
        pdf.Set(3, RawPdf.Page("/Annots [<< /Type /Annot /Subtype /Redact /Rect [70 696 180 714] >>]"));

        RecoveryScanner.Scan(pdf.Build()).Marks.Should().ContainSingle().Which.Findings.Should().Contain(f => f.Text == "CONFIDENTIAL");
    }

    private static RawPdf Pdf(string content)
    {
        var pdf = new RawPdf();
        pdf.SetStream(5, "", content);
        return pdf;
    }

    private static RecoveryReport Scan(string content) => RecoveryScanner.Scan(Pdf(content).Build());
}
