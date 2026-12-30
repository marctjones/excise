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
using Excise.Annotations;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.ReferenceTools;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #1647: the open note card is resized by its corner, which the file keeps, and moved by its top
/// strip, which the file does not. Real pointer events; qpdf reads the saved files.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class StickyNoteCardDragTests : IDisposable
{
    private static readonly PdfRectangle Icon = new(150, 600, 167, 617);
    private static readonly PdfRectangle Card = new(150, 527, 370, 617);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-notecard-{Guid.NewGuid():N}");
    private MainWindow? _window;

    public StickyNoteCardDragTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        _window?.Close();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static void RequireQpdf() =>
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed [requires: tool:qpdf]");

    private async Task<(MainWindowViewModel Vm, MainWindow Window)> OpenCardAsync(
        PdfRectangle? card, int rotate = 0, bool continuous = false, PdfAnnotationFlags flags = PdfAnnotationFlags.Print)
    {
        var path = Path.Combine(_dir, "source.pdf");
        using (var document = PdfDocument.Open(TestPdfGenerator.CreateSimplePdf("Note card")))
        {
            if (rotate != 0)
                document.GetPage(1).Dictionary.SetInt("Rotate", rotate);
            var made = document.AddTextAnnotation(1, Icon, "Existing text", popupRect: card);
            made.RawDictionary.SetInt("F", (int)flags);
            document.Save(path);
        }

        var vm = MainWindowViewModelTestFactory.Create();
        _window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        _window.Show();
        await vm.LoadDocumentAsync(path);
        vm.PageLayout.ViewMode = continuous ? PdfViewMode.Continuous : PdfViewMode.SinglePage;
        await SettleAsync(_window);
        if (rotate != 0)
            vm.ZoomLevel = 0.8; // the turned page puts the note low; keep it in the window
        await SettleAsync(_window);
        vm.StickyNotes.ReopenStickyNote(1, Note(vm).Rect);
        await SettleAsync(_window);
        vm.StickyNotes.StickyNotePopup.Should().NotBeNull("precondition: the note's card is open");
        return (vm, _window);
    }

    private static PdfAnnotation Note(MainWindowViewModel vm) =>
        vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Single(a => a.Subtype == PdfAnnotationSubtype.Text);

    private static async Task SettleAsync(Window window)
    {
        for (var i = 0; i < 6; i++) { await Task.Delay(50); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }

    private static Control Part(MainWindow window, string name) =>
        window.GetVisualDescendants().OfType<Control>().Single(c => c.Name == name);

    private static Rect CardInWindow(MainWindow window)
    {
        var host = window.FindControl<Border>("StickyNotePopupHost")!;
        return new Rect(host.TranslatePoint(default, window)!.Value, host.Bounds.Size);
    }

    private static async Task DragAsync(MainWindow window, string part, Vector by)
    {
        var control = Part(window, part);
        var from = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(from + by / 2);
        window.MouseMove(from + by);
        window.MouseUp(from + by, MouseButton.Left);
        await SettleAsync(window);
    }

    private static async Task CloseCardAsync(MainWindowViewModel vm, MainWindow window)
    {
        await window.PressEscapeAsync();
        await SettleAsync(window);
        vm.StickyNotes.StickyNotePopup.Should().BeNull("Escape still closes the card after a drag");
    }

    private static void ShouldBe(PdfRectangle actual, PdfRectangle expected)
    {
        actual.Left.Should().BeApproximately(expected.Left, 0.1);
        actual.Bottom.Should().BeApproximately(expected.Bottom, 0.1);
        actual.Right.Should().BeApproximately(expected.Right, 0.1);
        actual.Top.Should().BeApproximately(expected.Top, 0.1);
    }

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(90, true)]
    [InlineData(180, true)]
    [InlineData(270, false)]
    public async Task DraggingTheCorner_ResizesTheCard_AndTheFileKeepsIt(int rotate, bool continuous)
    {
        RequireQpdf();
        var (vm, window) = await OpenCardAsync(Card, rotate, continuous);
        var before = CardInWindow(window);

        await DragAsync(window, "NoteResizeGrip", new Vector(60, 40));

        var after = CardInWindow(window);
        after.X.Should().BeApproximately(before.X, 1.5, "the top left corner stays put");
        after.Y.Should().BeApproximately(before.Y, 1.5);
        after.Width.Should().BeApproximately(before.Width + 60, 1.5, "the card follows the pointer");
        after.Height.Should().BeApproximately(before.Height + 40, 1.5);

        await CloseCardAsync(vm, window);
        vm.History.UndoMenuHeader.Should().Be("_Undo Resize sticky note");
        var output = Path.Combine(_dir, "resized.pdf");
        await vm.SaveFileAsAsync(output);

        // The drag in points, at the scale the card was drawn at. On a page turned a quarter,
        // the card's height on the screen is its width in the file.
        var turned = rotate is 90 or 270;
        var scale = before.Width / (turned ? Card.Height : Card.Width);
        double width = Card.Width + (turned ? 40 : 60) / scale, height = Card.Height + (turned ? 60 : 40) / scale;
        var saved = QpdfReferenceTool.ListAnnotations(output)!;
        var popup = saved.Single(a => a.Subtype == "Popup");
        (popup.Right - popup.Left).Should().BeApproximately(width, 1);
        (popup.Top - popup.Bottom).Should().BeApproximately(height, 1);
        var note = saved.Single(a => a.Subtype == "Text");
        note.Left.Should().BeApproximately(Icon.Left, 0.1, "the note itself does not move");
        note.Top.Should().BeApproximately(Icon.Top, 0.1);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ResizingAndTyping_AreOneStepToUndoAndRedo()
    {
        var (vm, window) = await OpenCardAsync(Card);
        await DragAsync(window, "NoteResizeGrip", new Vector(50, 30));
        vm.StickyNotes.StickyNotePopup!.Text = "New text";
        await CloseCardAsync(vm, window);
        var resized = Note(vm).PopupRect!.Value;
        resized.Width.Should().BeGreaterThan(Card.Width + 10);

        await vm.History.UndoCommand.Execute();
        Note(vm).Contents.Should().Be("Existing text");
        ShouldBe(Note(vm).PopupRect!.Value, Card);
        vm.History.CanUndo.Should().BeFalse("one step held both");

        await vm.History.RedoCommand.Execute();
        Note(vm).Contents.Should().Be("New text");
        ShouldBe(Note(vm).PopupRect!.Value, resized);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task DraggingTheStrip_MovesTheCardOverTheSidebar_AndChangesNothingInTheDocument()
    {
        var (vm, window) = await OpenCardAsync(Card);
        var documentLeft = window.FindControl<Control>("DocumentArea")!.TranslatePoint(default, window)!.Value.X;
        documentLeft.Should().BeGreaterThan(100, "precondition: the sidebar is open");
        var before = CardInWindow(window);

        var by = new Vector(20 - before.X, 120);
        await DragAsync(window, "NoteMoveStrip", by);

        var after = CardInWindow(window);
        after.X.Should().BeApproximately(20, 1.5, "the card goes over the sidebar");
        after.Y.Should().BeApproximately(before.Y + 120, 1.5);
        after.Size.Should().Be(before.Size);
        var hit = window.InputHitTest(after.TopLeft + new Vector(40, 40)) as Visual;
        hit!.GetSelfAndVisualAncestors().Should().Contain(window.FindControl<Border>("StickyNotePopupHost")!,
            "the card is on top there, not clipped by the document area");

        await CloseCardAsync(vm, window);
        ShouldBe(Note(vm).Rect, Icon);
        ShouldBe(Note(vm).PopupRect!.Value, Card);
        vm.FileState.HasUnsavedChanges.Should().BeFalse("moving the open card is not an edit");
        vm.History.CanUndo.Should().BeFalse();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ACardDraggedPastTheWindow_StaysInReach()
    {
        var (_, window) = await OpenCardAsync(Card);
        await DragAsync(window, "NoteMoveStrip", new Vector(3000, 3000));
        var layer = window.FindControl<Panel>("StickyNoteLayer")!;
        var bounds = new Rect(layer.TranslatePoint(default, window)!.Value, layer.Bounds.Size);
        bounds.Inflate(1).Contains(CardInWindow(window)).Should().BeTrue();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ALockedNote_HasNoCornerToDrag_ButItsCardStillMoves()
    {
        var (vm, window) = await OpenCardAsync(Card, flags: PdfAnnotationFlags.Print | PdfAnnotationFlags.Locked);
        Part(window, "NoteResizeGrip").IsEffectivelyVisible.Should().BeFalse("§12.5.3: Locked keeps the size");
        var before = CardInWindow(window);
        await DragAsync(window, "NoteMoveStrip", new Vector(30, 30));
        CardInWindow(window).X.Should().BeApproximately(before.X + 30, 1.5);
        await CloseCardAsync(vm, window);
        vm.FileState.HasUnsavedChanges.Should().BeFalse();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ANoteWithLockedText_KeepsItsText_AndTheNewSize()
    {
        var (vm, window) = await OpenCardAsync(Card, flags: PdfAnnotationFlags.Print | PdfAnnotationFlags.LockedContents);
        await DragAsync(window, "NoteResizeGrip", new Vector(50, 30));
        await CloseCardAsync(vm, window);
        Note(vm).Contents.Should().Be("Existing text");
        Note(vm).PopupRect!.Value.Width.Should().BeGreaterThan(Card.Width + 10);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ANoteSavedWithoutAWindow_OpensAtTheNormalSize_AndGetsOneWhenResized()
    {
        RequireQpdf();
        var (vm, window) = await OpenCardAsync(card: null);
        ShouldBe(vm.StickyNotes.StickyNotePopup!.DisplayRect, Card);
        await CloseCardAsync(vm, window);
        vm.FileState.HasUnsavedChanges.Should().BeFalse("reading the note adds nothing to the file");

        vm.StickyNotes.ReopenStickyNote(1, Note(vm).Rect);
        await SettleAsync(window);
        await DragAsync(window, "NoteResizeGrip", new Vector(50, 30));
        await CloseCardAsync(vm, window);
        var output = Path.Combine(_dir, "with-window.pdf");
        await vm.SaveFileAsAsync(output);
        QpdfReferenceTool.Check(output)!.Value.Success.Should().BeTrue();
        QpdfReferenceTool.ListAnnotations(output)!.Single(a => a.Subtype == "Popup").Left
            .Should().BeApproximately(Card.Left, 0.1);
        using var reopened = PdfDocument.Open(output);
        reopened.GetPage(1).GetAnnotations().Single(a => a.Subtype == PdfAnnotationSubtype.Text)
            .PopupRect!.Value.Width.Should().BeGreaterThan(Card.Width + 10, "the note is linked to its new window");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task UndoingTheFirstResizeOfANoteWithoutAWindow_TakesTheWindowAway()
    {
        var (vm, window) = await OpenCardAsync(card: null);
        await DragAsync(window, "NoteResizeGrip", new Vector(50, 30));
        await CloseCardAsync(vm, window);
        Note(vm).PopupRect.Should().NotBeNull();
        await vm.History.UndoCommand.Execute();
        vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Should().ContainSingle()
            .Which.PopupRect.Should().BeNull();
        await vm.History.RedoCommand.Execute();
        Note(vm).PopupRect.Should().NotBeNull();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task SavingWithTheResizedCardStillOpen_WritesItsSize()
    {
        RequireQpdf();
        var (vm, window) = await OpenCardAsync(Card);
        await DragAsync(window, "NoteResizeGrip", new Vector(50, 30));
        var output = Path.Combine(_dir, "open.pdf");
        await vm.SaveFileAsAsync(output);
        var popup = QpdfReferenceTool.ListAnnotations(output)!.Single(a => a.Subtype == "Popup");
        (popup.Right - popup.Left).Should().BeGreaterThan(Card.Width + 10);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ANewNote_IsSavedAtTheSizeItWasDraggedTo()
    {
        var (vm, window) = await OpenCardAsync(Card);
        await CloseCardAsync(vm, window);
        await vm.StickyNotes.PlaceStickyNoteAsync(1, 100, 700);
        await SettleAsync(window);
        await DragAsync(window, "NoteResizeGrip", new Vector(50, 30));
        window.KeyTextInput("Typed after the drag");
        await SettleAsync(window);
        await CloseCardAsync(vm, window);
        var made = vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Single(a => a.Contents == "Typed after the drag" && a.Subtype == PdfAnnotationSubtype.Text);
        made.PopupRect!.Value.Width.Should().BeGreaterThan(Card.Width + 10);
        made.PopupRect!.Value.Height.Should().BeGreaterThan(Card.Height + 5);
    }
}
