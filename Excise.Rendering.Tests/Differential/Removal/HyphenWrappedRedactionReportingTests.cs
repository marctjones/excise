using System.IO;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Redaction;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Removal;

/// <summary>
/// #1372 — a leak that a SECOND text oracle found and the first could not.
///
/// <para>The redaction bench measured leaked text with mutool alone. mutool is
/// MuPDF, and excise keeps a line-end hyphen exactly as MuPDF does, so neither
/// formed a match across <c>Ander-</c> / <c>son</c>. excise removed everything
/// mutool agreed was present, mutool re-read the output and found nothing, and
/// the run was graded clean — while Poppler's <c>pdftotext</c>, which
/// de-hyphenates on reflow, read the party name straight out of a redacted
/// Supreme Court opinion.</para>
///
/// <para>That is CLAUDE.md's no-self-oracle rule in its sharpest form: it was
/// not enough that the oracle was independent of excise, because it shared
/// excise's blind spot. This test therefore uses the extractor that DISAGREES.
/// </para>
///
/// <para>A word that a hyphen splits at a wrap is now removed. Only one that
/// goes on elsewhere, such as in the next column, is still reported.</para>
/// </summary>
[Trait("Kind", "Oracle")]
public class HyphenWrappedRedactionReportingTests
{
    [Fact]
    public void AHyphenWrappedTerm_IsRemoved_AlsoForAReaderThatJoinsTheHalves()
    {
        Excise.TestSupport.OracleTools.Require(PdftotextTextExtractor.IsAvailable,
            "pdftotext not installed [requires: tool:pdftotext]");
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable,
            "mutool not installed [requires: tool:mutool]");

        // #1706 — the shared locator, not a hand-rolled walk to .git.
        var source = TestRepoLayout.FindFile("test-pdfs", "smoke", "scotus-trump-v-anderson.pdf");
        Assert.SkipUnless(source != null, TestRepoLayout.AbsenceReason(
            "scotus-trump-v-anderson.pdf", "test-pdfs/smoke/scotus-trump-v-anderson.pdf"));

        var output = Path.Combine(Path.GetTempPath(), $"excise-1372-{Guid.NewGuid():N}.pdf");
        try
        {
            RedactionReport report;
            int pageCount;
            using (var doc = PdfDocument.Open(File.ReadAllBytes(source!)))
            {
                report = doc.RedactText("Anderson", RedactionOptions.Default);
                pageCount = doc.PageCount;
                doc.Save(output);
            }

            // 1. The engine did real work and MuPDF agrees that it finished.
            report.VerifiedRemovals.Should().BeGreaterThan(0,
                "sanity: the occurrences excise CAN match are genuinely removed");
            report.Survived.Should().Be(0,
                "sanity: nothing excise matched was left behind");

            var mutool = string.Concat(MutoolTextExtractor.ExtractAllPages(output, pageCount) ?? []);
            mutool.Should().NotContain("Anderson");
            mutool.Should().NotMatchRegex(@"Ander-\s*son", "MuPDF keeps the line-end hyphen");

            // 2. The reader that joins the halves no longer reads the name.
            var before = string.Concat(PdftotextTextExtractor.ExtractAllPages(source!, pageCount) ?? []);
            before.Should().Contain("Anderson", "the control");
            var poppler = string.Concat(PdftotextTextExtractor.ExtractAllPages(output, pageCount) ?? []);
            poppler.Should().NotContain("Anderson", "poppler de-hyphenates on reflow");

            report.HyphenatedCandidates.Should().BeEmpty("no half of the name is left to report");
        }
        finally
        {
            if (File.Exists(output)) File.Delete(output);
        }
    }
}
