using AwesomeAssertions;

namespace Excise.Copy.Tests;

/// <summary>
/// Ordinary tests of the scorer (#2767): a perfect copy gets full marks, and a
/// known fault lowers only its own score. HTML, RTF and plain text are scored apart.
/// </summary>
[Trait("Kind", "Unit")]
public class ScoringTests
{
    private const string HtmlPerfect =
        "<html><body><!--StartFragment-->"
        + "<p>The tenant signs.</p>"
        + "<p>See <a href=\"https://example.com/\">the lease</a> for <b>rent</b> and <i>dates</i>.</p>"
        + "<ol start=\"3\" type=\"1\"><li>Pay monthly.</li><li>Keep the keys."
        + "<ol type=\"a\"><li>Front door.</li></ol></li></ol>"
        + "<table><tr><td>Item</td><td>Amount</td></tr><tr><td>Rent</td><td>1200</td></tr></table>"
        + "<!--EndFragment--></body></html>";

    private const string RtfPerfect =
        @"{\rtf1\ansi{\fonttbl{\f0 Arial;}}"
        + @"\pard\sa160 The tenant signs.\par "
        + @"\pard\sa160 See {\field{\*\fldinst{HYPERLINK ""https://example.com/""}}{\fldrslt the lease}} for {\b rent} and {\i dates}.\par "
        + @"\pard\ls1\ilvl0{\listtext 3.\tab }Pay monthly.\par "
        + @"\pard\ls1\ilvl0{\listtext 4.\tab }Keep the keys.\par "
        + @"\pard\ls1\ilvl1{\listtext a.\tab }Front door.\par "
        + @"\trowd\cellx2000\cellx4000\pard\intbl Item\cell Amount\cell\row "
        + @"\trowd\cellx2000\cellx4000\pard\intbl Rent\cell 1200\cell\row }";

    private const string PlainPerfect =
        "The tenant signs.\n\nSee the lease for rent and dates.\n\n"
        + "3. Pay monthly.\n4. Keep the keys.\n  a. Front door.\n\nItem\tAmount\nRent\t1200";

    [Fact]
    public void APerfectHtmlCopy_GetsFullMarks()
    {
        var source = CopyReaders.ReadHtml(HtmlPerfect);
        var htmlScore = CopyScorer.Score(CopyFormat.Html, HtmlPerfect, source);
        htmlScore.FullMarks.Should().BeTrue(htmlScore.ToString());
    }

    [Fact]
    public void APerfectRtfCopy_GetsFullMarks()
    {
        var source = CopyReaders.ReadRtf(RtfPerfect);
        var rtfScore = CopyScorer.Score(CopyFormat.Rtf, RtfPerfect, source);
        rtfScore.FullMarks.Should().BeTrue(rtfScore.ToString());
    }

    [Fact]
    public void APerfectPlainCopy_GetsFullMarks_AndIsNotScoredForStyle()
    {
        var source = CopyReaders.ReadPlain(PlainPerfect);
        var score = CopyScorer.Score(CopyFormat.Plain, PlainPerfect, source);
        score.FullMarks.Should().BeTrue(score.ToString());
        score.Lists.Should().BeNull();
        score.BoldItalic.Should().BeNull();
        score.Links.Should().BeNull();
    }

    [Fact]
    public void AMissingWord_LowersOnlyTheWordsScore()
    {
        var source = CopyReaders.ReadHtml(HtmlPerfect);
        var copy = HtmlPerfect.Replace("tenant ", "", StringComparison.Ordinal);
        var score = CopyScorer.Score(CopyFormat.Html, copy, source);
        score.Words.Should().BeLessThan(1);
        score.WordsMissing.Should().BeGreaterThan(0);
        score.ReadingOrder.Should().Be(1);
        score.Paragraphs.Should().Be(1);
        score.Lists.Should().Be(1);
        score.Tables.Should().Be(1);
        score.BoldItalic.Should().Be(1);
        score.Links.Should().Be(1);
    }

    [Fact]
    public void SwappedWords_LowerOnlyReadingOrder()
    {
        var source = CopyReaders.ReadPlain("alpha bravo charlie");
        var score = CopyScorer.Score(CopyFormat.Plain, "alpha charlie bravo", source);
        score.Words.Should().Be(1);
        score.ReadingOrder.Should().BeLessThan(1);
        score.Paragraphs.Should().Be(1);
        score.Tables.Should().Be(1);
    }

