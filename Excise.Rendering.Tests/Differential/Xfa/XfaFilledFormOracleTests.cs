using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Xfa;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Xfa;

/// <summary>
/// #1824: a real form with its answers in it. The other real forms are blank, so nothing noticed that
/// this one was shown empty. The expected answers are what pdf.js 6.5.438 shows (<c>enableXfa</c>,
/// headless Chrome); mutool reads the pages excise laid out.
/// </summary>
[Trait("Kind", "Oracle")]
public class XfaFilledFormOracleTests
{
    private const string FormFile = "imm1344e-filled.pdf";

    [Fact]
    public void Imm1344_ShowsTheSavedAnswers_AndItsWholeFooter()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var source = TestRepoLayout.FindFile("test-pdfs", "xfa-real", FormFile);
        Assert.SkipWhen(source == null, TestRepoLayout.AbsenceReason(
            "xfa-real corpus (scripts/download-xfa-real-corpus.sh)", $"test-pdfs/xfa-real/{FormFile}"));

        var path = Path.Combine(Path.GetTempPath(), $"excise-xfa-{Guid.NewGuid():N}.pdf");
        try
        {
            using (var document = PdfDocument.Open(File.ReadAllBytes(source!)))
            {
                var result = document.ApplyXfaLayout(cancellationToken: TestContext.Current.CancellationToken);
                result.Status.Should().Be(XfaLayoutStatus.LaidOut, result.FailureReason);
                document.Save(path);
            }

            var pages = MutoolTextExtractor.ExtractAllPages(path, 7);
            pages.Should().NotBeNull("mutool must read the laid-out pages");
            pages!.Should().HaveCount(7, "pdf.js lays the form out on 7 pages");

            foreach (var answer in new[]
                { "Euler", "Leonhard", "1707", "Grandparent", "Kind of grandparent", "Gauss", "Carl Friedrich",
                  "Brunswick", "Germany, Federal Republic Of", "1800-01-01", "Osthoff", "Johanna Elisabeth Rosina" })
            {
                pages[0].Should().Contain(answer);
            }
            foreach (var answer in new[] { "transcendantal number", "Gamma", "Pitcairn Islands", "772156649", "carl@gauss.com" })
                pages[1].Should().Contain(answer);

            // Designer cached each footer line as one run (renderCache.textRun). The guessed widths
            // wrapped them, and the French one was clipped off every page from the second.
            foreach (var page in pages.Skip(1))
            {
                page.Should().Contain("IMMIGRATION, REFUGEES AND CITIZENSHIP CANADA")
                    .And.Contain("APPLICATION TO SPONSOR, SPONSORSHIP AGREEMENT AND UNDERTAKING");
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
