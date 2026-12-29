using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Xfa;
using Excise.TestSupport;

namespace Excise.Core.Tests.Xfa;

/// <summary>
/// #2669: Luxembourg's RESA journal of 2017-01-31. pdf.js lays it out on 119 pages;
/// Excise on 82, because the form's own scripts hide its empty lines and pdf.js runs none. The check is that every publication is on Excise's pages.
/// </summary>
public class XfaResaJournalTests
{
    [Fact]
    public void ResaJournal_LaysOutEveryPublication()
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "xfa-forms", "xfa_bug1722030_1.pdf");
        Assert.SkipWhen(path == null, TestRepoLayout.AbsenceReason(
            "xfa-forms corpus", "test-pdfs/xfa-forms/xfa_bug1722030_1.pdf"));

        using var document = PdfDocument.Open(File.ReadAllBytes(path!));
        var result = document.ApplyXfaLayout(
            new XfaLayoutOptions { TimeLimit = TimeSpan.FromMinutes(1), ScriptTimeLimit = TimeSpan.FromMinutes(1) }, TestContext.Current.CancellationToken);
        result.Status.Should().Be(XfaLayoutStatus.LaidOut, result.FailureReason);
        document.PageCount.Should().Be(82, "the form hides its empty lines");

        var text = string.Concat(Enumerable.Range(1, document.PageCount).Select(i => document.GetPage(i).Text));
        Count(text, "Référence de dépôt RCS :").Should().Be(685, "each publication has a deposit reference");
        Count(text, "Déposée au RCS le").Should().Be(685);
        text.Should().Contain("3i GC Holdings Ref 1 S.àr.l.");
        text.Should().Contain("ZIMMER BIOMET LHS-1 S.A R.L.");
        text.Should().Contain("B152366");
        text.Should().Contain("B200421");
    }

    private static int Count(string text, string needle)
    {
        var count = 0;
        for (var i = 0; (i = text.IndexOf(needle, i, StringComparison.Ordinal)) >= 0; i += needle.Length)
            count++;
        return count;
    }
}
