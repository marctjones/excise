using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Tests.Redaction;
using Excise.Core.Text;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Text;

/// <summary>A word reads as one word however the page draws its parts.</summary>
public class WordPartsTests
{
    private static readonly MatchRules Rules = new(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact);

    /// <summary>One glyph per character, 7 wide in 12 pt.</summary>
    private static IEnumerable<Letter> At(string text, double x, double y) => text.Select((c, i) => new Letter(
        c.ToString(), new PdfRectangle(x + i * 7, y, x + (i + 1) * 7, y + 12), 12, "F", x + i * 7, y, 7, c));

    private static List<Letter> Page(params IEnumerable<Letter>[] parts) => parts.SelectMany(part => part).ToList();

    private static string Read(IEnumerable<Letter> letters) => string.Concat(letters.Select(letter => letter.Value));

    [Theory]
    [InlineData("0 1 -1 0 500 0 cm", "Rotated page content")]
    [InlineData("1 0 0 1 0 0 cm", "Upright page content")]
    public void AWordDrawnInParts_IsReadFoundAndRemoved(string matrix, string because)
    {
        // The S of Helvetica is 8.004 wide in 12 pt.
        using var document = PdfDocument.Open(ReviewedTermRedactionTests.Pages(null,
            $"q {matrix} BT /F1 12 Tf 80.004 300 Td (mith signed) Tj ET BT /F1 12 Tf 300 200 Td (Total) Tj ET BT /F1 12 Tf 72 300 Td (S) Tj ET Q"));
        var page = document.GetPage(1);

        page.Text.Should().Contain("Smith signed", because);
        page.GetWords().Select(word => word.Text).Should().Contain("Smith");
        document.FindTextMatches("Smith", RedactionOptions.Default).Matches.Should().ContainSingle();

        var report = document.RedactText("Smith", RedactionOptions.Default);

        report.WordWrapCandidates.Should().BeEmpty();
        var left = string.Concat(SavedPdfLeakScanner.StreamBodies(document.SaveToBytes()));
        left.Should().NotContain("mith").And.NotContain("(S)").And.Contain("signed").And.Contain("Total");
    }

    [Fact]
    public void ThePartsAreReadWhereTheLongestOneIs()
    {
        var page = Page(At("mith signed it", 107, 700), At("Total", 300, 500), At("S", 100, 700), At("end", 100, 300));

        Read(ActualTextReading.Read(page)).Should().Be("Smith signed itTotalend");
    }

    [Fact]
    public void LettersDrawnCloseToEachOther_KeepTheirOrder()
    {
        // As in the LaTeX logo: the raised A stands over its neighbours, and T starts where L ends.
        var logo = Page(At("L", 100, 700), At("A", 103, 703), At("TEX", 107, 700));

        WordParts.Order(logo).Should().BeNull();
    }

    [Fact]
    public void TextDrawnTwice_IsLeftAsItIs()
    {
        var twice = Page(At("mith", 107, 700), At("mith", 107, 700), At("Total", 300, 500), At("S", 100, 700));

        WordParts.Order(twice).Should().BeNull();
    }

    [Fact]
    public void AWordWhosePartsAreNotPutTogether_IsReported()
    {
        var page = Page(At("Sm", 100, 700), At("th", 121, 700), At("i", 114, 700), At("Total", 300, 500));
        var wrapped = new List<WordWrapTermCandidate>();

        new PageTermSearch(page).FindMatches(new TermQuery("smith", Rules)).Should().BeEmpty();
        new PageTermSearch(page).FindWrapped(new TermQuery("smith", Rules), 1, [], wrapped);

        wrapped.Should().ContainSingle().Which.ToString().Should().Be("\"Sm\" / \"ith\"");
    }

    [Fact]
    public void AWordThatIsFound_IsNotReportedToo()
    {
        var page = Page(At("mith", 107, 700), At("Total", 300, 500), At("S", 100, 700));
        var wrapped = new List<WordWrapTermCandidate>();

        new PageTermSearch(page).FindMatches(new TermQuery("smith", Rules)).Should().ContainSingle();
        new PageTermSearch(page).FindWrapped(new TermQuery("smith", Rules), 1, [], wrapped);

        wrapped.Should().BeEmpty();
    }
}
