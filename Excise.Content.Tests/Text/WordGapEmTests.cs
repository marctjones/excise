using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Redaction;
using Excise.TestSupport;
using Excise.TestSupport.Content;
using AwesomeAssertions;
using Xunit;

namespace Excise.Content.Tests.Text;

/// <summary>
/// #2242: joined page text breaks words where MuPDF and poppler do on the
/// producer shapes in <see cref="WordGapFixtures"/>. The expected words are the
/// references' reading; <c>WordGapOracleTests</c> (Excise.Rendering.Tests)
/// re-derives them from mutool and pdftotext on the same bytes.
/// </summary>
public class WordGapEmTests
{
    public static TheoryData<string> Fixtures()
    {
        var data = new TheoryData<string>();
        foreach (var f in WordGapFixtures.All) data.Add(f.Name);
        return data;
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void PageText_BreaksWordsWhereTheReferencesDo(string name)
    {
        var fixture = WordGapFixtures.All.Single(f => f.Name == name);
        using var doc = PdfDocument.Open(fixture.Build());

        var words = doc.GetPage(1).Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        words.Should().Equal(fixture.Words);
        doc.GetPage(1).GetWords().Select(w => MatchingNormalization.Fold(w.Text)).Should().Equal(fixture.Words, "word lists follow the same rule");
    }

    [Fact]
    public void RedactText_NegativeFontSize_RemovesTheWord_KeepsItsNeighbours()
    {
        // The walker's BaselineAngle now carries the sign of Tfs (#2242); the
        // redaction matcher reads its line frames from it (#2011). A word on a
        // -9 Tf line under a flipped Tm must still be found and removed.
        var fixture = WordGapFixtures.All.Single(f => f.Name == "negative-font-size");
        var input = fixture.Build();
        SavedPdfLeakScanner.FindTerm(input, "only").Should().NotBeEmpty(
            "input-side control: the scanner reads the word in the input");

        using var doc = PdfDocument.Open(input);
        doc.RedactText("only", RedactionOptions.Default with { DrawBox = false })
            .VerifiedRemovals.Should().Be(1);
        var saved = doc.SaveToBytes();

        SavedPdfLeakScanner.FindTerm(saved, "only").Should().BeEmpty(
            "the redacted word must be gone from every carrier in the saved file");
        using var reopened = PdfDocument.Open(saved);
        var letters = string.Concat(reopened.GetPage(1).Letters.Select(l => l.Value));
        letters.Should().Contain("Simultaneously").And.Contain("exercises");
    }

    [Fact]
    public void Letters_KeepTheRawLigatureCodePoint()
    {
        // Joined text spells the ligature out; letters do not, because glyph
        // removal pairs operator bytes with letters one to one (LatinLigatures).
        var fixture = WordGapFixtures.All.Single(f => f.Name == "fi-ligature");
        using var doc = PdfDocument.Open(fixture.Build());

        doc.GetPage(1).Letters.Select(l => l.Value).Should().Contain("ﬁ");
    }
}
