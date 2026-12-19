using AwesomeAssertions;
using Excise.App.Services;
using Excise.Core.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// #2067 on the smoke corpus: the word-forms option is off by default, and default Find
/// finds exactly what it found before the option existed. The expected counts were taken
/// from develop at 23d1c650, before the option was written, so this compares against the
/// old matcher, not against itself.
/// </summary>
public sealed class WordFormsSearchCorpusTests
{
    [Theory]
    [InlineData("irs-w4.pdf", "employer", 7)]
    [InlineData("irs-w4.pdf", "pay", 47)]
    [InlineData("irs-w4.pdf", "child", 6)]
    [InlineData("irs-w4.pdf", "file", 7)]
    [InlineData("irs-1040-instructions.pdf", "children", 44)]
    [InlineData("irs-1040-instructions.pdf", "paid", 164)]
    [InlineData("irs-1040-instructions.pdf", "filing", 506)]
    [InlineData("scotus-trump-v-anderson.pdf", "state", 129)]
    [InlineData("scotus-trump-v-anderson.pdf", "held", 1)]
    public void DefaultFind_IsUnchanged(string file, string term, int expected)
    {
        var input = TestRepoLayout.FindFile("test-pdfs", "smoke", file);
        Assert.SkipWhen(input == null, TestRepoLayout.AbsenceReason(file, "test-pdfs/smoke/" + file));
        var service = new PdfSearchService(NullLogger<PdfSearchService>.Instance);

        service.Search(input!, term).Count.Should().Be(expected, $"default Find for '{term}' in {file}");
        service.Search(input!, term, separators: SeparatorMatching.Default).Count
            .Should().Be(expected, "the explicit default rule is the same rule");
    }
}
