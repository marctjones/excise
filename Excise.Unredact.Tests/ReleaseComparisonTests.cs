using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Redaction;
using Excise.TestSupport.Redaction.Recovery;
using Xunit;
using static Excise.TestSupport.Redaction.Recovery.ReleasePairFixture;

namespace Excise.Unredact.Tests;

/// <summary>Two releases of one document, redacted differently: what the one hides and the other still has. All made up.</summary>
public class ReleaseComparisonTests
{
    private static readonly string[] Unredacted = Memo.Select(line => line.Replace("{1:", "").Replace("{2:", "").Replace("}", "")).ToArray();

    [Theory]
    [InlineData(nameof(HidingStyle.Box), nameof(HidingStyle.Box))]
    [InlineData(nameof(HidingStyle.Hole), nameof(HidingStyle.Hole))]
    [InlineData(nameof(HidingStyle.Label), nameof(HidingStyle.Label))]
    [InlineData(nameof(HidingStyle.Box), nameof(HidingStyle.Label))]
    [InlineData(nameof(HidingStyle.Hole), nameof(HidingStyle.Box))]
    public void ReadsWhatTheOtherReleaseStillHas_InBothDirections(string style, string otherStyle)
    {
        var first = Pdf(Page(Memo, 1, Enum.Parse<HidingStyle>(style)));
        var second = Pdf(Page(Memo, 2, Enum.Parse<HidingStyle>(otherStyle)));

        Read(Compare(first, second)).Should().Equal("Harper Lindqvist", "Port Ellery");
        Read(Compare(second, first)).Should().Equal("Olena Marsh");
    }

    [Fact]
    public void TheTextStandsWhereItWasRemoved()
    {
        var comparison = Compare(Pdf(Page(Memo, 1)), Pdf(Page(Memo, 2, shiftX: 9, shiftY: -14)));

        using var document = PdfDocument.Open(Pdf(Page(Unredacted, 0)));
        var word = document.GetPage(1).GetWords().Single(w => w.Text == "Harper").BoundingBox;
        var found = comparison.Findings[0].Rect;
        found.Left.Should().BeApproximately(word.Left, 0.5);
        found.Bottom.Should().BeApproximately(word.Bottom, 0.5);
    }

    [Theory]
    [InlineData(9, -14, 1)]
    [InlineData(0, 0, 0.94)]
    [InlineData(18, 22, 0.97)]
    public void AShiftedOrResizedPageStillMatches(double shiftX, double shiftY, double scale)
    {
        var comparison = Compare(
            Pdf(Page(Memo, 1)), Pdf(Page(Memo, 2, shiftX: shiftX, shiftY: shiftY, scale: scale)));

        Read(comparison).Should().Equal("Harper Lindqvist", "Port Ellery");
    }

    [Fact]
    public void StampsAndDrawingOrderDontMatter()
    {
        var comparison = Compare(
            Pdf(Page(Memo, 1, stamp: "Release A-0001")),
            Pdf(Page(Memo, 2, stamp: "Second release 77", lastLineFirst: true)));

        Read(comparison).Should().BeEquivalentTo("Harper Lindqvist", "Port Ellery");
        comparison.Findings.Should().OnlyContain(finding => finding.IsRead);
    }

    [Fact]
    public void AnAddedPageDoesntMisleadIt()
    {
        string[] cover = ["Cover note for the second release of these records, sent on request."];
        var comparison = Compare(Pdf(Page(Memo, 1)), Pdf(Page(cover, 2), Page(Memo, 2)));

        Read(comparison).Should().Equal("Harper Lindqvist", "Port Ellery");
        comparison.Findings.Should().OnlyContain(finding => finding.PageNumber == 1 && finding.OtherPageNumber == 2);
    }

    [Fact]
    public void ReadsTheTextOfSeveralLines()
    {
        string[] lines = [.. Memo[..2], "He gave the number {1:4471 and then}", "{1:repeated it to the} clerk at the desk.", .. Memo[5..]];
        var comparison = Compare(Pdf(Page(lines, 1)), Pdf(Page(lines, 2)));

        Read(comparison).Should().Equal("4471 and then", "repeated it to the");
    }

