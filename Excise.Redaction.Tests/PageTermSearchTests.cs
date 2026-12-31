using AwesomeAssertions;
using Excise.Content.Text;
using Excise.Content.Text.Search;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Excise.TestSupport.Content;
using Excise.TestSupport.Fixtures;

namespace Excise.Redaction.Tests;

/// <summary>The line model, the text searched on it and the search, from letters alone.</summary>
public class PageTermSearchTests
{
    /// <summary>One glyph per character, 7 wide in 12 pt; a space moves the pen and draws nothing.</summary>
    private static IEnumerable<Letter> Line(string text, double x, double y) => text
        .Select((c, i) => new Letter(
            c.ToString(), new PdfRectangle(x + i * 7, y, x + (i + 1) * 7, y + 12), 12, "F", x + i * 7, y, 7, c))
        .Where(l => l.Value != " ");

    private static List<Letter> Page(params IEnumerable<Letter>[] lines) => lines.SelectMany(l => l).ToList();

    private static string Read(IEnumerable<Letter> letters) => string.Concat(letters.Select(l => l.Value));

    private static string TextOf(List<Letter> page, LineEnds lineEnds)
    {
        var lines = new PageLines(page);
        return PageSearchText.Of(lines, lines.StreamOrder, lineEnds).Text;
    }

    [Fact]
    public void TheNextLineOfABlock_IsJoinedByASpace_AndAnotherColumnIsNot()
    {
        var page = Page(Line("signed by", 100, 700), Line("John Doe", 100, 686), Line("Witness", 300, 700));

        TextOf(page, LineEnds.AsDrawn).Should().Be("signed by John DoeWitness");
        TextOf(page, LineEnds.AllJoined).Should().Be("signed by John Doe Witness");
    }

    [Fact]
    public void AWordSplitByALineEndHyphen_ReadsWholeOnlyWhereItGoesOnInTheNextLine()
    {
        var page = Page(Line("Ander-", 100, 700), Line("son", 100, 686));
        var columns = Page(Line("Ander-", 100, 500), Line("son", 300, 700));

        TextOf(page, LineEnds.AsDrawn).Should().Be("Ander-son");
        TextOf(page, LineEnds.WordsJoined).Should().Be("Anderson");
        TextOf(page, LineEnds.AllJoined).Should().Be("Anderson");
        TextOf(columns, LineEnds.WordsJoined).Should().Be("Ander-son");
        TextOf(columns, LineEnds.AllJoined).Should().Be("Anderson");
        TextOf(columns, LineEnds.AllJoinedWithHyphens).Should().Be("Ander-son");
    }

    /// <summary>
    /// A page can set the font size to 1, or to 220, and scale it with the text matrix. Small capitals between large ones
    /// are on their line all the same, and the next line is another one. mutool reads what is left.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(220)]
    public void APhrase_IsFoundAndRedacted_WhateverSizeTheFontIsSetTo(double fontSize)
    {
        string At(double size, double x, double y, string text) =>
            FormattableString.Invariant($"{size / fontSize:0.######} 0 0 {size / fontSize:0.######} {x} {y} Tm ({text}) Tj ");
        var pdf = ContentStreamFixture.Build(FormattableString.Invariant($"BT /F1 {fontSize} Tf ")
            + At(10, 120, 700, "M") + At(7.6, 128.9, 700, "OUNTAIN") + At(10, 170, 700, "V") + At(7.6, 177.2, 700, "ALLEY")
            + At(10, 72, 600, "They wrote about the Mountain") + At(10, 72, 588, "Valley pipeline") + "ET");
        using var document = PdfDocument.Open(pdf);

        new PageFind(document.GetPage(1).Letters)
            .Find(new TermQuery("Mountain Valley", new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact))).Should().HaveCount(2);
        document.RedactText("Mountain Valley", RedactionOptions.Default).VerifiedRemovals.Should().Be(2);

