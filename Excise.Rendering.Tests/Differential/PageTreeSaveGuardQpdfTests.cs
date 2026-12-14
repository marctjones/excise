using System;
using System.IO;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Parsing;
using Excise.Rendering.Differential;
using Excise.TestSupport;
using Xunit;

namespace Excise.Rendering.Tests.Differential;

/// <summary>
/// #2141 against qpdf. When the Catalog's /Pages is the cross-reference stream,
/// qpdf finds no page tree either, so excise refusing the save agrees with an
/// independent parser. The intact fixture's excise save is a file qpdf checks
/// clean and counts one page in, so the guard does not refuse a good save.
/// </summary>
[Trait("Kind", "Oracle")]
public class PageTreeSaveGuardQpdfTests
{
    private static byte[] Fixture()
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "generated-regressions", "hybrid-xrefstm-revision-probe.pdf");
        path.Should().NotBeNull("the fixture is checked in");
        return File.ReadAllBytes(path!);
    }

    private static byte[] IssueRepro()
    {
        var text = Encoding.Latin1.GetString(Fixture());
        foreach (var (from, to) in new[]
                 {
                     ("/Type /Catalog /Pages 2 0 R", "/Type /Catalog /Pages 6 0 R"),
                     ("/MediaBox [0 0 200 300]", "/MediaBox 0 0 200 300]"),
                     ("/Parent 2 0 R", "/Parent 21 0 R"),
                 })
        {
            var at = text.IndexOf(from, StringComparison.Ordinal);
            at.Should().BeGreaterThanOrEqualTo(0);
            text.IndexOf(from, at + 1, StringComparison.Ordinal).Should().Be(-1);
            text = text[..at] + to + text[(at + from.Length)..];
        }
        return Encoding.Latin1.GetBytes(text);
    }

    [Fact]
    public void IssueRepro_QpdfFindsNoPageTree_AndExciseRefusesTheSave()
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf is required (brew install qpdf)");
        var input = Path.Combine(Path.GetTempPath(), $"excise-2141-{Guid.NewGuid():N}.pdf");
        try
        {
            File.WriteAllBytes(input, IssueRepro());

            QpdfReferenceTool.PageCount(input).Should().BeNull(
                "qpdf reports \"unable to find page tree\" for this input");

            using var doc = PdfDocument.Open(File.ReadAllBytes(input));
            var save = () => doc.SaveToBytes();
            save.Should().Throw<PdfParseException>().WithMessage("*page tree*");
        }
        finally
        {
            File.Delete(input);
        }
    }

    [Fact]
    public void IntactFixture_ExciseSave_IsCheckedCleanByQpdfWithOnePage()
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf is required (brew install qpdf)");
        var output = Path.Combine(Path.GetTempPath(), $"excise-2141-{Guid.NewGuid():N}.pdf");
        try
        {
            using (var doc = PdfDocument.Open(Fixture()))
            {
                _ = doc.GetPage(1);
                File.WriteAllBytes(output, doc.SaveToBytes());
            }

            var check = QpdfReferenceTool.Check(output);
            check.Should().NotBeNull();
            check!.Value.Success.Should().BeTrue(check.Value.Output);
            QpdfReferenceTool.PageCount(output).Should().Be(1);
        }
        finally
        {
            File.Delete(output);
        }
    }
}
