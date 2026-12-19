using System.Reactive.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2276: a document the parser had to repair to open carries
/// <c>PdfDocument.LoadWarnings</c>; the viewer says so in a persistent banner,
/// and an intact document shows none.
/// </summary>
public sealed class RepairNoticeTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(), $"excise-repair-notice-{Guid.NewGuid():N}");

    public RepairNoticeTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch { }
    }

    private string IntactPdf()
    {
        var path = Path.Combine(_tempDir, "intact.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(path, "Nothing damaged here");
        return path;
    }

    /// <summary>
    /// An object after the last <c>startxref</c> is a newer revision whose xref was lost
    /// (#2265), so the parser rebuilds the table by scanning and records a warning.
    /// </summary>
    private string RepairedPdf()
    {
        var path = Path.Combine(_tempDir, "repaired.pdf");
        File.WriteAllBytes(path, [
            .. File.ReadAllBytes(IntactPdf()),
            .. Encoding.ASCII.GetBytes("\n90 0 obj\n<< /Unused true >>\nendobj\n"),
        ]);
        return path;
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task OpeningARepairedDocument_ShowsTheRepair_AndAnIntactOneClearsIt()
    {
        var vm = MainWindowViewModelTestFactory.Create();

        await vm.LoadDocumentAsync(RepairedPdf());

        vm.PdfCoreDocument!.LoadWarnings.Should().NotBeEmpty("precondition: the fixture is repaired on open");
        vm.IsRepairNoticeOpen.Should().BeTrue();
        vm.RepairNoticeTitle.Should().Be("Document was repaired to open");
        vm.RepairNoticeMessage.Should().Contain(vm.PdfCoreDocument.LoadWarnings[0])
            .And.Contain("a redaction covers only what the repair recovered");

        await vm.LoadDocumentAsync(IntactPdf());

        vm.PdfCoreDocument!.LoadWarnings.Should().BeEmpty("precondition");
        vm.IsRepairNoticeOpen.Should().BeFalse("the banner described the previous document");
        vm.RepairNoticeMessage.Should().BeEmpty();
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task ClosingTheDocument_ClearsTheRepairNotice()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        await vm.LoadDocumentAsync(RepairedPdf());
        vm.IsRepairNoticeOpen.Should().BeTrue("precondition");

        await vm.CloseDocumentCommand.Execute();

        vm.IsRepairNoticeOpen.Should().BeFalse();
    }
}
