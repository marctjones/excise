using System.Text;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Redaction;

/// <summary>#2567: finding a term's matches, and redacting them except the ones a reviewer kept.</summary>
public class ReviewedTermRedactionTests
{
    private static readonly RedactionOptions CloseGap = RedactionOptions.Default with { Width = WidthPolicy.CloseGap };

    [Fact]
    public void Find_ListsEveryMatchWithItsPageOrderAndWords_AndChangesNothing()
    {
        using var document = Open(FourteenSmiths());
        var before = SavedPdfLeakScanner.StreamBodies(document.SaveToBytes());

        var found = document.FindTextMatches("Smith", RedactionOptions.Default);

        found.Matches.Should().HaveCount(14);
        found.Matches.Select(m => m.PageNumber).Distinct().Should().Equal(1, 2);
        found.Matches.Where(m => m.PageNumber == 1).Select(m => m.Order).Should().Equal(0, 1, 2, 3, 4, 5, 6);
        found.Matches.Should().OnlyContain(m => m.Text == "Smith" && m.Place == TextMatchPlace.Page && !m.IsHidden && m.Boxes.Count == 1);
        found.Matches[0].Before.Should().EndWith("called ");
        found.Matches[0].After.Should().StartWith(" on day");
        found.UnreadPages.Should().BeEmpty();
        SavedPdfLeakScanner.StreamBodies(document.SaveToBytes()).Should().Equal(before);
    }

    [Fact]
    public void Find_StopsWhenCancelled()
    {
        using var document = Open(FourteenSmiths());
        var cancelled = new CancellationToken(canceled: true);

        var find = () => document.FindTextMatches("Smith", RedactionOptions.Default, null, cancelled);

        find.Should().Throw<OperationCanceledException>();
    }

    [Fact]
    public void KeepingOneOfFourteen_RemovesTheOtherThirteen()
    {
        using var document = Open(FourteenSmiths());
        var keep = document.FindTextMatches("Smith", RedactionOptions.Default).Matches[9];

        var outcome = Redact(document, "Smith", RedactionOptions.Default, keep);

        outcome.Marked.Should().Be(13);
        outcome.Removed.Should().Be(13);
        outcome.LeftPages.Should().Equal(2);
        outcome.FailedPages.Should().BeEmpty();
        outcome.LostPages.Should().BeEmpty();
        outcome.Report.VerifiedRemovals.Should().Be(13);
        outcome.Report.Survived.Should().Be(0);
        var saved = document.SaveToBytes();
        InStreams(saved, "Smith").Should().Be(1);
        using var reopened = PdfDocument.Open(new MemoryStream(saved));
        reopened.GetPage(2).Text.Should().Contain("called Smith on day 10");
        if (MutoolTextOracle.IsAvailable)
            Regex.Count(MutoolTextOracle.ExtractAllPages(saved), "Smith").Should().Be(1, "mutool reads only the kept one");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void KeepingOneOfThreeOnALine_SurvivesTheGapClosing(int kept)
    {
        using var document = Open(Page("BT /F1 12 Tf 72 700 Td (a Smith b Smith c Smith d) Tj ET"));
        var keep = document.FindTextMatches("Smith", CloseGap).Matches[kept];

        var outcome = Redact(document, "Smith", CloseGap, keep);

        outcome.Removed.Should().Be(2);
        outcome.LeftPages.Should().Equal(1);
        outcome.FailedPages.Should().BeEmpty();
        InStreams(document.SaveToBytes(), "Smith").Should().Be(1);
        var after = document.FindTextMatches("Smith", CloseGap).Matches;
        after.Should().ContainSingle();
        after[0].Before.TrimEnd().Should().EndWith(new[] { "a", "b", "c" }[kept]);
    }

    [Fact]
    public void WholeWordsOff_LeeInSleemanLosesOnlyThoseLetters()
    {
        using var document = Open(Page("BT /F1 12 Tf 72 700 Td (Sleeman met Lee) Tj ET"));
        var options = RedactionOptions.Default with { WholeWord = false };
        var found = document.FindTextMatches("Lee", options).Matches;
        found.Should().HaveCount(2);

        Redact(document, "Lee", options, found[1]).Removed.Should().Be(1);

        var text = string.Concat(document.GetPage(1).Letters.Select(l => l.Value).Where(v => !string.IsNullOrWhiteSpace(v)));
        text.Should().Be("SmanmetLee");
        if (MutoolTextOracle.IsAvailable)
            MutoolTextOracle.ExtractAllPages(document.SaveToBytes()).Should().Contain("Lee").And.NotContain("Sleeman");
    }

    [Fact]
    public void NothingKept_WritesTheSameFileAsRedactText()
    {
        using var reviewed = Open(FourteenSmiths());
        using var plain = Open(FourteenSmiths());

        Redact(reviewed, "Smith", RedactionOptions.Default).Removed.Should().Be(14);
        plain.RedactText("Smith", RedactionOptions.Default);

        SavedPdfLeakScanner.StreamBodies(reviewed.SaveToBytes())
            .Should().Equal(SavedPdfLeakScanner.StreamBodies(plain.SaveToBytes()));
    }

    [Fact]
    public void AFieldOnTwoPagesIsOneMatch_AndIsKeptWhole()
    {
        using var document = Open(MultiPageWidgetFixtures.Build(["Smith and Smith", "Smith and Smith"], "Smith and Smith"));
        var found = document.FindTextMatches("Smith", RedactionOptions.Default).Matches;
        found.Should().ContainSingle().Which.Place.Should().Be(TextMatchPlace.FormField);

        var outcome = Redact(document, "Smith", RedactionOptions.Default, found[0]);

        outcome.Marked.Should().Be(0);
        outcome.LeftPages.Should().Equal(1);
        outcome.FailedPages.Should().BeEmpty();
        document.GetAcroForm()!.Fields[0].Value.Should().Be("Smith and Smith");
        document.GetPage(2).Text.Should().Contain("Smith and Smith");
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "Smith and Smith").Should().NotBeEmpty("the saved field keeps its value");
    }

