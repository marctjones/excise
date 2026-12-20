using System.IO;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.TestSupport;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// Pins what opening (or closing) a document clears from the one before it, feature by feature, so the
/// reset can move out of <c>MainWindowViewModel.PrepareDocumentOpen</c> (#2381, design step 6)
/// without a feature keeping the previous document's state. A pending redaction mark that
/// survived an open would point at a page of a different file.
/// </summary>
public class DocumentOpenResetTests
{
    [FixedAvaloniaFact]
    public async Task OpeningAnotherDocument_ClearsEveryFeaturesStateFromThePreviousOne()
    {
        var (first, second, tempDir) = MakeDocuments();
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            await vm.LoadDocumentAsync(first);
            LeaveStateInEveryFeature(vm);

            await vm.LoadDocumentAsync(second);

            AssertNothingFromThePreviousDocument(vm);
            vm.IsDocumentLoaded.Should().BeTrue();
            vm.DocumentName.Should().Be("second.pdf");
            vm.CurrentPageIndex.Should().Be(0);
        }
        finally
        {
            window.Close();
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [FixedAvaloniaFact]
    public async Task AFailedOpen_ClearsEveryFeaturesStateAndLeavesNoDocument()
    {
        var (first, _, tempDir) = MakeDocuments();
        var notAPdf = Path.Combine(tempDir, "not-a-pdf.pdf");
        File.WriteAllText(notAPdf, "this is not a PDF");
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            await vm.LoadDocumentAsync(first);
            LeaveStateInEveryFeature(vm);

            await vm.LoadDocumentAsync(notAPdf);

            AssertNothingFromThePreviousDocument(vm);
            vm.IsDocumentLoaded.Should().BeFalse();
            vm.DocumentName.Should().Be("No document open");
        }
        finally
        {
            window.Close();
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [FixedAvaloniaFact]
    public async Task ClosingTheDocument_ClearsEveryFeaturesState()
    {
        var (first, _, tempDir) = MakeDocuments();
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            await vm.LoadDocumentAsync(first);
            LeaveStateInEveryFeature(vm);
            vm.UnsavedChangesAnswer = () => UnsavedChangesDecision.Discard;

            await vm.CloseDocumentCommand.Execute();

            AssertNothingFromThePreviousDocument(vm);
            vm.IsDocumentLoaded.Should().BeFalse();
        }
        finally
        {
            window.Close();
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void LeaveStateInEveryFeature(MainWindowViewModel vm)
    {
        vm.RedactionWorkflow.MarkArea(
            PdfPageRect.FromContentPoints(1, new PdfRectangle(72, 700, 200, 720)), "SECRET");
        vm.OnTypewriterTextCreated(new PdfRectangle(72, 620, 300, 660), 1);
        vm.ClipboardHistory.Add(new ClipboardEntry { Text = "copied", PageNumber = 1 });
        vm.IsRedactionMode = true;

        vm.RedactionWorkflow.HasPendingRedactions.Should().BeTrue("the setup must leave a pending mark");
        vm.TypewriterTextOperations.Should().NotBeEmpty("the setup must leave a typewriter box");
        vm.CanUndo.Should().BeTrue("the setup must leave an undo step");
        vm.ClipboardHistory.Should().NotBeEmpty();
        vm.IsRedactionMode.Should().BeTrue();
    }

    private static void AssertNothingFromThePreviousDocument(MainWindowViewModel vm)
    {
        vm.RedactionWorkflow.HasPendingRedactions.Should().BeFalse("a pending mark belongs to the previous file");
        vm.RedactionWorkflow.AppliedCount.Should().Be(0);
        vm.TypewriterTextOperations.Should().BeEmpty("a typewriter box belongs to the previous file");
        vm.HasPendingTypewriterEdits.Should().BeFalse();
        vm.CanUndo.Should().BeFalse("undo would replay an edit of the previous file");
        vm.CanRedo.Should().BeFalse();
        vm.ClipboardHistory.Should().BeEmpty();
        vm.IsRedactionMode.Should().BeFalse();
        vm.IsTypewriterMode.Should().BeFalse();
        vm.HasUnsavedDocumentChanges.Should().BeFalse();
        vm.FileState.PendingRedactionsCount.Should().Be(0);
        vm.FileState.TypewriterEditsCount.Should().Be(0);
    }

    private static (string First, string Second, string TempDir) MakeDocuments()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "Excise.OpenResetTests", System.Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var first = Path.Combine(tempDir, "first.pdf");
        var second = Path.Combine(tempDir, "second.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(first, "First document SECRET");
        TestPdfGenerator.CreateSimpleTextPdf(second, "Second document");
        return (first, second, tempDir);
    }
}
