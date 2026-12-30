using System.Collections.Generic;
using System.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.Core.Redaction.Recovery;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Redaction;

/// <summary>#1689: small shifts between the letters that remain.</summary>
public class LetterShiftsTests
{
    // The same words three times: twice with one distance for each pair, once shifted letter by letter.
    private const string Even = "[(Remem) 10 (ber the pay) 10 (ment to )] TJ";
    private const string Shifted = "[(Re) 7 (m) -4 (em) 3 (b) -8 (er t) 5 (he p) -6 (ay) 9 (me) -5 (nt to )] TJ";
    private const string After = "[( o) 6 (n ti) -7 (me)] TJ";

    private static string Content(string line, string name = "(John) Tj ") =>
        $"BT /F1 12 Tf 50 700 Td {Even} 0 -14 Td {Even} 0 -14 Td {line} {name}{After} 0 -14 Td {Shifted} ET";

    [Fact]
    public void Maximum_EvensOutTheLineItRedacts_AndLeavesTheOthers()
    {
        using var doc = PdfDocument.Open(Pdf(Content(Shifted)));
        doc.RedactText("John", RedactionOptions.Maximum).VerifiedRemovals.Should().Be(1);
        var written = Written(doc);

        Occurrences(written, "(Re) 7 (m) -4 (em) 3").Should().Be(1, "only the redacted line changes");
        Occurrences(written, "(Re) 0 (m) 0 (em) 0").Should().Be(1);
        written.Should().Contain("(Remem) 10 (ber the pay) 10 (ment to )");
    }

    [Theory]
    [InlineData(WidthPolicy.OvershootPreserveLayout, true)]
    [InlineData(WidthPolicy.CloseGap, false)]
    public void OtherSettings_KeepEveryDistance(WidthPolicy width, bool even)
    {
        using var doc = PdfDocument.Open(Pdf(Content(Shifted)));
        doc.RedactText("John", RedactionOptions.Default with { Width = width, EvenOutLetterShifts = even });
        Occurrences(Written(doc), "(Re) 7 (m) -4 (em) 3").Should().Be(2);
    }

    [Fact]
    public void EvenedOut_TheTextEndsWhereItDid()
    {
        double End(bool even)
        {
            using var doc = PdfDocument.Open(Pdf(Content(Shifted)));
            doc.RedactText("John", RedactionOptions.Maximum with { EvenOutLetterShifts = even });
            return doc.GetPage(1).Letters.Where(l => l.StartY is > 671 and < 673).Max(l => l.StartX);
        }

        End(true).Should().BeApproximately(End(false), 0.06);
    }

    [Fact]
    public void Unredact_ReportsTheShiftsOfARedactedLine_AndNotAfterMaximum()
    {
        byte[] Redacted(string line, RedactionOptions options)
        {
            using var doc = PdfDocument.Open(Pdf(Content(line)));
            doc.RedactText("John", options);
            return doc.SaveToBytes();
        }

        Spacing(Redacted(Shifted, RedactionOptions.Default)).Should().ContainSingle()
            .Which.Should().Contain("y=672").And.Contain("small shifts");
        Spacing(Redacted(Even, RedactionOptions.Default)).Should().BeEmpty("kerning gives a pair one distance");
        Spacing(Redacted(Shifted, RedactionOptions.Maximum)).Should().BeEmpty();
        Spacing(Pdf(Content(Shifted, ""))).Should().BeEmpty("no text was redacted there");
    }

    [Theory]
    [InlineData("[(Dear ) -500 () -3 -556 () 2 -556 () 5 -556 (, thank)] TJ", 4)]
    [InlineData("(Dear ) Tj [-500 ()] TJ 6 0 Td [-556 ()] TJ 6.67 0 Td [-1112 ()] TJ 13 0 Td (, thank) Tj", 3)]
    [InlineData("[(Dear ) -2168 (, thank)] TJ", 0)]
    [InlineData("[(Dear) -250 -2168 () -250 (thank)] TJ", 0)]
    [InlineData("[(Dear) -250 () -250 (thank)] TJ", 0)]
    [InlineData("[(Dear ) -900 ()] TJ 0 -14 Td [-900 ()] TJ (thank) Tj", 0)]
    public void Unredact_ReportsAGapMadeOfSeveralNumbers(string content, int pieces)
    {
        var found = Spacing(Pdf($"BT /F1 12 Tf 50 700 Td {content} ET"));
        if (pieces == 0) found.Should().BeEmpty();
        else found.Should().ContainSingle().Which.Should().Contain($"{pieces} separate pieces");
    }

    [Fact]
    public void AGapUnderAMark_IsReportedWithTheMark()
    {
        var report = RecoveryScanner.Scan(Pdf(
            "BT /F1 12 Tf 50 700 Td [(Dear ) -500 () -3 -1668 () (, thank you for all of this)] TJ ET 0 g 76 698 29 13 re f"));
        report.AllFindings.Single(f => f.Channel == RecoveryScanner.Channels.Spacing).MarkId.Should().NotBeNull();
    }

    [Fact]
    public void EveryFixtureOfTheFailureMode_IsReported()
    {
        foreach (var variant in Recovery.FailureModeFixtures.VariantsFor("letter-shifts-on-a-redacted-line"))
            Spacing(variant.Build!()).Should().ContainSingle(variant.Name);
    }

    private static List<string> Spacing(byte[] pdf) => RecoveryScanner.Scan(pdf).AllFindings
        .Where(f => f.Channel == RecoveryScanner.Channels.Spacing).Select(f => f.Carrier).ToList();

    private static int Occurrences(string text, string part) => text.Split(part).Length - 1;

    private static string Written(PdfDocument doc)
    {
        using var after = PdfDocument.Open(doc.SaveToBytes());
        return Encoding.Latin1.GetString(after.GetPage(1).GetContentStreamBytes());
    }

    private static byte[] Pdf(string content) => RawPdf.FromObjects([
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
        $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"]);
}