    [Fact]
    public void WorksOnFilesThatExciseRedacted()
    {
        Read(Compare(Redacted("Harper Lindqvist"), Redacted("Olena Marsh"))).Should().Equal("Harper Lindqvist");
        Read(Compare(Redacted("Olena Marsh"), Redacted("Harper Lindqvist"))).Should().Equal("Olena Marsh");

        static byte[] Redacted(string term)
        {
            using var document = PdfDocument.Open(Pdf(Page(Unredacted, 0)));
            document.RedactText(term, new RedactionOptions());
            return document.SaveToBytes();
        }
    }

    [Fact]
    public void NothingIsReported_WhenBothHideTheSame()
    {
        var comparison = Compare(Pdf(Page(Memo, 1)), Pdf(Page(Memo, 1, HidingStyle.Label, stamp: "Release B-0001")));

        comparison.Findings.Should().BeEmpty();
        comparison.PagesCompared.Should().Be(1);
    }

    [Fact]
    public void NothingIsReported_ForTheSameFileTwice()
    {
        var file = Pdf(Page(Memo, 1));

        Compare(file, file).Findings.Should().BeEmpty();
    }

    [Fact]
    public void NothingIsReported_ForDifferentDocuments_AndThePageIsListed()
    {
        string[] letter =
        [
            "MEMORANDUM ON THE LIBRARY ROOF",
            "Rain came through the reading room ceiling again last night, near the maps.",
            "The builder, Tomas Verhoeven, wants to replace the slates before winter.",
            "He thinks that patching the lead would only hold for another season.",
            "Volunteers moved forty boxes of newspapers to the upper floor by hand.",
        ];
        var comparison = Compare(Pdf(Page(Memo, 1)), Pdf(Page(letter, 2)));

        comparison.Findings.Should().BeEmpty();
        comparison.PagesCompared.Should().Be(0);
        comparison.NotCompared.Should().ContainSingle().Which.PageNumber.Should().Be(1);
    }

    [Theory]
    [InlineData(nameof(HidingStyle.Box), HiddenPlace.Mark)]
    [InlineData(nameof(HidingStyle.Label), HiddenPlace.Gap)]
    [InlineData(nameof(HidingStyle.Hole), HiddenPlace.Gap)]
    [InlineData(nameof(HidingStyle.ClosedUp), HiddenPlace.Blank)]
    public void WithOtherLineBreaks_TheOrderOfTheWordsGivesGuesses(string style, object place)
    {
        var comparison = Compare(Pdf(Page(Memo, 1, Enum.Parse<HidingStyle>(style))), Pdf(Page(Rewrapped, 0)));

        comparison.NotCompared.Should().BeEmpty();
        comparison.Findings.Select(finding => finding.Text).Should().Equal("Harper Lindqvist,", "Port Ellery");
        comparison.Findings.Should().OnlyContain(finding => !finding.IsRead);
        comparison.Findings[0].Place.Should().Be((HiddenPlace)place);
    }

    [Fact]
    public void WithOtherLineBreaks_TextThatMovedToTheNextPageIsFound()
    {
        var comparison = Compare(Pdf(Page(Memo, 1)), Pdf(Page(Rewrapped[..5], 0), Page(Rewrapped[5..], 0)));

        comparison.Findings.Select(finding => (finding.Text, finding.OtherPageNumber))
            .Should().Equal(("Harper Lindqvist,", 1), ("Port Ellery", 2));
    }

    [Fact]
    public void AGapThatWasClosedUp_IsAGuess_ThoughTheRestOfTheLineMoved()
    {
        var comparison = Compare(Pdf(Page(Memo, 1, HidingStyle.ClosedUp)), Pdf(Page(Memo, 0)));

        comparison.Findings.Should().HaveCount(2).And.OnlyContain(finding => !finding.IsRead);
        comparison.Findings[0].Text.Should().StartWith("Harper Lindqvist");
        comparison.Findings[1].Text.Should().Be("Port Ellery");
    }

