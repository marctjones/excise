using Excise.Content.Text;
using Excise.Core.Document;
using Excise.TestSupport;
using AwesomeAssertions;
using Excise.App.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Excise.App.Tests.Unit;

/// <summary>
/// #2705: in a PDF that can be read in more than one way, Find finds the words the page text holds and no
/// others. <c>AmbiguousFileOracleTests</c> in Excise.Rendering.Tests compares that text with the picture.
/// </summary>
public class AmbiguousFileSearchTests
{
    public static TheoryData<string> Names => new(AmbiguousFileFixtures.All.Select(f => f.Name));

    [Theory]
    [MemberData(nameof(Names))]
    public void Find_FindsWhatThePageShows(string name)
    {
        using var document = PdfDocument.Open(AmbiguousFileFixtures.All.Single(f => f.Name == name).Build());
        var text = document.GetPage(1).Text;
        var search = new PdfSearchService(NullLogger<PdfSearchService>.Instance);

        foreach (var word in new[] { AmbiguousFileFixtures.First, AmbiguousFileFixtures.Second })
            search.Search(document, word, MatchRules.Default).Should().HaveCount(text.Contains(word, StringComparison.Ordinal) ? 1 : 0, word);
    }
}
