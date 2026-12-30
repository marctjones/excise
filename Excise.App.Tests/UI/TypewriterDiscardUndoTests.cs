using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.Views;
using Excise.App.ViewModels;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// Discard Pending Type-over Edits used to throw unsaved work away with no way back (#1813). It is now
/// on the undo stack like every other typewriter edit.
/// </summary>
[Collection("AvaloniaTests")]
public class TypewriterDiscardUndoTests
{
    [FixedAvaloniaFact]
    public async Task DiscardingPendingTypewriterEdits_CanBeUndone_AndRedone()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"excise-twdiscard-{System.Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(path, "Original text");
        try
        {
            var vm = MainWindowViewModelTestFactory.Create();
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
            window.Show();
            await vm.LoadDocumentAsync(path);
            vm.Typewriter.OnTypewriterTextCreated(new PdfRectangle(72, 620, 300, 660), 1);
            var id = vm.Typewriter.TypewriterTextOperations.Single().Id;
            vm.Typewriter.OnTypewriterTextEdited(id, "KEEPME", 1);

            vm.Typewriter.DiscardPendingTypewriterEdits();
            vm.Typewriter.TypewriterTextOperations.Should().BeEmpty("the discard removed the pending edit");
            vm.History.UndoMenuHeader.Should().Be("_Undo Discard type-over edits");

            await vm.History.UndoCommand.Execute();
            vm.Typewriter.TypewriterTextOperations.Should().ContainSingle().Which.Text.Should().Be("KEEPME",
                "undo brings back the discarded edit, text included");

            await vm.History.RedoCommand.Execute();
            vm.Typewriter.TypewriterTextOperations.Should().BeEmpty();
            window.Close();
        }
        finally { try { System.IO.File.Delete(path); } catch { } }
    }

    [FixedAvaloniaFact]
    public async Task DiscardWithNothingPending_AddsNoUndoEntry()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"excise-twdiscard0-{System.Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(path, "Original text");
        try
        {
            var vm = MainWindowViewModelTestFactory.Create();
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
            window.Show();
            await vm.LoadDocumentAsync(path);

            vm.Typewriter.DiscardPendingTypewriterEdits();

            vm.History.CanUndo.Should().BeFalse("nothing was discarded, so there is nothing to undo");
            window.Close();
        }
        finally { try { System.IO.File.Delete(path); } catch { } }
    }
}
