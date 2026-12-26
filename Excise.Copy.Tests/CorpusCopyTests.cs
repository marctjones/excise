using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;

namespace Excise.Copy.Tests;

/// <summary>
/// Copies public PDFs already on disk and scores the result. A missing corpus
/// skips with a reason; that skip is not a full copy pass.
/// </summary>
[Trait("Kind", "Corpus")]
public class CorpusCopyTests
{
    [Fact]
    public void SmokeCorpus_FirstPage_CopiesAndScoresAgainstTheSelection()
    {
        var dir = TestRepoLayout.FindDirectory("test-pdfs", "smoke");
        Assert.SkipWhen(dir == null || !Directory.EnumerateFiles(dir, "*.pdf").Any(),
            TestRepoLayout.AbsenceReason("smoke corpus", "test-pdfs/smoke"));

        var files = Directory.GetFiles(dir!, "*.pdf");
        Array.Sort(files, StringComparer.Ordinal);
        files.Should().NotBeEmpty();
        foreach (var path in files)
            ScoreFirstPage(path);
    }

    [Fact]
    public void SamplePdfs_FirstPage_CopiesAndScoresAgainstTheSelection()
    {
        var dir = TestRepoLayout.FindDirectory("test-pdfs", "sample-pdfs");
        Assert.SkipWhen(dir == null, TestRepoLayout.AbsenceReason("sample PDFs", "test-pdfs/sample-pdfs"));

        var files = Directory.GetFiles(dir!, "*.pdf");
        Array.Sort(files, StringComparer.Ordinal);
        Assert.SkipWhen(files.Length == 0, TestRepoLayout.AbsenceReason("sample PDFs", "test-pdfs/sample-pdfs"));
        foreach (var path in files)
            ScoreFirstPage(path);
    }

    private static void ScoreFirstPage(string path)
    {
        using var document = PdfDocument.Open(path);
        document.PageCount.Should().BeGreaterThan(0, Path.GetFileName(path));
        var page = document.GetPage(1);
        if (page.Letters.Count == 0) return;

        var (html, rtf, text, selected) = CopyDriver.CopyPage(File.ReadAllBytes(path));
        selected.Should().NotBeNullOrWhiteSpace(Path.GetFileName(path));
        var source = CopyReaders.ReadPlain(selected);
        var htmlScore = CopyScorer.Score(CopyFormat.Html, html, source);
        var rtfScore = CopyScorer.Score(CopyFormat.Rtf, rtf, source);
        var plainScore = CopyScorer.Score(CopyFormat.Plain, text, source);
        htmlScore.Words.Should().BeGreaterThan(0, $"{Path.GetFileName(path)} HTML {htmlScore}");
        rtfScore.Words.Should().BeGreaterThan(0, $"{Path.GetFileName(path)} RTF {rtfScore}");
        plainScore.Words.Should().BeGreaterThan(0, $"{Path.GetFileName(path)} plain {plainScore}");
    }
}