    [Fact]
    public void JoinedParagraphs_LowerOnlyTheParagraphScore()
    {
        var source = CopyReaders.ReadHtml("<p>First paragraph.</p><p>Second paragraph.</p>");
        var score = CopyScorer.Score(CopyFormat.Html, "<p>First paragraph. Second paragraph.</p>", source);
        score.Words.Should().Be(1);
        score.ReadingOrder.Should().Be(1);
        score.Paragraphs.Should().BeLessThan(1);
        score.Tables.Should().Be(1);
        score.Lists.Should().Be(1);
        score.BoldItalic.Should().Be(1);
        score.Links.Should().Be(1);
    }

    [Fact]
    public void AWrongListNumber_LowersOnlyTheListScore()
    {
        const string sourceHtml = "<ol start=\"3\"><li>Pay monthly.</li><li>Keep the keys.</li></ol>";
        const string copyHtml = "<ol start=\"1\"><li>Pay monthly.</li><li>Keep the keys.</li></ol>";
        var score = CopyScorer.Score(CopyFormat.Html, copyHtml, CopyReaders.ReadHtml(sourceHtml));
        score.Words.Should().Be(1);
        score.Paragraphs.Should().Be(1);
        score.Lists.Should().BeLessThan(1);
        score.Tables.Should().Be(1);
        score.BoldItalic.Should().Be(1);
        score.Links.Should().Be(1);
    }

    [Fact]
    public void ACellInTheWrongColumn_LowersOnlyTheTableScore()
    {
        const string sourceHtml = "<table><tr><td>Item</td><td>Amount</td></tr></table>";
        const string copyHtml = "<table><tr><td>Amount</td><td>Item</td></tr></table>";
        var score = CopyScorer.Score(CopyFormat.Html, copyHtml, CopyReaders.ReadHtml(sourceHtml));
        score.Words.Should().Be(1);
        score.Tables.Should().BeLessThan(1);
        score.Paragraphs.Should().Be(1);
        score.Lists.Should().Be(1);
    }

    [Fact]
    public void LostBold_LowersOnlyTheBoldItalicScore()
    {
        const string sourceHtml = "<p>Keep <b>rent</b> bold.</p>";
        const string copyHtml = "<p>Keep rent bold.</p>";
        var score = CopyScorer.Score(CopyFormat.Html, copyHtml, CopyReaders.ReadHtml(sourceHtml));
        score.Words.Should().Be(1);
        score.BoldItalic.Should().BeLessThan(1);
        score.Paragraphs.Should().Be(1);
        score.Links.Should().Be(1);
        score.Lists.Should().Be(1);
        score.Tables.Should().Be(1);
    }

    [Fact]
    public void ALostLink_LowersOnlyTheLinkScore()
    {
        const string sourceHtml = "<p>See <a href=\"https://example.com/\">the lease</a>.</p>";
        const string copyHtml = "<p>See the lease.</p>";
        var score = CopyScorer.Score(CopyFormat.Html, copyHtml, CopyReaders.ReadHtml(sourceHtml));
        score.Words.Should().Be(1);
        score.Links.Should().BeLessThan(1);
        score.BoldItalic.Should().Be(1);
        score.Paragraphs.Should().Be(1);
    }

    [Fact]
    public void PlainText_DoesNotCountMissingBoldLinksOrListStyles()
    {
        var source = CopyReaders.ReadPlain("Pay monthly.");
        var score = CopyScorer.Score(CopyFormat.Plain, "Pay monthly.", source);
        score.FullMarks.Should().BeTrue(score.ToString());
        score.Lists.Should().BeNull();
        score.BoldItalic.Should().BeNull();
        score.Links.Should().BeNull();
    }

    [Fact]
    public void HtmlRtfAndPlain_AreScoredSeparately()
    {
        var html = CopyScorer.Score(CopyFormat.Html, "<p>Hello</p>", CopyReaders.ReadHtml("<p>Hello</p>"));
        var rtf = CopyScorer.Score(CopyFormat.Rtf, @"{\rtf1\ansi Hello\par}", CopyReaders.ReadRtf(@"{\rtf1\ansi Hello\par}"));
        var plain = CopyScorer.Score(CopyFormat.Plain, "Hello", CopyReaders.ReadPlain("Hello"));
        html.Format.Should().Be(CopyFormat.Html);
        rtf.Format.Should().Be(CopyFormat.Rtf);
        plain.Format.Should().Be(CopyFormat.Plain);
        html.BoldItalic.Should().NotBeNull();
        rtf.BoldItalic.Should().NotBeNull();
        plain.BoldItalic.Should().BeNull();
    }
}
