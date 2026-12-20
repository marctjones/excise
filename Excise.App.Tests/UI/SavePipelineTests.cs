using System.Reactive.Linq;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.Views;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// The save pipeline through the Save command itself (#2381): what one save folds into the
/// file, and where it refuses to write. Save As is pinned by TypewriterWorkflowTests,
/// StickyNotePopupWorkflowTests and EditingStateClarityTests.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class SavePipelineTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-save-pipeline-{Guid.NewGuid():N}");

    public SavePipelineTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Save_OnACopy_WritesTypedTextAndAnOpenNote_InOneSave_AndShowsTheReopenedFile()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var source = Path.Combine(_dir, "source.pdf");
        var copy = Path.Combine(_dir, "copy.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(source, "Body");
        var originalBytes = File.ReadAllBytes(source);
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
        window.Show();
        try
        {
            await vm.LoadDocumentAsync(source);
            await vm.SaveFileAsAsync(copy);
            vm.FileState.CurrentFilePath.Should().Be(copy, "fixture: Save now writes in place");

            vm.OnTypewriterTextCreated(new PdfRectangle(72, 600, 400, 660), 1);
            vm.OnTypewriterTextEdited(vm.TypewriterTextOperations.Single().Id, "TYPEDINPLACE", 1);
            await vm.PlaceStickyNoteAsync(1, 100, 700);
            vm.StickyNotePopup!.Text = "Left open at save";
            var shownBefore = vm.PdfCoreDocument;

            await vm.SaveFileCommand.Execute();

            Regex.Matches(MutoolTextExtractor.ExtractPage(copy, 1)!, "TYPEDINPLACE").Count.Should().Be(1);
            using (var saved = PdfDocument.Open(File.ReadAllBytes(copy)))
            {
                var note = saved.GetPage(1).GetAnnotations().Single(a => a.Subtype == PdfAnnotationSubtype.Text);
                note.Contents.Should().Be("Left open at save");
                note.IsOpen.Should().BeTrue("a note left open persists as open (#1788)");
            }
            vm.TypewriterTextOperations.Should().BeEmpty("the typed text is in the file now");
            vm.HasUnsavedDocumentChanges.Should().BeFalse();
            vm.IsSaveFailed.Should().BeFalse();
            vm.PdfCoreDocument.Should().NotBeSameAs(shownBefore, "the save reopened the file and the window shows that instance (#1877)");
            File.ReadAllBytes(source).Should().Equal(originalBytes, "the original is never written");
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Save_OnAnOriginalWithEdits_AsksForANewFile_AndWritesNothingWhenCancelled()
    {
        var source = Path.Combine(_dir, "original.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(source, "Body");
        var originalBytes = File.ReadAllBytes(source);
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var asked = 0;
        vm.PickSavePdfPathOverride = () =>
        {
            asked++;
            return Task.FromResult<string?>(null);
        };
        await vm.LoadDocumentAsync(source);
        vm.OnTypewriterTextCreated(new PdfRectangle(72, 600, 400, 660), 1);
        vm.OnTypewriterTextEdited(vm.TypewriterTextOperations.Single().Id, "NOTWRITTEN", 1);

        await vm.SaveFileCommand.Execute();

        asked.Should().Be(1, "an original is never overwritten: Save becomes Save As");
        File.ReadAllBytes(source).Should().Equal(originalBytes);
        vm.TypewriterTextOperations.Should().ContainSingle("a cancelled Save As keeps the edit pending");
        vm.HasUnsavedDocumentChanges.Should().BeTrue();
    }
}
