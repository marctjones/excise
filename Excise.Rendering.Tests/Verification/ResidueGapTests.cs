using Excise.Unredact;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using Excise.Assembly;
using Excise.Core.Document;
using Excise.Redaction;
using Excise.TestSupport.Content;
using Excise.Rendering.Verification;
using Xunit;

namespace Excise.Rendering.Tests.Verification;

/// <summary>#2753: a wide space that the page's layout explains is set apart from the gap a removed word leaves.</summary>
[Trait("Kind", "Unit")]
public sealed class ResidueGapTests
{
    private static readonly string[] Names = ["Quillfeather", "Vandermolen", "Li"];

    private static List<ResidueRecoveryEngine.Recovery> Recover(byte[] pdf)
    {
        var path = Path.Combine(Path.GetTempPath(), $"residue-{Guid.NewGuid():N}.pdf");
        try
        {
            File.WriteAllBytes(path, pdf);
            return ResidueRecoveryEngine.Recover(path, Names, cancellationToken: TestContext.Current.CancellationToken).ToList();
        }
        finally { File.Delete(path); }
    }

    /// <summary>Lines of text at x and y in 12 points, with the size in the text matrix as most producers write it.</summary>
    private static byte[] Page(params (double X, double Y, string Show)[] lines) => ContentStreamFixture.Build(
        "BT /F1 1 Tf " + string.Concat(lines.Select(l => FormattableString.Invariant($"12 0 0 12 {l.X} {l.Y} Tm {l.Show} "))) + "ET");

    [Theory]
    [InlineData("12 0 0 12 72 700 Tm", "1")]
    [InlineData("1 0 0 1 72 700 Tm", "12")]
    public void AWordRemovedByRedaction_IsAGap_WhereverThePageKeepsItsFontSize(string matrix, string size)
    {
        using var doc = PdfDocument.Open(ContentStreamFixture.Build(
            $"BT /F1 {size} Tf {matrix} (Paid to Quillfeather on the first of May) Tj ET"));
        doc.RedactText("Quillfeather", RedactionOptions.Default);

        Recover(doc.SaveToBytes()).Where(r => r.Gap.OrdinarySpace == null)
            .Should().ContainSingle().Which.CandidatesFit.Should().Equal("Quillfeather");
    }

    [Fact]
    public void AWordRemovedWithoutABox_IsAGap()
    {
        // 66.70 points is the width of the name in 12-point Helvetica.
        var gap = Recover(Page((72, 700, "[(Paid to ) -5558 ( on the first of May)] TJ"))).Should().ContainSingle().Subject.Gap;

        gap.OrdinarySpace.Should().BeNull();
        gap.GapWidthPt.Should().BeApproximately(66.7, 0.1);
    }

    [Fact]
    public void WhenTheBlanksWentWithTheWord_TheWordStillFits()
    {
        // The gap is the name, 5113 wide, and a blank of 278 on each side, as a box a little wider than the word leaves it.
        var found = Recover(Page((72, 700, "[(Paid to) -5669 (on the first of May)] TJ"))).Should().ContainSingle().Subject;

        found.CandidatesFit.Should().Equal("Quillfeather");
    }

    [Fact]
    public void ARedactedWordInAColumn_IsAGap()
    {
        // Each row's second cell starts at the same place, as in a table, and a name stood before it.
        using var doc = PdfDocument.Open(Page(
            (72, 700, "(To Quillfeather) Tj"), (180, 700, "(April) Tj"),
            (72, 680, "(To Quillfeather) Tj"), (180, 680, "(May) Tj"),
            (72, 660, "(To Quillfeather by) Tj"), (180, 660, "(June) Tj")));
        doc.RedactText("Quillfeather", RedactionOptions.Default);

        Recover(doc.SaveToBytes()).Where(r => r.Gap.OrdinarySpace == null).Should().HaveCount(3);
    }

    public static TheoryData<string, byte[]> OrdinaryPages() => new()
    {
        { "all words on the line stand this far apart", Page((72, 700, "[(Whoever) -700 (knowingly) -700 (sells) -720 (or) -690 (buys)] TJ")) },
        { "space between columns", Page(
            (72, 700, "(Rent) Tj"), (300, 700, "(per month) Tj"),
            (72, 680, "(Deposit) Tj"), (300, 680, "(once) Tj"),
            (72, 660, "(Heating) Tj"), (300, 660, "(by use) Tj")) },
        { "indent after a number or letter in a list", Page((72, 700, "(4.) Tj"), (108, 700, "(The tenant pays the rent) Tj")) },
        { "dots or a line to write on", Page((72, 700, "(Index) Tj"), (130, 700, "(................ 12) Tj")) },
        { "blank at the edge of a line", Page((72, 700, "( ) Tj"), (108, 700, "(Plaintiff) Tj")) },
        { "tabs", Page((72, 700, "(Print) Tj"), (108, 700, "( ) Tj"), (144, 700, "( ) Tj"), (180, 700, "( ) Tj"), (216, 700, "(No cash) Tj")) },
        { "something else on the page stands in it", Page((72, 700, "(To) Tj"), (120, 702, "(Acme Company) Tj"), (260, 700, "(by hand) Tj")) },
    };

    [Theory]
    [MemberData(nameof(OrdinaryPages))]
    public void ASpaceTheLayoutExplains_IsSetApart(string reason, byte[] pdf)
    {
        var gaps = Recover(pdf);

        gaps.Should().NotBeEmpty("planted: the space is wide enough to be looked at");
        gaps.Should().OnlyContain(r => r.Gap.OrdinarySpace == reason && r.Status == "no-box");
    }

    [Fact]
    public void AHeaderThatRepeats_IsSetApart()
    {
        using var page = PdfDocument.Open(Page((72, 760, "(Lease of the house) Tj"), (400, 760, "(Mill Road) Tj")));
        using var doc = PdfDocumentMerger.Merge([(page, [0]), (page, [0]), (page, [0])]);

        Recover(doc.SaveToBytes()).Should().HaveCount(3).And.OnlyContain(r => r.Status == "no-box");
    }

    /// <summary>#1726: the list of words can be cut to the best, the count and the bits cannot.</summary>
    [Theory]
    [InlineData(0.5, 4, 2)]
    [InlineData(0.05, 1, 0)]
    public void EveryWordThatFitsCounts_WithinTheToleranceAskedFor(double tolerance, int words, double bits)
    {
        // In Helvetica at 12 points "abcd" is 26.02 wide, and swapping letters keeps the width.
        var path = Path.Combine(Path.GetTempPath(), $"residue-{Guid.NewGuid():N}.pdf");
        try
        {
            File.WriteAllBytes(path, Page((72, 700, "[(Paid to ) -2168 ( on the first of May)] TJ")));
            var found = ResidueRecoveryEngine.Recover(path, tolerance > 0.1 ? ["abcd", "dcba", "bacd", "cabd"] : ["abcd", "abcdi"],
                new ResidueRecoveryEngine.Options(ExactTolerancePt: tolerance, MaxCandidates: 1), TestContext.Current.CancellationToken)
                .Should().ContainSingle().Subject;

            found.CandidatesFit.Should().ContainSingle();
            found.WordsFit.Should().Be(words);
            found.ResidualEntropyBits.Should().Be(bits);
        }
        finally { File.Delete(path); }
    }
}
