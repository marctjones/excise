using System.Linq;
using AwesomeAssertions;
using Excise.Core.Redaction.Recovery;
using Xunit;

namespace Excise.Core.Tests.Redaction.Recovery;

/// <summary>#3009: a bookmark that still has the words blacked out on its page, and all those that don't.</summary>
public sealed class BookmarkRecoveryTests
{
    private const string Numbered = "BT /F1 12 Tf 72 700 Td (4.2) Tj 0 -30 Td (The parties agree.) Tj ET 0 g 95 697 140 13 re f\n";
    private const string Paragraph = "BT /F1 12 Tf 72 700 Td (The buyer pays within) Tj 180 0 Td (of delivery.) Tj ET 0 g 188 697 60 13 re f\n";

    [Theory]
    [InlineData("4.2 Payments to Example Corp", Numbered, "Payments to Example Corp")]
    [InlineData("4.2 PAYMENTS TO EXAMPLE CORP", Numbered, "PAYMENTS TO EXAMPLE CORP")]
    [InlineData("Payments to Example Corp", "BT /F1 12 Tf 72 670 Td (The parties agree.) Tj ET 0 g 70 697 140 13 re f\n", "Payments to Example Corp")]
    [InlineData("The buyer pays within thirty days of delivery.", Paragraph, "thirty days")]
    [InlineData("The buyer pays within thirty days of deliv...", Paragraph, "thirty days")]
    public void WordsThatThePageHasABoxFor_AreRead(string title, string content, string expected)
    {
        var report = Scan(title, content);

        var mark = report.Marks.Should().ContainSingle().Which;
        mark.Outcome.Should().Be(MarkRecoveryOutcome.Recovered);
        mark.Findings.Where(IsBookmark).Should().ContainSingle().Which.Text.Should().Be(expected);
    }

    [Fact]
    public void WordsOverTwoBoxes_CountForBoth()
    {
        var report = Scan("The buyer pays within thirty days of the last delivery to the harbor.",
            "BT /F1 12 Tf 72 700 Td (The buyer pays within) Tj 0 -14 Td 80 0 Td (to the harbor.) Tj ET 0 g 188 697 100 13 re f 72 683 75 13 re f\n");

        report.Marks.Should().HaveCount(2).And.OnlyContain(m => m.Outcome != MarkRecoveryOutcome.NotRecovered);
        var finding = report.AllFindings.Where(IsBookmark).Should().ContainSingle().Which;
        finding.Text.Should().Be("thirty days of the last delivery");
        string.Join(' ', report.Marks.Select(m => finding.TextUnder(m.Mark.Id))).Should().Be(finding.Text);
    }

    [Theory]
    // The heading is on the page, and the box is somewhere else.
    [InlineData("Payments", "BT /F1 12 Tf 72 700 Td (Payments) Tj 0 -30 Td (The parties agree.) Tj ET 0 g 200 667 60 13 re f\n")]
    [InlineData("4.2 Payments", "BT /F1 12 Tf 72 700 Td (4.2 Payments) Tj 0 -30 Td (See 4.2 for) Tj ET 0 g 140 667 60 13 re f\n")]
    // The bookmark leaves out what the box covers.
    [InlineData("The buyer pays within of delivery.", Paragraph)]
    // It is worded differently.
    [InlineData("Terms of payment for the buyer", Paragraph)]
    // It would need far more room than there is.
    [InlineData("4.2 Payments to Example Corp", "BT /F1 12 Tf 72 700 Td (4.2) Tj ET 0 g 95 697 14 13 re f\n")]
    // Nothing is redacted.
    [InlineData("4.2 Payments to Example Corp", "BT /F1 12 Tf 72 700 Td (4.2) Tj ET\n")]
    public void AnOrdinaryBookmark_IsNotListed(string title, string content) =>
        Scan(title, content).AllFindings.Should().NotContain(f => IsBookmark(f));

    // "Review of Example Corp", with the name under a box, and "Example Corp v. Sample Ltd", with the first one.
    private const string NameLast = "BT /F1 12 Tf 72 700 Td (Review of) Tj 0 -30 Td (The parties agree.) Tj ET 0 g 126 697 80 13 re f\n";
    private const string NameFirst = "BT /F1 12 Tf 156 700 Td (v. Sample Ltd) Tj ET 0 g 70 697 80 13 re f\n";

    [Theory]
    [InlineData("Review of Example Corp", NameLast)]
    [InlineData("Example Corp v. Sample Ltd", NameFirst)]
    public void WordsInTheTitleOfTheDocument_AreReadToo(string title, string content)
    {
        var report = RecoveryScanner.Scan(FailureModeFixtures.WithTitle(title, content));

        report.Marks.Should().ContainSingle().Which.Outcome.Should().NotBe(MarkRecoveryOutcome.NotRecovered);
        var finding = report.AllFindings.Where(IsBookmark).Should().ContainSingle().Which;
        finding.Text.Should().Be("Example Corp");
        finding.Carrier.Should().Be("document title");
        RecoveryFindingClassifier.IndicatesAFailedRedaction(RecoveryFindingClassifier.Classify(finding)).Should().BeTrue();
    }

    [Theory]
    [InlineData("Payments to Example Corp", NameLast)]                 // shares nothing with the page beside the box
    [InlineData("Review of", NameLast)]                                // has nothing where the box is
    [InlineData("The parties agree.", NameLast)]                       // is on the page
    [InlineData("Example Corp", NameLast)]                             // can't be placed without words beside the box
    [InlineData("Example Corp v. Other Ltd", NameFirst)]               // goes on differently
    public void AnOrdinaryTitle_IsNotListed(string title, string content) =>
        RecoveryScanner.Scan(FailureModeFixtures.WithTitle(title, content)).AllFindings.Should().NotContain(f => IsBookmark(f));

    private static bool IsBookmark(RecoveredFinding finding) => finding.Channel == RecoveryScanner.Channels.Bookmark;

    private static RecoveryReport Scan(string title, string content) => RecoveryScanner.Scan(FailureModeFixtures.WithBookmark(title, content));
}
