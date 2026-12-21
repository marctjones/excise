using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2455: a text box and a note are typed on the page, the way Preview, Acrobat Reader and
/// Okular do it, with no modal "Enter text" dialog. Real pointer and keyboard input through the
/// headless window. The saved annotations are checked by qpdf's and mutool's own parsers, not
/// only by excise reading back what it wrote.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class OnPageTypingWorkflowTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-2455-{Guid.NewGuid():N}");

    public OnPageTypingWorkflowTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    /// <summary>Fails the test if any dialog asks for text.</summary>
    private sealed class NoPromptDialogService : IUserDialogService
    {
        public Task ShowMessageAsync(string title, string message) => Task.CompletedTask;
        public Task<string?> PromptTextAsync(string title, string message, string? defaultValue = null) =>
            throw new InvalidOperationException($"#2455: no text prompt may open, but '{title}' did");
        public Task<string?> PromptPasswordAsync(string title, string message) => Task.FromResult<string?>(null);
        public Task<bool> ShowConfirmAsync(string title, string message) => Task.FromResult(false);
    }

    /// <summary>Where the tests drag a text box, in PDF points on page 1.</summary>
    private static readonly PdfRectangle Target = new(72, 600, 320, 650);

    private async Task<(MainWindowViewModel Vm, MainWindow Window, PdfViewerControl Viewer)> OpenAsync(bool continuous = false)
    {
        var source = Path.Combine(_dir, "in.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(source, "A page to write on");
        var vm = MainWindowViewModelTestFactory.Create(dialogService: new NoPromptDialogService());
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        await Task.Delay(200);
        await vm.LoadDocumentAsync(source);
        vm.ApplyContinuousScrollPreference(continuous);
        await Task.Delay(400);
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
        if (continuous)
        {
            for (var i = 0; i < 100 && viewer.GetViewerPositionForPageRect(1, Target) is not { Width: > 0 }; i++)
                await SettleAsync(window);
        }
        else
        {
            await SinglePageViewerWaits.WaitForSinglePageLaidOutAsync(window, viewer);
        }
        viewer.ViewMode.Should().Be(continuous ? PdfViewMode.Continuous : PdfViewMode.SinglePage, "fixture sanity");
        return (vm, window, viewer);
    }

    /// <summary>The target's on-screen rect, in window coordinates.</summary>
    private static Rect TargetInWindow(Window window, PdfViewerControl viewer)
    {
        var dips = viewer.GetViewerPositionForPageRect(1, Target)
            ?? throw new InvalidOperationException("fixture sanity: the target page is laid out");
        var topLeft = viewer.TranslatePoint(dips.TopLeft, window)!.Value;
        return new Rect(topLeft, dips.Size);
    }

    private static async Task DragTextBoxAsync(Window window, PdfViewerControl viewer, MainWindowViewModel vm)
    {
        if (!(vm.IsShapeAnnotationMode && vm.ShapeAnnotationKind == ShapeAnnotationKind.FreeText))
            await vm.ToggleFreeTextModeCommand.Execute();
        vm.IsShapeAnnotationMode.Should().BeTrue("precondition: the text box tool is armed");

        var target = TargetInWindow(window, viewer);
        await Dispatcher.UIThread.InvokeAsync(() => window.MouseMove(target.TopLeft));
        await Task.Delay(20);
        await Dispatcher.UIThread.InvokeAsync(() => window.MouseDown(target.TopLeft, MouseButton.Left));
        await Task.Delay(50);
        await Dispatcher.UIThread.InvokeAsync(() => window.MouseMove(target.BottomRight));
        await Task.Delay(50);
        await Dispatcher.UIThread.InvokeAsync(() => window.MouseUp(target.BottomRight, MouseButton.Left));
        await SettleAsync(window);
    }

    private static async Task SettleAsync(Window window)
    {
        for (var i = 0; i < 6; i++) { await Task.Delay(60); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }

    private static async Task ClickAwayAsync(Window window)
    {
        var documentArea = window.FindControl<Control>("DocumentArea")!;
        var b = documentArea.Bounds;
        var local = new Point(Math.Min(10, b.Width - 1), Math.Max(0, b.Height - 10));
        var away = documentArea.TranslatePoint(local, window) ?? local;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(away, MouseButton.Left);
            window.MouseUp(away, MouseButton.Left);
        });
        await SettleAsync(window);
    }

    private static PdfAnnotation[] FreeTexts(MainWindowViewModel vm) =>
        vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Where(a => a.Subtype == PdfAnnotationSubtype.FreeText).ToArray();

    /// <remarks>Drawing tools switch to Single Page view, so the drag is in that view; the note card
    /// test below covers the editor's placement in Continuous view.</remarks>
    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task DraggingATextBox_PutsACaretOnThePage_AndTheTypedTextBecomesAStandardFreeText()
    {
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed [requires: tool:qpdf]");
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        var (vm, window, viewer) = await OpenAsync();

        await DragTextBoxAsync(window, viewer, vm);

        var editor = vm.FreeTextEditor;
        editor.Should().NotBeNull("a dragged text box opens for typing on the page, with no dialog");
        FreeTexts(vm).Should().BeEmpty("nothing is written while the box is being typed");
        editor!.Rect.Left.Should().BeApproximately(Target.Left, 1.5, $"the box is where it was dragged: {editor.Rect}");
        editor.Rect.Top.Should().BeApproximately(Target.Top, 1.5);
        editor.Rect.Right.Should().BeApproximately(Target.Right, 1.5);
        editor.Rect.Bottom.Should().BeApproximately(Target.Bottom, 1.5);

        // The editor lies over the dragged rect on screen, in either view.
        var host = window.FindControl<Border>("FreeTextEditorHost")!;
        host.IsVisible.Should().BeTrue();
        var target = TargetInWindow(window, viewer);
        var hostTopLeft = host.TranslatePoint(default, window)!.Value;
        hostTopLeft.X.Should().BeApproximately(target.X, 3);
        hostTopLeft.Y.Should().BeApproximately(target.Y, 3);
        editor.BoxWidthDips.Should().BeApproximately(target.Width, 3);
        var dipsPerPoint = target.Width / Target.Width;
        editor.FontSizeDips.Should().BeApproximately(AnnotationActions.DefaultFreeTextFontSize * dipsPerPoint, 0.5,
            "the editor's text is the size the saved annotation draws it, at the current zoom");
        var textBox = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "FreeTextBox");
        textBox.IsFocused.Should().BeTrue("the caret is in the box, ready for typing");

        window.KeyTextInput("Call the client (re: $500)");
        await KeyboardTestHelpers.FlushDispatcherAsync();
        editor.Text.Should().Be("Call the client (re: $500)");

        await ClickAwayAsync(window);

        vm.FreeTextEditor.Should().BeNull("clicking away ends editing");
        var annotation = FreeTexts(vm).Should().ContainSingle().Subject;
        annotation.Contents.Should().Be("Call the client (re: $500)");
        annotation.Rect.Normalize().Left.Should().BeApproximately(editor.Rect.Left, 0.01);
        annotation.Rect.Normalize().Top.Should().BeApproximately(editor.Rect.Top, 0.01);
        vm.UndoMenuHeader.Should().Be("_Undo Add text box");

        var output = Path.Combine(_dir, "out.pdf");
        await vm.SaveFileAsAsync(output);
        window.Close();

        var saved = QpdfReferenceTool.ListAnnotations(output);
        saved.Should().NotBeNull("qpdf must parse the saved file");
        saved!.Should().ContainSingle(a => a.Subtype == "FreeText" && a.Contents == "Call the client (re: $500)",
            "qpdf's own parser sees a standard FreeText annotation with the typed text");
        MutoolTextExtractor.ExtractPage(output, 1).Should().Contain("Call the client",
            "mutool draws the annotation's appearance, so another reader shows the typed text");
    }

    [FixedAvaloniaFact]
    public async Task ATextBoxLeftEmpty_IsDiscarded_AndEscapeKeepsTypedText()
    {
        var (vm, window, viewer) = await OpenAsync();

        await DragTextBoxAsync(window, viewer, vm);
        vm.FreeTextEditor.Should().NotBeNull();
        await window.PressEscapeAsync();
        await SettleAsync(window);

        vm.FreeTextEditor.Should().BeNull("Escape ends editing");
        FreeTexts(vm).Should().BeEmpty("a box nobody typed in is one the user backed out of");
        vm.CanUndo.Should().BeFalse("nothing happened to the document");

        await DragTextBoxAsync(window, viewer, vm);
        window.KeyTextInput("Kept by Escape");
        await KeyboardTestHelpers.FlushDispatcherAsync();
        await window.PressEscapeAsync();
        await SettleAsync(window);

        vm.FreeTextEditor.Should().BeNull();
        FreeTexts(vm).Should().ContainSingle(a => a.Contents == "Kept by Escape");
        window.Close();
    }

    [FixedAvaloniaFact]
    public async Task SavingWhileTyping_WritesTheBoxOnce()
    {
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed [requires: tool:qpdf]");
        var (vm, window, viewer) = await OpenAsync();

        await DragTextBoxAsync(window, viewer, vm);
        window.KeyTextInput("Saved mid-typing");
        await KeyboardTestHelpers.FlushDispatcherAsync();

        var output = Path.Combine(_dir, "mid.pdf");
        await vm.SaveFileAsAsync(output);
        await SettleAsync(window);
        await ClickAwayAsync(window);

        QpdfReferenceTool.ListAnnotations(output)!
            .Where(a => a.Subtype == "FreeText").Should().ContainSingle(a => a.Contents == "Saved mid-typing");
        FreeTexts(vm).Should().ContainSingle("closing the box after the save must not add a second copy");
        window.Close();
    }

    [FixedAvaloniaTheory(Timeout = 120000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddNote_OpensAnEmptyCardOnThePage_AndClosedEmptyLeavesNoNote(bool continuous)
    {
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed [requires: tool:qpdf]");
        var (vm, window, viewer) = await OpenAsync(continuous);

        await vm.AddStickyNoteAnnotationCommand.Execute();
        await SettleAsync(window);

        vm.StickyNotePopup.Should().NotBeNull("Add Note opens a card to type in, not a dialog");
        vm.StickyNotePopup!.Text.Should().BeEmpty("a new note starts empty, with no placeholder text");

        // The card sits on its page in either view.
        var card = viewer.GetViewerPositionForPageRect(1, vm.StickyNotePopup.DisplayRect)!.Value;
        var cardInWindow = viewer.TranslatePoint(card.TopLeft, window)!.Value;
        var hostTopLeft = window.FindControl<Border>("StickyNotePopupHost")!.TranslatePoint(default, window)!.Value;
        hostTopLeft.X.Should().BeApproximately(cardInWindow.X, 3);
        hostTopLeft.Y.Should().BeApproximately(cardInWindow.Y, 3);
        await window.PressEscapeAsync();
        await SettleAsync(window);
        vm.StickyNotePopup.Should().BeNull();
        vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Should().NotContain(a => a.Subtype == PdfAnnotationSubtype.Text,
            "a note closed empty is discarded");

        await vm.AddStickyNoteAnnotationCommand.Execute();
        await SettleAsync(window);
        window.KeyTextInput("Ask about clause 4");
        await KeyboardTestHelpers.FlushDispatcherAsync();
        await window.PressEscapeAsync();
        await SettleAsync(window);

        var output = Path.Combine(_dir, "note.pdf");
        await vm.SaveFileAsAsync(output);
        window.Close();

        var saved = QpdfReferenceTool.ListAnnotations(output)!;
        saved.Should().ContainSingle(a => a.Subtype == "Text" && a.Contents == "Ask about clause 4",
            "qpdf's own parser sees a standard Text annotation holding the typed note");
        saved.Should().ContainSingle(a => a.Subtype == "Popup");
    }
}
