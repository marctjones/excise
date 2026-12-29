using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Text;

namespace Excise.Core.Tests.Redaction;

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

    private static string TextOf(List<Letter> page, bool everyLineChange)
    {
        var lines = new PageLines(page);
        return PageSearchText.Of(lines, lines.StreamOrder, everyLineChange).Text;
    }

    [Fact]
    public void TheNextLineOfABlock_IsJoinedByASpace_AndAnotherColumnIsNot()
    {
        var page = Page(Line("signed by", 100, 700), Line("John Doe", 100, 686), Line("Witness", 300, 700));

        TextOf(page, everyLineChange: false).Should().Be("signed by John DoeWitness");
        TextOf(page, everyLineChange: true).Should().Be("signed by John Doe Witness");
    }

    [Fact]
    public void ALineEndHyphen_StaysForTheMatcher_AndIsDroppedForTheReport()
    {
        var page = Page(Line("Ander-", 100, 700), Line("son", 100, 686));

        TextOf(page, everyLineChange: false).Should().Be("Ander-son");
        TextOf(page, everyLineChange: true).Should().Be("Anderson");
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
