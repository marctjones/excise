using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Redaction;
using Excise.TestSupport;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// #1848 — the needle search folds must agree with the needle redaction folds.
/// Redaction folds and TRIMS the caller's term (<c>Fold(term).Trim()</c>, and an
/// empty result matches nothing); search used to fold only, so
/// (1) a term that folds to nothing (a lone zero-width space) spun forever in the
/// page path and produced one empty hit per character in the annotation path, and
/// (2) a trailing space made search show fewer hits than redaction would remove.
/// </summary>
public sealed class SearchNeedleNormalizationTests : IDisposable
{
    private const string Line = "Lee met Lee and Lee.";

    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(), $"excise-needle-norm-{Guid.NewGuid():N}");

    public SearchNeedleNormalizationTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch (IOException) { }
    }

    private static PdfSearchService Service() => new(NullLogger<PdfSearchService>.Instance);

    private static bool InAnnotation(SearchMatch m) =>
        m.Context.EndsWith("[in annotation]", StringComparison.Ordinal);

    [Theory]
    [InlineData("​")]            // zero-width space folds to nothing
    [InlineData("​​")]
    [InlineData("­")]            // soft hyphen
    [InlineData("  ")]                // whitespace only
    public async Task NeedleThatFoldsToNothing_TerminatesAndMatchesNothing(string needle)
    {
        using var doc = PdfDocument.Open(Fixture());
        var service = Service();

        List<SearchMatch>? hits = null;
        var worker = Task.Run(() => hits = service.SearchInPage(doc.GetPage(1), needle, MatchRules.Default));

        var finished = await Task.WhenAny(worker, Task.Delay(TimeSpan.FromSeconds(5)));
        finished.Should().BeSameAs(worker, "search must terminate on an empty folded needle");
        await worker;   // surfaces a fault, as Wait() did
        hits.Should().BeEmpty("redaction matches nothing for this needle, so search must show nothing");
    }

    [Theory]
    [InlineData("Lee ")]
    [InlineData(" Lee")]
    [InlineData("  Lee  ")]
    public void SurroundingWhitespace_DoesNotChangeWhatSearchFinds(string needle)
    {
        using var doc = PdfDocument.Open(Fixture());
        var service = Service();

        var hits = service.SearchInPage(doc.GetPage(1), needle, new MatchRules(CaseSensitive: true, WholeWord: false, SeparatorMatching.Default));

        hits.Count(m => !InAnnotation(m)).Should().Be(3, "page: the same three hits as the bare term");
        hits.Count(InAnnotation).Should().Be(3, "annotation: the same three hits as the bare term");
    }

    [Fact]
    public void TrailingSpaceNeedle_SearchAndRedactionAgree_AndAnIndependentReaderConfirms()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var pdf = Fixture();
        var inputPath = Path.Combine(_tempDir, "input.pdf");
        File.WriteAllBytes(inputPath, pdf);
        MutoolTextExtractor.ExtractPage(inputPath, 1)!.Split("Lee").Length.Should().Be(4,
            "input-side control: mutool reads three occurrences");

        using var searchDoc = PdfDocument.Open(pdf);
        var searched = Service().SearchInPage(searchDoc.GetPage(1), "Lee ", new MatchRules(CaseSensitive: true, WholeWord: false, SeparatorMatching.Default))
            .Count(m => !InAnnotation(m));

        using var redactDoc = PdfDocument.Open(pdf);
        var report = redactDoc.RedactText("Lee ", RedactionOptions.Default with
        {
            CaseSensitive = true,
            StripDocumentMetadata = false,
        });
        report.MatchesLocated.Should().Be(searched, "search showed N hits, redaction must remove exactly N");

        var outputPath = Path.Combine(_tempDir, "output.pdf");
        File.WriteAllBytes(outputPath, redactDoc.SaveToBytes());
        MutoolTextExtractor.ExtractPage(outputPath, 1)!.Should().NotContain("Lee",
            "mutool is the independent reader of the redacted page");
    }

    private static byte[] Fixture()
    {
        var body = $"BT /F1 12 Tf 72 700 Td ({Line}) Tj ET\n";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Annots [6 0 R] " +
                "/Resources << /Font << /F1 5 0 R >> >> >>",
            RawPdf.Stream(body),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            $"<< /Type /Annot /Subtype /Text /Rect [500 100 520 120] /Contents ({Line}) >>"
        ]);
    }
}
