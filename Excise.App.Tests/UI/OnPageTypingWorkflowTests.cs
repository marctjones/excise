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
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Objects.Primitives;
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
        vm.PageLayout.ApplyContinuousScrollPreference(continuous);
        await Task.Delay(400);
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
        if (continuous)
        {
            for (var i = 0; i < 100 && viewer.GetViewerPositionForPageRect(1, Target) is not { Width: > 0 }; i++)
                await SettleAsync(window);
        }
        else
        {
            await ViewerPages.WaitForPageShownAsync(window, viewer);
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
        if (!(vm.AnnotationTools.IsShapeAnnotationMode && vm.AnnotationTools.ShapeAnnotationKind == ShapeAnnotationKind.FreeText))
            await vm.AnnotationTools.ToggleFreeTextModeCommand.Execute();
        vm.AnnotationTools.IsShapeAnnotationMode.Should().BeTrue("precondition: the text box tool is armed");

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

        var editor = vm.Annotations.FreeTextEditor;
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

        vm.Annotations.FreeTextEditor.Should().BeNull("clicking away ends editing");
        var annotation = FreeTexts(vm).Should().ContainSingle().Subject;
        annotation.Contents.Should().Be("Call the client (re: $500)");
        annotation.Rect.Normalize().Left.Should().BeApproximately(editor.Rect.Left, 0.01);
        annotation.Rect.Normalize().Top.Should().BeApproximately(editor.Rect.Top, 0.01);
        vm.History.UndoMenuHeader.Should().Be("_Undo Add text box");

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
        vm.Annotations.FreeTextEditor.Should().NotBeNull();
        await window.PressEscapeAsync();
        await SettleAsync(window);

        vm.Annotations.FreeTextEditor.Should().BeNull("Escape ends editing");
        FreeTexts(vm).Should().BeEmpty("a box nobody typed in is one the user backed out of");
        vm.History.CanUndo.Should().BeFalse("nothing happened to the document");

        await DragTextBoxAsync(window, viewer, vm);
        window.KeyTextInput("Kept by Escape");
        await KeyboardTestHelpers.FlushDispatcherAsync();
        await window.PressEscapeAsync();
        await SettleAsync(window);

        vm.Annotations.FreeTextEditor.Should().BeNull();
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

        await vm.AnnotationGestures.AddStickyNoteAnnotationCommand.Execute();
        await SettleAsync(window);

        vm.StickyNotes.StickyNotePopup.Should().NotBeNull("Add Note opens a card to type in, not a dialog");
        vm.StickyNotes.StickyNotePopup!.Text.Should().BeEmpty("a new note starts empty, with no placeholder text");

        // The card sits on its page in either view.
        var card = viewer.GetViewerPositionForPageRect(1, vm.StickyNotes.StickyNotePopup.DisplayRect)!.Value;
        var cardInWindow = viewer.TranslatePoint(card.TopLeft, window)!.Value;
        var hostTopLeft = window.FindControl<Border>("StickyNotePopupHost")!.TranslatePoint(default, window)!.Value;
        hostTopLeft.X.Should().BeApproximately(cardInWindow.X, 3);
        hostTopLeft.Y.Should().BeApproximately(cardInWindow.Y, 3);
        await window.PressEscapeAsync();
        await SettleAsync(window);
        vm.StickyNotes.StickyNotePopup.Should().BeNull();
        vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Should().NotContain(a => a.Subtype == PdfAnnotationSubtype.Text,
            "a note closed empty is discarded");

        await vm.AnnotationGestures.AddStickyNoteAnnotationCommand.Execute();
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

    /// <summary>
    /// The Mac pass found a finished box drawing its text outside the box: the saved
    /// appearance clips at the dragged rect, so text that needs more lines than the box holds
    /// must grow the box, downward from where it was dragged.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task ATextBoxTypedPastItsHeight_GrowsDownward_AndAnotherReaderShowsEveryLine()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        var (vm, window, viewer) = await OpenAsync();

        await DragTextBoxAsync(window, viewer, vm);
        var editor = vm.Annotations.FreeTextEditor!;
        var lines = new[] { "First line", "Second line", "Third line", "Fourth line", "Fifth line", "Sixth line" };
        editor.Text = string.Join("\n", lines);
        await SettleAsync(window);

        var frame = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "FreeTextFrame");
        frame.Bounds.Height.Should().BeGreaterThan(editor.BoxHeightDips + 1,
            "the editor grows with its text instead of scrolling it out of the box");

        await ClickAwayAsync(window);

        var rect = FreeTexts(vm).Should().ContainSingle().Subject.Rect.Normalize();
        rect.Top.Should().BeApproximately(Target.Top, 1.5, "the box keeps the top edge it was dragged to");
        rect.Left.Should().BeApproximately(Target.Left, 1.5);
        rect.Right.Should().BeApproximately(Target.Right, 1.5);
        rect.Height.Should().BeGreaterThanOrEqualTo(
            PdfAnnotationAuthoring.FreeTextHeightToFit(string.Join("\n", lines), rect.Width, AnnotationActions.DefaultFreeTextFontSize) - 0.01);

        var output = Path.Combine(_dir, "tall.pdf");
        await vm.SaveFileAsAsync(output);
        window.Close();

        var text = MutoolTextExtractor.ExtractPage(output, 1);
        foreach (var line in lines)
            text.Should().Contain(line, "mutool draws the saved appearance, which must not clip the text");
    }

    /// <summary>
    /// Annotate ▸ Sticky Note and the toolbar's Note do what Add Note does when text is selected:
    /// a card beside the selection, not a tool armed to click elsewhere.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task StickyNoteTool_WithTextSelected_OpensTheNoteBesideTheSelection()
    {
        var (vm, window, _) = await OpenAsync();
        vm.TextSelection.PageArea = PdfPageRect.ViewerDips(
            1, x: 120, y: 120, width: 180, height: 30,
            renderDpi: MainWindowViewModel.DefaultViewerRenderDpi);
        vm.TextSelection.Text = "Selected clause";
        vm.TextSelection.HasText.Should().BeTrue("fixture sanity");
        vm.Annotations.TryGetNewStickyNoteAnchor(out _, out var anchorX, out var anchorY).Should().BeTrue();

        await vm.AnnotationGestures.ToggleStickyNoteToolCommand.Execute();
        await SettleAsync(window);

        vm.AnnotationTools.IsStickyNoteToolActive.Should().BeFalse("with a selection the note goes on it, as Add Note does");
        var popup = vm.StickyNotes.StickyNotePopup;
        popup.Should().NotBeNull();
        popup!.Text.Should().BeEmpty();
        popup.Rect.Left.Should().BeApproximately(anchorX, 0.5, "the note is anchored at the selection");
        popup.Rect.Top.Should().BeApproximately(anchorY, 0.5);
        await window.PressEscapeAsync();
        await SettleAsync(window);

        vm.TextSelection.PageArea = null;
        vm.TextSelection.Text = string.Empty;
        await vm.AnnotationGestures.ToggleStickyNoteToolCommand.Execute();
        vm.AnnotationTools.IsStickyNoteToolActive.Should().BeTrue("without a selection it arms the click-to-place tool");
        await vm.AnnotationGestures.ToggleStickyNoteToolCommand.Execute();
        vm.AnnotationTools.IsStickyNoteToolActive.Should().BeFalse("choosing it again turns it off");
        window.Close();
    }

    /// <summary>The Mac pass found a note placed near the window's edge opening partly off-screen.</summary>
    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task ANewNoteNearTheWindowEdge_OpensInView_AndIsSavedWhereItWasTyped()
    {
        var (vm, window, viewer) = await OpenAsync();
        vm.ZoomLevel = 3.0;
        await SettleAsync(window);

        // Click-to-place at the page's right edge, which at 300 % is far outside the window.
        var page = vm.PdfCoreDocument!.GetPage(1);
        var media = page.MediaBox.Normalize();
        await vm.StickyNotes.PlaceStickyNoteAsync(1, media.Right - 10, media.Top - 300);
        await SettleAsync(window);

        var host = window.FindControl<Border>("StickyNotePopupHost")!;
        var area = window.FindControl<Control>("DocumentArea")!;
        var hostInArea = host.TranslatePoint(default, area)!.Value;
        hostInArea.X.Should().BeGreaterThanOrEqualTo(0);
        (hostInArea.X + host.Bounds.Width).Should().BeLessThanOrEqualTo(area.Bounds.Width + 0.5,
            "a new card opens fully inside the window");

        // It is on the page where the card was drawn, so the saved card is where it was typed.
        var displayRect = vm.StickyNotes.StickyNotePopup!.DisplayRect;
        var card = viewer.GetViewerPositionForPageRect(1, displayRect)!.Value;
        var cardInArea = viewer.TranslatePoint(card.TopLeft, area)!.Value;
        hostInArea.X.Should().BeApproximately(cardInArea.X, 3);
        hostInArea.Y.Should().BeApproximately(cardInArea.Y, 3);

        window.KeyTextInput("Edge note");
        await KeyboardTestHelpers.FlushDispatcherAsync();
        await window.PressEscapeAsync();
        await SettleAsync(window);
        var note = page.GetAnnotations().Should().ContainSingle(a => a.Subtype == PdfAnnotationSubtype.Text).Subject;
        note.PopupRect.Should().NotBeNull();
        note.PopupRect!.Value.Normalize().Left.Should().BeApproximately(displayRect.Normalize().Left, 0.01);
        displayRect.Normalize().Right.Should().BeLessThan(media.Right - 10, "the card moved left, into view");
        window.Close();
    }

    /// <summary>
    /// A note excise saves is a spec Text annotation (ISO 32000-2 §12.5.6.4) with a linked Popup
    /// (§12.5.6.14), read back with qpdf's own parser: closed (/Open false), the /Note icon,
    /// NoZoom and NoRotate set, a modification date, and a /Popup whose /Parent points back and
    /// whose /Rect is where the card opens.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task ASavedNote_IsASpecTextAnnotation_WithALinkedPopup()
    {
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed [requires: tool:qpdf]");
        var (vm, window, _) = await OpenAsync();
        await vm.AnnotationGestures.AddStickyNoteAnnotationCommand.Execute();
        await SettleAsync(window);
        var cardRect = vm.StickyNotes.StickyNotePopup!.DisplayRect.Normalize();
        window.KeyTextInput("Spec note");
        await KeyboardTestHelpers.FlushDispatcherAsync();
        await window.PressEscapeAsync();
        await SettleAsync(window);
        var output = Path.Combine(_dir, "spec-note.pdf");
        await vm.SaveFileAsAsync(output);
        window.Close();

        var qpdf = QpdfReferenceTool.JsonKey(output, "qpdf");
        qpdf.Should().NotBeNull("qpdf must parse the saved file");
        var objects = qpdf!.Value[1].EnumerateObject()
            .Where(o => o.Value.TryGetProperty("value", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Object)
            .ToDictionary(o => o.Name.Replace("obj:", ""), o => o.Value.GetProperty("value"));
        var text = objects.Single(o => o.Value.TryGetProperty("/Subtype", out var st) && st.GetString() == "/Text");
        var note = text.Value;
        note.GetProperty("/Open").GetBoolean().Should().BeFalse("a closed note is saved closed (Table 172 /Open)");
        note.GetProperty("/Name").GetString().Should().Be("/Note", "Table 172: /Note is the icon");
        var flags = note.GetProperty("/F").GetInt32();
        (flags & 8).Should().Be(8, "§12.5.6.4: a Text annotation behaves as NoZoom");
        (flags & 16).Should().Be(16, "§12.5.6.4: a Text annotation behaves as NoRotate");
        note.TryGetProperty("/M", out _).Should().BeTrue("the annotation records when it was modified");
        note.GetProperty("/Contents").GetString().Should().Contain("Spec note");

        var popupRef = note.GetProperty("/Popup").GetString()!;
        var popup = objects[popupRef];
        popup.GetProperty("/Subtype").GetString().Should().Be("/Popup");
        popup.GetProperty("/Parent").GetString().Should().Be(text.Key, "§12.5.6.14: the popup's /Parent is the note");
        var rect = popup.GetProperty("/Rect").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        rect[0].Should().BeApproximately(cardRect.Left, 0.01, "the popup's /Rect is where the card opened");
        rect[3].Should().BeApproximately(cardRect.Top, 0.01);
    }

    /// <summary>
    /// Preferences: Open notes on hover (#2455, off by default). On, resting the pointer on a
    /// note's icon opens its card for reading and leaving closes it; a card the user clicked
    /// into stays. Off, hovering does nothing: a click opens a note, as §12.5.6.4 describes.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task OpenNotesOnHover_OpensTheCardOnTheIcon_AndClosesItOnLeave()
    {
        var (vm, window, _) = await OpenAsync();
        await vm.AnnotationGestures.AddStickyNoteAnnotationAsync("Hover me");
        await SettleAsync(window);
        var note = vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Single(a => a.Subtype == PdfAnnotationSubtype.Text);
        var previousDelay = StickyNoteActions.HoverCloseDelay;
        StickyNoteActions.HoverCloseDelay = TimeSpan.FromMilliseconds(20);
        try
        {
            vm.StickyNotes.OpenOnHover.Should().BeFalse("off by default");
            await vm.StickyNotes.HoveredCommand.Execute(new StickyNoteHoveredEventArgs(1, note.Rect));
            vm.StickyNotes.StickyNotePopup.Should().BeNull("with the setting off, hovering opens nothing");

            vm.StickyNotes.OpenOnHover = true;
            await vm.StickyNotes.HoveredCommand.Execute(new StickyNoteHoveredEventArgs(1, note.Rect));
            await SettleAsync(window);
            vm.StickyNotes.StickyNotePopup.Should().NotBeNull("resting on the icon opens the card");
            vm.StickyNotes.StickyNotePopup!.Text.Should().Be("Hover me");
            window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "NoteTextBox").IsFocused
                .Should().BeFalse("a card opened by hover is for reading; it takes focus only when clicked");

            await vm.StickyNotes.HoveredCommand.Execute(new StickyNoteHoveredEventArgs(0, null));
            for (var i = 0; i < 40 && vm.StickyNotes.StickyNotePopup != null; i++) await Task.Delay(25);
            vm.StickyNotes.StickyNotePopup.Should().BeNull("leaving the icon closes a card opened by hover");
            vm.History.CanUndo.Should().BeTrue("fixture sanity: the note's add");
            vm.History.UndoMenuHeader.Should().Be("_Undo Add sticky note", "reading a note by hover is not an edit");

            await vm.StickyNotes.HoveredCommand.Execute(new StickyNoteHoveredEventArgs(1, note.Rect));
            vm.StickyNotes.StickyNotePopup!.OpenedByHover = false; // what clicking into the card does
            await vm.StickyNotes.HoveredCommand.Execute(new StickyNoteHoveredEventArgs(0, null));
            await Task.Delay(200);
            vm.StickyNotes.StickyNotePopup.Should().NotBeNull("a card the user clicked into stays open for editing");
        }
        finally
        {
            StickyNoteActions.HoverCloseDelay = previousDelay;
            window.Close();
        }
    }
}
