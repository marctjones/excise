using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.Core.Text;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using Xunit;

namespace Excise.Rendering.Tests.Differential;

/// <summary>
/// #2185 against mutool. On the damaged file no reference tool shows the page
/// (mutool, poppler and Ghostscript find no pages, pdfium a blank one), so the
/// oracle reads the INTACT twin: the same objects with /Pages and /Kids
/// pointing where they should. excise's recovered page must read as that page
/// does, and redacting it must remove the term from what mutool reads.
/// </summary>
[Trait("Kind", "Oracle")]
public class DamagedPageTreeRecoveryOracleTests
{
    public static TheoryData<string, string> Damaged => new()
    {
        { "6 0 R", "3 0 R" },
        { "2 0 R", "6 0 R" },
    };

    private static string Squash(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string MutoolText(byte[] pdf)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-2185-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            return MutoolTextExtractor.ExtractPage(path, 1) ?? throw new InvalidOperationException("mutool read nothing");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [MemberData(nameof(Damaged))]
    public void RecoveredPage_ReadsAsMutoolReadsTheIntactTwin(string pages, string kids)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool is required");
        var expected = Squash(MutoolText(DamagedPageTreeFixtures.Build()));
        expected.Should().Be(DamagedPageTreeFixtures.PageText);

        using var doc = PdfDocument.Open(DamagedPageTreeFixtures.Build(pages, kids));
        Squash(new TextExtractor(doc.GetPage(1)).ExtractText()).Should().Be(expected,
            "before #2185 page 1 was the xref stream and had no text");
    }

    [Theory]
    [MemberData(nameof(Damaged))]
    public void RedactingTheRecoveredPage_RemovesTheTermFromWhatMutoolReads(string pages, string kids)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool is required");
        using var doc = PdfDocument.Open(DamagedPageTreeFixtures.Build(pages, kids));

        var report = doc.RedactText(DamagedPageTreeFixtures.Secret, RedactionOptions.Default);
        report.Pages.Sum(p => p.MatchesLocated).Should().Be(1, "the term is on the recovered page");

        // The damaged file cannot be saved, so put the redacted content into the
        // intact twin and let mutool and the stream scanner read it.
        var twin = DamagedPageTreeFixtures.Build(content: doc.GetPage(1).GetContentStreamBytes());
        var text = MutoolText(twin);
        text.Should().Contain("RECOVERED").And.Contain("PAGE");
        text.Should().NotContain(DamagedPageTreeFixtures.Secret);
        SavedPdfLeakScanner.FindTerm(twin, DamagedPageTreeFixtures.Secret).Should().BeEmpty();
    }
}