    [Fact]
    public void WithOtherLineBreaks_NothingIsReported_WhenNothingIsHidden()
    {
        Compare(Pdf(Page(Unredacted, 0)), Pdf(Page(Rewrapped, 0))).Findings.Should().BeEmpty();
    }

    [Fact]
    public void WithOtherLineBreaks_ATextOnAnotherSubjectIsNotCompared()
    {
        string[] other = [.. Unredacted[..2], .. Enumerable.Repeat("Quite another matter was the leaking roof of the library by the park.", 5)];

        Compare(Pdf(Page(Memo, 1)), Pdf(Page(other, 0, shiftX: 3))).Findings.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1.5, -0.5)]
    [InlineData(-2, 1)]
    public void ScansWithSearchableText_GiveGuesses_ThoughTurnedAndMisread(double turn, double otherTurn)
    {
        var first = Pdf(Scan(Memo, 1, turn, misreadEvery: 9, misreadFrom: 2));
        var second = Pdf(Scan(Memo, 2, otherTurn, misreadEvery: 11, misreadFrom: 5));

        var comparison = Compare(first, second);
        comparison.Findings.Select(finding => finding.Text).Should().Equal("Harper Lindqvist,", "Port Ellery");
        comparison.Findings.Should().OnlyContain(finding => !finding.IsRead && finding.Place == HiddenPlace.Gap);
        Compare(second, first).Findings.Select(finding => finding.Text).Should().Equal("Olena Marsh");
    }

    [Fact]
    public void AScanOfAPageThatTheOtherFileHasAsText_GivesGuesses()
    {
        var scan = Pdf(Scan(Memo, 1, turn: 1, misreadEvery: 9));
        var text = Pdf(Page(Memo, 2));

        Compare(scan, text).Findings.Should().OnlyContain(finding => !finding.IsRead)
            .And.Subject.Select(finding => finding.Text).Should().Equal("Harper Lindqvist,", "Port Ellery");
        var other = Compare(text, scan).Findings.Should().ContainSingle().Subject;
        other.Text.Should().Be("Olena Marsh");
        other.Place.Should().Be(HiddenPlace.Mark);
        other.IsRead.Should().BeFalse();
    }

    /// <summary>Tesseract reads a black box as "MM" or "HEE", wide letters that fill it.</summary>
    [Fact]
    public void ABoxThatWasReadAsLetters_IsStillAPlaceWithHiddenText()
    {
        string[] withBox = [.. Memo[..2], Memo[2].Replace("{1:Harper Lindqvist}", "HMMEEMMM"), .. Memo[3..].Select(line => line.Replace("{1:", "").Replace("}", "").Replace("{2:", ""))];
        var box = Pdf(Scan(withBox, 0));
        var whole = Pdf(Scan([.. withBox[..2], Memo[2].Replace("{1:", "").Replace("}", ""), .. withBox[3..]], 0));

        // The box is as wide as the name, so the words after it stand in the same place.
        Compare(box, whole).Findings.Should().OnlyContain(finding => !finding.IsRead);
        Compare(whole, box).Findings.Should().BeEmpty();
    }

    private static readonly string[] Ledger =
    [
        "Vera Lundgren signed the second ledger before the auditors arrived.",
        "Three crates left the warehouse that night without any papers.",
        "Nobody told the insurers until the following Thursday morning.",
    ];

    private const string CourtHeader = "Case 22-0833 Document 102 Entered Docket Office Page";

    private static string[] Hidden(IEnumerable<string> lines) => [.. lines.Select(line => $"{{1:{line}}}")];

    private static string[] Shown(IEnumerable<string> lines) => [.. lines.Select(line => line.Replace("{1:", "").Replace("{2:", "").Replace("}", ""))];

    [Fact]
    public void ALongPassageAtTheTopOfAScan_IsReportedLineByLine()
    {
        string[] lines = [.. Hidden(Ledger), .. Shown(Memo)];
        var comparison = Compare(Pdf(Scan(lines, 1, 0.8, misreadEvery: 9)), Pdf(Scan(lines, 2, -0.4)));

        comparison.Findings.Select(finding => finding.Text).Should().Equal(Ledger);
        comparison.Findings.Should().OnlyContain(finding => !finding.IsRead);
        comparison.PagesCompared.Should().Be(1);
    }

    /// <summary>The edges of a box are read as letters, so the words around the passage don't match.</summary>
    [Fact]
    public void StrayLettersInALongPassage_DoNotHideIt()
    {
        string[] here = [.. Shown(Memo[..4]), "Ir {1:Lundgren signed the second ledger before the auditors} lj", .. Hidden(Ledger[1..]), .. Shown(Memo[4..])];
        string[] there = [.. Shown(Memo[..4]), .. Ledger, .. Shown(Memo[4..])];

        Compare(Pdf(Scan(here, 1)), Pdf(Scan(there, 2))).Findings.Select(finding => finding.Text)
            .Should().Contain(Ledger[1..]).And.Contain(text => text.Contains("signed the second ledger"));
    }

    [Fact]
    public void APageWithOnlyItsHeaderLeft_IsReported_WhenAnotherPageShowsThatItIsTheSameDocument()
    {
        var first = Pdf(Scan(Memo, 1, stamp: CourtHeader), Scan(Hidden(Ledger), 1, stamp: CourtHeader));
        var second = Pdf(Scan(Memo, 2, stamp: CourtHeader), Scan(Ledger, 2, stamp: CourtHeader));

        var comparison = Compare(first, second);
        comparison.Findings.Where(finding => finding.PageNumber == 2).Select(finding => finding.Text).Should().Equal(Ledger);
        comparison.Findings[^1].Doubts.Should().Contain("only the header and footer of the two pages match");
    }

    [Fact]
    public void APageWithOnlyItsHeaderLeft_IsNotCompared_WhenNothingElseMatches()
    {
        var comparison = Compare(Pdf(Scan(Hidden(Ledger), 1, stamp: CourtHeader)), Pdf(Scan(Ledger, 2, stamp: CourtHeader)));

        comparison.Findings.Should().BeEmpty();
        comparison.PagesCompared.Should().Be(0);
        comparison.NotCompared.Should().ContainSingle().Which.Reason.Should().Be("only the header and footer of the two pages match");
    }

    [Fact]
    public void ALongPassageThatIsReadTooDifferently_IsNotCountedAsCompared()
    {
        // Every third word is read as something else, so nobody can tell what is hidden and what is misread.
        string[] here = [.. Shown(Memo), .. Ledger.Select(line => string.Join(' ', line.Split(' ').Select((word, i) => i % 3 == 0 ? new string('q', word.Length) : $"{{1:{word}}}")))];
        var comparison = Compare(Pdf(Scan(here, 1)), Pdf(Scan([.. Shown(Memo), .. Ledger], 2)));

        comparison.PagesCompared.Should().Be(0);
        comparison.NotCompared.Should().ContainSingle().Which.Reason.Should().Contain("could not be placed");
    }

    /// <summary>Each release got its own declassification stamp, in another place.</summary>
    [Fact]
    public void AStampThatStandsElsewhereOnTheOtherScan_IsNotHiddenText()
    {
        const string Stamp = "ALL INFORMATION CONTAINED HEREIN UNCLASSIFIED EXCEPT WHERE SHOWN OTHERWISE";
        string[] blank = [" ", " ", " "];
        var comparison = Compare(
            Pdf(Scan([.. Shown(Memo), .. blank, Stamp], 1)), Pdf(Scan([.. Shown(Memo), Stamp], 2)));

        comparison.Findings.Should().BeEmpty();
        comparison.PagesCompared.Should().Be(1);
    }

    [Fact]
    public void ALongPassageMissingWithOtherLineBreaks_IsNotCountedAsCompared()
    {
        string[] here = [.. Shown(Memo[..4]), "An unrelated remark stands here.", .. Shown(Memo[4..])];
        string[] there = [.. Shown(Memo[..4]).SelectMany(Halves), .. Ledger, .. Shown(Memo[4..]).SelectMany(Halves)];
        var comparison = Compare(Pdf(Page(here, 1)), Pdf(Page(there, 2)));

        comparison.PagesCompared.Should().Be(0);
        comparison.NotCompared.Should().ContainSingle().Which.Reason.Should().Contain("could not be placed");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALongPassageAtTheEdgeOfAPageWithOtherLineBreaks_IsNotCountedAsCompared(bool atTheTop)
    {
        var rest = Shown(Memo).SelectMany(Halves);
        string[] there = atTheTop ? [.. Ledger, .. rest] : [.. rest, .. Ledger];
        var comparison = Compare(Pdf(Page([.. Shown(Memo)], 1)), Pdf(Page(there, 2)));

        comparison.PagesCompared.Should().Be(0);
        comparison.NotCompared.Should().ContainSingle().Which.Reason.Should().Contain("could not be placed");
    }

    [Fact]
    public void WithOtherLineBreaks_ALongPassageOnTheNextPage_IsNotMissing()
    {
        string[] there = [.. Shown(Memo).SelectMany(Halves), .. Ledger];
        var comparison = Compare(Pdf(Page([.. Shown(Memo)], 1), Page([.. Ledger], 1)), Pdf(Page(there, 2)));

        comparison.NotCompared.Should().NotContain(page => page.PageNumber == 1);
    }

    private static IEnumerable<string> Halves(string line) => [line[..line.IndexOf(' ', line.Length / 2)], line[(line.IndexOf(' ', line.Length / 2) + 1)..]];

    [Fact]
    public void TwoScansOfOnePage_GiveNothing_WhenBothHideTheSame()
    {
        var comparison = Compare(
            Pdf(Scan(Memo, 1, 1.2, misreadEvery: 8)), Pdf(Scan(Memo, 1, -0.8, misreadEvery: 7, misreadFrom: 3)));

        comparison.Findings.Should().BeEmpty();
        comparison.PagesCompared.Should().Be(1);
    }

    [Fact]
    public void ScansOfDifferentPages_AreNotCompared()
    {
        string[] letter =
        [
            "MEMORANDUM ON THE LIBRARY ROOF",
            "Rain came through the reading room ceiling again last night, near the maps.",
            "The first witness, a builder, wants to replace the slates before winter.",
            "He thinks that patching the lead would only hold for another season.",
        ];
        var comparison = Compare(Pdf(Scan(Memo, 1)), Pdf(Scan(letter, 2)));

        comparison.Findings.Should().BeEmpty();
        comparison.PagesCompared.Should().Be(0);
    }

    [Fact]
    public void ScansOfTwoFilledCopiesOfOneForm_GiveGuessesOnly()
    {
        var comparison = Compare(
            Pdf(Scan([.. Form("{1:Harper Lindqvist}", "4471")], 1)), Pdf(Scan([.. Form("Marek Oyelaran", "9026")], 0)));

        comparison.Findings.Should().OnlyContain(finding => !finding.IsRead);
    }

    [Theory]
    [InlineData("harbour", "harhour", true)]
    [InlineData("contract.", "contract", true)]
    [InlineData("Marsh", "March", true)]
    [InlineData("4471", "4477", false)]
    [InlineData("his", "her", false)]
    [InlineData("Lindqvist", "Oyelaran", false)]
    public void ReadingsOfOneWord_MayDifferInAFewLetters(string word, string other, bool isSimilar)
    {
        ReleaseScan.IsSimilar(word, other).Should().Be(isSimilar);
    }

    /// <summary>The same form about two people: the name in the one is not the name that the other hides.</summary>
    [Fact]
    public void TwoFilledCopiesOfOneForm_GiveGuessesOnly()
    {
        var comparison = Compare(Pdf(Page(Form("{1:Harper Lindqvist}", "4471"), 1)), Pdf(Page(Form("Marek Oyelaran", "9026"), 0)));

        comparison.Findings.Should().NotBeEmpty();
        comparison.Findings.Should().OnlyContain(finding => !finding.IsRead);
        comparison.Findings[0].Doubts.Should().Contain("the two pages also differ in other places");
    }

    [Fact]
    public void AFormLeftEmpty_IsNotARedaction()
    {
        string[] Lines(int hidden) => [.. Memo[4..].Select(line => line.Replace("{1:", "").Replace("}", "")),
            $"Name          {{{hidden}:Marek Oyelaran}}            Date of birth and place"];
        var comparison = Compare(Pdf(Page(Lines(1), 1, HidingStyle.Hole)), Pdf(Page(Lines(1), 2)));

        comparison.Findings.Should().ContainSingle().Which.Doubts.Should().Contain("nothing shows that text was removed here");
    }

    /// <summary>A name on another page differs, so these are two letters from one template.</summary>
    [Fact]
    public void DifferencesOnAnotherPage_MakeEveryFindingAGuess()
    {
        var comparison = Compare(
            Pdf(Page(Form("Harper Lindqvist", "4471"), 0), Page(Memo, 1)),
            Pdf(Page(Form("Marek Oyelaran", "9026"), 0), Page(Memo, 2)));

        comparison.Findings.Should().NotBeEmpty().And.OnlyContain(finding => !finding.IsRead);
    }

    [Fact]
    public void WithoutTheSameWordsAfterIt_TheTextIsAGuess()
    {
        string[] ending = [.. Memo[..2], .. Memo[5..], "The minutes were signed by {1:Harper Lindqvist}"];
        var comparison = Compare(Pdf(Page(ending, 1)), Pdf(Page(ending, 2)));

        comparison.Findings.Should().ContainSingle().Which.Doubts.Should().Equal("the words after it don't match");
    }

    [Fact]
    public void AnAddedParagraph_IsAGuess()
    {
        string[] longer = [.. Unredacted, "An added closing sentence about the next meeting."];
        var comparison = Compare(Pdf(Page(Unredacted, 0)), Pdf(Page(longer, 0)));

        comparison.Findings.Should().NotBeEmpty().And.OnlyContain(finding => !finding.IsRead && finding.Place == HiddenPlace.Blank);
    }

    [Fact]
    public void TheReportCountsBoxesAndGapsAsMarks()
    {
        foreach (var style in new[] { HidingStyle.Box, HidingStyle.Hole })
        {
            var builder = new RecoveryReportBuilder();
            var file = Pdf(Page(Memo, 1, style));
            using var document = PdfDocument.Open(file);
            builder.AddMarks(RedactionMarkDetector.Detect(document));
            Compare(file, Pdf(Page(Memo, 2))).AddTo(builder);
            var report = builder.Build();

            report.MarkCount.Should().Be(2);
            report.MarksRecovered.Should().Be(2);
            report.AllFindings.Should().OnlyContain(finding => finding.Channel == ReleaseComparison.Channel && finding.MarkId != null);
            RecoveryFindingClassifier.HasLeftBehindText(report).Should().BeTrue();
        }
    }

    /// <summary>The memo with other line breaks, and nothing hidden.</summary>
    private static readonly string[] Rewrapped =
    [
        "MEMORANDUM ON THE HARBOUR CONTRACT", "The committee met on Tuesday to hear",
        "evidence about the harbour contract. The first witness, Harper Lindqvist,",
        "described how the tender was opened. She said that Olena Marsh had",
        "asked for the sealed envelopes twice. Both of them were seen in",
        "Port Ellery during the second week of March. No other member of the",
        "board raised a concern at the time. The chair thanked everyone and closed",
        "the meeting shortly after noon. A further hearing is planned once the",
        "accounts have been examined.",
    ];

    private static string[] Form(string name, string number) =>
    [
        "APPLICATION FOR A BERTH IN THE INNER HARBOUR",
        $"Applicant {name} asks for a berth from the first of April.",
        $"File number {number} was given to this application by the office.",
        "The applicant has read the rules of the harbour and agrees to them.",
        "Fees are due in advance and are not returned if the berth stays empty.",
        "The office answers every application in writing within thirty days.",
    ];

    private static IEnumerable<string> Read(ReleaseComparison comparison) =>
        comparison.Findings.Where(finding => finding.IsRead).Select(finding => finding.Text);

    private static ReleaseComparison Compare(byte[] file, byte[] otherFile)
    {
        using var document = PdfDocument.Open(file);
        using var other = PdfDocument.Open(otherFile);
        return ReleaseComparison.Compare(document, other);
    }
}
