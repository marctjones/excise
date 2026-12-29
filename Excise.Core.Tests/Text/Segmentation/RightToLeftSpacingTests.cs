using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Text;
using Xunit;

namespace Excise.Core.Tests.Text.Segmentation;

/// <summary>
/// #2607: spaces and punctuation in a line that runs right to left. LaTeX draws no space
/// glyphs, LibreOffice draws the commas its Hebrew font lacks after the rest of the line, and
/// Typst starts a line with the full stop at its left end.
/// </summary>
public class RightToLeftSpacingTests
{
    private const double Size = 10;

    /// <summary>Glyphs in the order given, each 5 wide with its left edge at x.</summary>
    private static List<Letter> Glyphs(params (string Text, double X)[] glyphs) =>
        glyphs.Select(g => new Letter(g.Text, new PdfRectangle(g.X, 700, g.X + 5, 710), Size, "F1", g.X, 700, 5, 0)).ToList();

    private static string Text(List<Letter> letters) =>
        TextSelectionEngine.JoinText(ActualTextReading.Read(letters), WhitespaceMode.LineFaithful).Trim();

    private static int Matches(List<Letter> letters, string term) =>
        PageTermSearch.FindTextMatches(letters, term, new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact)).Count;

    /// <summary>"אב גד" with a gap of 3 and no space glyph.</summary>
    private static List<Letter> TwoWords() => Glyphs(("א", 100), ("ב", 95), ("ג", 87), ("ד", 82));

    [Fact]
    public void TwoWordsSetApartWithoutASpaceGlyph_AreTwoWords()
    {
        Text(TwoWords()).Should().Be("אב גד");
        TextExtractor.BuildWords(TwoWords()).Select(w => w.Text).Should().Equal("אב", "גד");
        Matches(TwoWords(), "אב גד").Should().Be(1, "the gap lies to the left of the letter before it");
        Matches(TwoWords(), "אבגד").Should().Be(1, "what matched before still matches");
    }

    [Fact]
    public void LettersThatTouch_AreOneWord()
    {
        var letters = Glyphs(("א", 100), ("ב", 95), ("ג", 90), ("ד", 85));

        Text(letters).Should().Be("אבגד");
        TextExtractor.BuildWords(letters).Should().ContainSingle();
        Matches(letters, "אב גד").Should().Be(0);
    }

    [Theory]
    [InlineData(87, "אב, גד")]
    [InlineData(90, "אב,גד")]
    public void TheSpaceAfterAComma_IsReadFromTheGapToItsLeft(double nextLetter, string expected)
    {
        // The comma is at 90, right against the word before it.
        var letters = Glyphs(("א", 100), ("ב", 95), (",", 90), ("ג", nextLetter - 5), ("ד", nextLetter - 10));

        Text(letters).Should().Be(expected);
        Matches(letters, expected).Should().Be(1);
    }

    [Theory]
    [InlineData(3, "אב 194 גד")]
    [InlineData(0, "אב194גד")]
    public void ANumberInTheLine_IsMeasuredFromItsOwnEdges(double gap, string expected)
    {
        // The digits run left to right between the words.
        var right = 95 - gap;
        var letters = Glyphs(("א", 100), ("ב", 95), ("1", right - 15), ("9", right - 10), ("4", right - 5),
            ("ג", right - 20 - gap), ("ד", right - 25 - gap));

        Text(letters).Should().Be(expected);
        Matches(letters, expected).Should().Be(1);
    }

    [Fact]
    public void ACommaDrawnAfterTheLine_IsReadWhereItStands()
    {
        // LibreOffice: "אב, גד." with a space glyph, then the full stop and the comma.
        var letters = Glyphs(("א", 100), ("ב", 95), (" ", 85), ("ג", 80), ("ד", 75), (".", 70), (",", 90));

        Text(letters).Should().Be("אב, גד.");
        var match = PageTermSearch.FindTextMatches(letters, "אב, גד", new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact))
            .Should().ContainSingle().Subject;
        match.Should().Contain(letters[6]).And.NotContain(letters[5], "the full stop is not part of the term");
        Matches(letters, "אב גד").Should().Be(1, "the order in the file is searched too");
    }

    [Fact]
    public void AFullStopDrawnBeforeTheLine_IsReadAtItsEnd()
    {
        Text(Glyphs((".", 85), ("א", 100), ("ב", 95), ("ג", 90))).Should().Be("אבג.");
        Text(Glyphs(("•", 120), (".", 85), ("א", 100), ("ב", 95), ("ג", 90))).Should().StartWith("•").And.EndWith("אבג.");
    }

    [Fact]
    public void MarksThatFitNowhere_StayWhereTheFileHasThem()
    {
        var apart = Glyphs(("א", 100), ("ב", 95), ("ג", 90), ("*", 200));
        ActualTextReading.Of(apart).Should().BeNull();

        var withLatin = Glyphs(("א", 100), ("ב", 95), ("ג", 85), ("x", 60), (",", 90));
        ActualTextReading.Of(withLatin).Should().BeNull("a line with left-to-right letters is left alone");
    }
}