        var saved = document.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, "Mountain").Should().BeEmpty();
        Assert.SkipUnless(MutoolTextOracle.IsAvailable, "mutool not installed");
        MutoolTextOracle.ExtractAllPages(saved).Should().NotContainEquivalentOf("valley").And.Contain("pipeline");
    }

    [Theory]
    [InlineData("Anderson", false, "Ander-,son")]
    [InlineData("Anderson", true, "Ander-,son")]
    [InlineData("Ander-son", false, "Ander-,son")]
    [InlineData("by Anderson is", false, "byAnder-,sonis")]
    [InlineData("andersen", false, null)]
    [InlineData("son", true, "son")]
    public void AWordSplitByALineEndHyphen_IsFoundOnce_AndItsHyphenGoesWithIt(string term, bool wholeWord, string? found)
    {
        var search = new PageTermSearch(Page(Line("signed by Ander-", 100, 700), Line("son is", 100, 686)));

        search.FindMatches(new TermQuery(term, new MatchRules(CaseSensitive: false, wholeWord, SeparatorMatching.Exact)))
            .Select(m => string.Join(",", m.Lines.Select(Read))).Should().Equal(found == null ? [] : [found]);
    }

    [Fact]
    public void ASpaceDrawnAfterTheHyphen_ChangesNothing()
    {
        var space = new Letter(" ", new PdfRectangle(142, 700, 149, 712), 12, "F", 142, 700, 7, ' ');
        var search = new PageTermSearch(Page(Line("Ander-", 100, 700), [space], Line("son", 100, 686)));

        search.FindMatches(new TermQuery("Anderson", MatchRules.Literal)).Should().ContainSingle();
    }

    [Fact]
    public void AMatchAcrossALineBreak_ComesBackLineByLine()
    {
        var page = Page(Line("signed by John", 100, 700), Line("Doe today", 100, 686));

        var match = new PageTermSearch(page).FindMatches(new TermQuery("john doe", new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact)))
            .Should().ContainSingle().Subject;

        Read(match.Letters).Should().Be("JohnDoe");
        match.Lines.Select(Read).Should().Equal("John", "Doe");
    }

    [Fact]
    public void EveryCopyOfAnOverprintedWord_IsInTheMatch()
    {
        var bold = Line("Doe", 100, 700).Zip(Line("Doe", 100.2, 700), (a, b) => new[] { a, b }).SelectMany(l => l).ToList();

        var match = new PageTermSearch(bold).FindMatches(new TermQuery("Doe", MatchRules.Literal))
            .Should().ContainSingle().Subject;

        match.Letters.Should().HaveCount(6, "a copy left behind is a redaction that only looks done");
    }

    [Fact]
    public void AWholeWord_IsBoundedOnBothSides()
    {
        var search = new PageTermSearch(Page(Line("Lee met Sleeman", 100, 700)));

        search.FindMatches(new TermQuery("lee", new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact))).Should().HaveCount(2);
        search.FindMatches(new TermQuery("lee", new MatchRules(CaseSensitive: false, WholeWord: true, SeparatorMatching.Exact))).Should().ContainSingle();
        search.FindMatches(new TermQuery("lee", MatchRules.Literal)).Should().ContainSingle("one search answers several queries");
    }

    [Fact]
    public void ABreakTheMatcherDoesNotJoin_IsReported()
    {
        var search = new PageTermSearch(Page(Line("John", 100, 500), Line("Doe", 300, 700)));
        var query = new TermQuery("John Doe", MatchRules.Literal);
        var hyphenated = new List<HyphenatedTermCandidate>();
        var wrapped = new List<WordWrapTermCandidate>();

        search.FindWrapped(query, pageNumber: 3, hyphenated, wrapped);

        search.FindMatches(query).Should().BeEmpty();
        hyphenated.Should().BeEmpty();
        wrapped.Should().Equal(new WordWrapTermCandidate(3, "John", "Doe"));
    }
}
