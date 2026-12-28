using System.Reactive.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Microsoft.Extensions.Logging.Abstractions;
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
        vm.RepairNotice.IsOpen.Should().BeTrue();
        vm.RepairNotice.Title.Should().Be("Document was repaired to open");
        vm.RepairNotice.Message.Should().Contain(vm.PdfCoreDocument.LoadWarnings[0])
            .And.Contain("a redaction covers only what the repair recovered");

        await vm.LoadDocumentAsync(IntactPdf());

        vm.PdfCoreDocument!.LoadWarnings.Should().BeEmpty("precondition");
        vm.RepairNotice.IsOpen.Should().BeFalse("the banner described the previous document");
        vm.RepairNotice.Message.Should().BeEmpty();
    }

    private sealed class QuietDialogService : IUserDialogService
    {
        public Task ShowMessageAsync(string title, string message) => Task.CompletedTask;
        public Task<bool> ShowConfirmAsync(string title, string message) => Task.FromResult(true);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ApplyAll_OnARepairedDocument_TheReportNamesTheRepair()
    {
        // Apply All redacts a snapshot re-read from SaveToBytes, which parses as undamaged:
        // the live document's warnings must reach the report through the request.
        var vm = MainWindowViewModelTestFactory.Create(dialogService: new QuietDialogService());
        await vm.LoadDocumentAsync(RepairedPdf());
        vm.RedactionWorkflow.MarkArea(PdfPageRect.FromContentPoints(1, new PdfRectangle(72, 600, 300, 640)), "mark");
        vm.FileState.PendingRedactionsCount = vm.RedactionWorkflow.PendingCount;
        var output = Path.Combine(_tempDir, "redacted.pdf");
        vm.SetRedactedSavePathProviderForTests(_ => Task.FromResult<string?>(output));
        var real = new RedactionWorkflowService(
            new RedactionService(NullLogger<RedactionService>.Instance, NullLoggerFactory.Instance),
            NullLogger<RedactionWorkflowService>.Instance);
        RedactedCopyResult? result = null;
        vm.SetRedactedCopyRunnerForTests(request => result = real.CreateRedactedCopy(request));

        await vm.ApplyAllRedactionsCommand!.Execute();

        result.Should().NotBeNull("Apply All ran the engine");
        result!.Application.SafetyReport.Warnings.Should().Contain(w =>
            w.StartsWith(RedactedCopySafetyPolicy.SourceRepairedNotePrefix, StringComparison.Ordinal));
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task ClosingTheDocument_ClearsTheRepairNotice()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        await vm.LoadDocumentAsync(RepairedPdf());
        vm.RepairNotice.IsOpen.Should().BeTrue("precondition");

        await vm.CloseDocumentCommand.Execute();

        vm.RepairNotice.IsOpen.Should().BeFalse();
    }
}