    [Fact]
    public void AKeptMatchDoesNotKeepTheTermInABookmark()
    {
        using var document = Open(FourteenSmiths());
        var keep = document.FindTextMatches("Smith", RedactionOptions.Default).Matches[0];

        Redact(document, "Smith", RedactionOptions.Default, keep);

        PdfOutlineParser.Parse(document).Should().ContainSingle();
        PdfOutlineParser.Parse(document).Should().OnlyContain(item => !item.Title.Contains("Smith"));
    }

    [Fact]
    public void WhatOneTermKeeps_AnotherTermCanRemove()
    {
        using var document = Open(Page("BT /F1 12 Tf 72 700 Td (Jane Smith and Mr Smith) Tj ET"));
        var keepBoth = document.FindTextMatches("Smith", RedactionOptions.Default).Matches;

        var review = ReviewedRedaction.Prepare(document,
        [
            new ReviewedTerm("Smith", RedactionOptions.Default, keepBoth),
            new ReviewedTerm("Jane Smith", RedactionOptions.Default, []),
        ]);
        review.Apply();
        var outcomes = review.Verify();

        outcomes[0].LeftPages.Should().Equal(1);
        outcomes[0].LostPages.Should().Equal(1);
        outcomes[1].Removed.Should().Be(1);
        InStreams(document.SaveToBytes(), "Smith").Should().Be(1);
    }

    [Fact]
    public void SafetyCheck_AMatchLeftOnPurposeIsNoWarning()
    {
        using var document = Open(FourteenSmiths());
        var keep = document.FindTextMatches("Smith", RedactionOptions.Default).Matches[3];
        var review = ReviewedRedaction.Prepare(document, [new ReviewedTerm("Smith", RedactionOptions.Default, [keep])]);
        review.Apply();

        var report = RedactedCopySafetyPolicy.Evaluate(document,
            RedactedCopySafetyRequest.ForAreas([], RedactionOptions.Default) with { Reviewed = review });

        report.ContentVerificationStatus.Should().Be(RedactedContentVerificationStatus.Verified);
        report.RemainingTermCount.Should().Be(0);
        report.ReviewedTerms.Should().ContainSingle().Which.LeftPages.Should().Equal(1);
        report.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void TextOutsideThePageIsFoundAndMarkedHidden()
    {
        using var document = Open(Page("BT /F1 12 Tf 72 700 Td (Smith) Tj 0 200 Td (Smith) Tj ET"));

        var found = document.FindTextMatches("Smith", RedactionOptions.Default).Matches;

        found.Select(m => m.IsHidden).Should().Equal(false, true);
    }

    private static ReviewedTermOutcome Redact(
        PdfDocument document, string term, RedactionOptions options, params FoundTextMatch[] keep)
    {
        var review = ReviewedRedaction.Prepare(document, [new ReviewedTerm(term, options, keep)]);
        review.Apply();
        return review.Verify().Single();
    }

    private static PdfDocument Open(byte[] pdf) => PdfDocument.Open(new MemoryStream(pdf));

    private static int InStreams(byte[] saved, string word) =>
        SavedPdfLeakScanner.StreamBodies(saved).Sum(body => Regex.Matches(body, word).Count);

    private static byte[] FourteenSmiths() => Pages("Smith file", Enumerable.Range(0, 2).Select(page =>
        "BT /F1 12 Tf 72 720 Td " + string.Concat(Enumerable.Range(1, 7)
            .Select(line => $"(Then we called Smith on day {page * 7 + line} about it) Tj 0 -20 Td ")) + "ET").ToArray());

    private static byte[] Page(string content) => Pages(null, content);

    internal static byte[] Pages(string? bookmark, params string[] contents)
    {
        var bodies = new List<string>
        {
            $"<< /Type /Catalog /Pages 2 0 R {(bookmark == null ? "" : "/Outlines 4 0 R")} >>",
            $"<< /Type /Pages /Count {contents.Length} /Kids [{string.Join(" ", contents.Select((_, i) => $"{6 + 2 * i} 0 R"))}] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /Outlines /First 5 0 R /Last 5 0 R /Count 1 >>",
            $"<< /Title ({bookmark ?? "none"}) /Parent 4 0 R /Dest [6 0 R /Fit] >>",
        };
        for (var i = 0; i < contents.Length; i++)
        {
            bodies.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents {7 + 2 * i} 0 R " +
                       "/Resources << /Font << /F1 3 0 R /F2 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >> >> >> >>");
            bodies.Add($"<< /Length {contents[i].Length} >>\nstream\n{contents[i]}\nendstream");
        }

        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < bodies.Count; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{bodies[i]}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append($"xref\n0 {bodies.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {bodies.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(pdf.ToString());
    }
}
