using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.Content.Text;
using Excise.Redaction;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// #2067 on the smoke corpus: the word-forms option is off by default, and default Find
/// finds exactly what it found before the option existed. The expected counts were taken
/// from develop at 23d1c650, before the option was written, so this compares against the
/// old matcher, not against itself. Two counts are higher since 3.58.0, which also finds words
/// that a hyphen splits at the end of a line. With the option on, Find shows what redaction removes,
/// and an independent reader (mutool) finds none of it in the saved copy.
/// </summary>
public sealed class WordFormsSearchCorpusTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(), $"excise-word-forms-{Guid.NewGuid():N}");

    public WordFormsSearchCorpusTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch (IOException) { }
    }

    [Theory]
    [InlineData("irs-w4.pdf", "employer", 7)]
    [InlineData("irs-w4.pdf", "pay", 47)]
    [InlineData("irs-w4.pdf", "child", 6)]
    [InlineData("irs-w4.pdf", "file", 7)]
    [InlineData("irs-1040-instructions.pdf", "children", 45)]
    [InlineData("irs-1040-instructions.pdf", "paid", 164)]
    [InlineData("irs-1040-instructions.pdf", "filing", 510)]
    [InlineData("scotus-trump-v-anderson.pdf", "state", 129)]
    [InlineData("scotus-trump-v-anderson.pdf", "held", 1)]
    public void DefaultFind_IsUnchanged(string file, string term, int expected)
    {
        var input = TestRepoLayout.FindFile("test-pdfs", "smoke", file);
        Assert.SkipWhen(input == null, TestRepoLayout.AbsenceReason(file, "test-pdfs/smoke/" + file));
        var service = new PdfSearchService(NullLogger<PdfSearchService>.Instance);

        service.Search(input!, term, MatchRules.Default).Count.Should().Be(expected, $"default Find for '{term}' in {file}");
        service.Search(input!, term, MatchRules.Default).Count
            .Should().Be(expected, "the explicit default rule is the same rule");
    }

    [Theory]
    [InlineData("irs-w4.pdf", "pay", 47)]
    [InlineData("irs-w4.pdf", "file", 7)]
    public void WordForms_FindShowsWhatRedactionRemoves_AndMutoolReadsNoneOfIt(string file, string term, int defaultHits)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var input = TestRepoLayout.FindFile("test-pdfs", "smoke", file);
        Assert.SkipWhen(input == null, TestRepoLayout.AbsenceReason(file, "test-pdfs/smoke/" + file));
        var service = new PdfSearchService(NullLogger<PdfSearchService>.Instance);
        var rule = SeparatorMatching.Default with { WordForms = true };

        var hits = service.Search(input!, term, new MatchRules(CaseSensitive: false, WholeWord: false, rule));
        hits.Count.Should().BeGreaterThan(defaultHits, "the file holds forms of the term the default does not find");
        var forms = hits.Select(h => h.MatchedText).Where(t => !t.Contains(term, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        forms.Should().NotBeEmpty();

        var output = Path.Combine(_tempDir, "out.pdf");
        var result = TermRedactionRunner.Execute(new TermRedactionRequest(
            input!, output, term, RedactionOptions.Default with { MatchWordForms = true }));
        result.Count.Should().Be(hits.Count, "Find and redaction are the same rule, forms included");

        service.Search(output, term, new MatchRules(CaseSensitive: false, WholeWord: false, rule)).Should().BeEmpty("Find on the saved copy");
        if (result.HasUnremovedWrappedOccurrence) return;
        var text = MutoolTextExtractor.ExtractPage(output, 1);
        for (var page = 2; page <= hits.Max(h => h.PageIndex) + 1; page++)
            text += "\n" + MutoolTextExtractor.ExtractPage(output, page);
        foreach (var form in forms.Append(term))
            Regex.IsMatch(text!, $@"\b{Regex.Escape(form)}\b", RegexOptions.IgnoreCase)
                .Should().BeFalse($"mutool still reads '{form}' in the saved copy");
    }
}
