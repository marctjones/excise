using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.Annotations;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.ReferenceTools;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #1788 — the interactive sticky-note card: click-to-place, and
/// click-to-reopen an existing note for editing. Since #2455 the Add Note
/// command opens the same card, and a new card starts empty and leaves no
/// note when closed empty.
///
/// <para>#1794 reworked the card itself into a real post-it-sized visual
/// (rendered by <c>AnnotationLook.DrawNote</c> at rest, and by
/// <c>StickyNotePopupView</c> — the SAME fill/border/size/position, no
/// separate dialog, no "Done" button — while editing), and added
/// click-vs-drag: a plain click/release on a RESTING note enters edit in
/// place; a press-and-drag past a small threshold moves it instead. Escape
/// now commits too, alongside the existing click-away.</para>
///
/// <para>Every gesture here is a REAL synthetic pointer/keyboard event
/// (<c>MouseDown</c>/<c>MouseMove</c>/<c>MouseUp</c>/<c>KeyTextInput</c>/
/// <c>PressEscapeAsync</c>) through the actual headless input pipeline —
/// never a direct <c>Command.Execute()</c> or VM method call — the same
/// pattern
/// <see cref="TypewriterWorkflowTests.RealClickInTypewriterMode_PlacesABox_NoDragRequired"/>
/// and <c>AnnotationHoverReadingTests</c> already use, so these count toward
/// <c>gui-interaction-coverage</c>.</para>
/// </summary>
[Collection("AvaloniaTests")]
public class StickyNotePopupWorkflowTests
{
    [FixedAvaloniaFact]
    public async Task RealClickInStickyNoteMode_PlacesAPostItCard_SizedToTheDefault_AndOpensItInEditMode()
    {
        var (sourcePath, _, tempDir) = MakePaths();
        TestPdfGenerator.CreateSimpleTextPdf(sourcePath, "Click to place a note");

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        await Task.Delay(200);

        await vm.LoadDocumentAsync(sourcePath);
        await Task.Delay(400);

        await vm.AnnotationGestures.ToggleStickyNoteToolCommand.Execute();
        vm.AnnotationTools.IsStickyNoteToolActive.Should().BeTrue();

        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl");
        viewer.Should().NotBeNull();
        await ViewerPages.WaitForPageShownAsync(window, viewer!);

        var center = PageCenterInWindow(window, viewer!, vm);
        center.Should().NotBeNull("the overlay must be attached so a page point maps to a window point");

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(center!.Value, MouseButton.Left);
            window.MouseUp(center!.Value, MouseButton.Left);
        });
        for (var i = 0; i < 5; i++) { await Task.Delay(100); window.UpdateLayout(); }

        vm.StickyNotes.StickyNotePopup.Should().NotBeNull(
            "placing a note must open it in edit mode immediately for typing, not just drop a resting card");
        vm.StickyNotes.StickyNotePopup!.Text.Should().BeEmpty("#2455: a new note starts empty, with no placeholder text");
        vm.StickyNotes.StickyNotePopup!.CardWidthDips.Should().BeGreaterThan(0,
            "the editing overlay must be sized from the note's actual rect (#1794) — a zero/default " +
            "size would mean RepositionStickyNotePopup never ran");
        vm.StickyNotes.StickyNotePopup!.CardHeightDips.Should().BeGreaterThan(0);
        vm.PdfCoreDocument!.GetPage(1).GetAnnotations()
            .Should().NotContain(a => a.Subtype == PdfAnnotationSubtype.Text,
                "#2455: nothing is written until the card closes with text in it");

        for (var i = 0; i < 5; i++) { await Task.Delay(50); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        window.KeyTextInput("Placed");
        await KeyboardTestHelpers.FlushDispatcherAsync();
        await window.PressEscapeAsync();
        for (var i = 0; i < 5; i++) { await Task.Delay(50); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }

        var notes = vm.PdfCoreDocument!.GetPage(1).GetAnnotations()
            .Where(a => a.Subtype == PdfAnnotationSubtype.Text).ToList();
        notes.Should().HaveCount(1,
            "a plain click (no drag) in sticky-note mode, then typing, must place exactly one note");

        // #1797: the note's own /Rect is its TRUE ANCHOR — icon-sized, per
        // §12.5.6.4 — and never moves again after this. The real post-it-sized
        // card lives on the linked /Popup's independent /Rect instead
        // (§12.5.6.14), so dragging the card can never look like it silently
        // relocated the note.
        var rect = notes[0].Rect;
        (rect.Right - rect.Left).Should().BeApproximately(PdfAnnotation.TextIconSize, 0.01,
            "the note's own /Rect is its anchor — icon-sized, not the card size");
        (rect.Top - rect.Bottom).Should().BeApproximately(PdfAnnotation.TextIconSize, 0.01);

        var popupRect = notes[0].PopupRect;
        popupRect.Should().NotBeNull("a freshly-placed note must have a linked /Popup with its own /Rect");
        (popupRect!.Value.Right - popupRect.Value.Left).Should().BeApproximately(
            StickyNoteActions.DefaultStickyNoteCardWidth, 0.01,
            "the CARD (the popup's /Rect) must default to the post-it size, not the icon size");
        (popupRect.Value.Top - popupRect.Value.Bottom).Should().BeApproximately(
            StickyNoteActions.DefaultStickyNoteCardHeight, 0.01);
        popupRect.Value.Left.Should().BeApproximately(rect.Left, 0.01,
            "the card must start where the note was placed, same left edge as the anchor");
        popupRect.Value.Top.Should().BeGreaterThanOrEqualTo(rect.Top - 0.01,
            "the card starts at the anchor's top, or higher when it had to move up into the window (#2455)");

        window.Close();
        Cleanup(tempDir);
    }

    [FixedAvaloniaFact]
    public async Task TypingInTheOpenCard_AndClickingAway_CommitsTheText()
    {
        var (sourcePath, _, tempDir) = MakePaths();
        TestPdfGenerator.CreateSimpleTextPdf(sourcePath, "Click to place a note");

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        await Task.Delay(200);

        await vm.LoadDocumentAsync(sourcePath);
        await Task.Delay(400);

        await vm.AnnotationGestures.ToggleStickyNoteToolCommand.Execute();
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl");
        await ViewerPages.WaitForPageShownAsync(window, viewer!);

        var center = PageCenterInWindow(window, viewer!, vm)!.Value;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
        });
        for (var i = 0; i < 5; i++) { await Task.Delay(100); window.UpdateLayout(); }
        vm.StickyNotes.StickyNotePopup.Should().NotBeNull("precondition: the card must be open before typing into it");

        // The card's own code-behind focuses and select-alls its TextBox on
        // open (deferred via Dispatcher.Post) — give it a beat, then type a
        // REAL text-input event. KeyTextInput replaces the selection.
        for (var i = 0; i < 5; i++) { await Task.Delay(50); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        window.KeyTextInput("Please verify the totals on page 3");
        await KeyboardTestHelpers.FlushDispatcherAsync();

        vm.StickyNotes.StickyNotePopup!.Text.Should().Be("Please verify the totals on page 3");

        // Click away: a point on the document area far from the card. A REAL
        // press, driving MainWindow's light-dismiss tunnel handler exactly as
        // a user's next click would.
        var away = AwayFromCenter(window, viewer!);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(away, MouseButton.Left);
            window.MouseUp(away, MouseButton.Left);
        });
        for (var i = 0; i < 5; i++) { await Task.Delay(100); window.UpdateLayout(); }

        vm.StickyNotes.StickyNotePopup.Should().BeNull("clicking away must collapse the card back to its resting rendering");

        var note = vm.PdfCoreDocument!.GetPage(1).GetAnnotations()
            .Single(a => a.Subtype == PdfAnnotationSubtype.Text);
        note.Contents.Should().Be("Please verify the totals on page 3",
            "the typed text must be committed to the actual annotation on click-away");
        note.IsOpen.Should().BeFalse("collapsing the card must clear /Open");

        window.Close();
        Cleanup(tempDir);
    }

    [FixedAvaloniaFact]
    public async Task EscapeCommitsTheOpenCard_SameAsClickingAway()
    {
        // #1794: Escape replaces the old "Done" button as the keyboard-only
        // out — same commit path (StickyNotePopupViewModel.CommitCommand),
        // different trigger.
        var (sourcePath, _, tempDir) = MakePaths();
        TestPdfGenerator.CreateSimpleTextPdf(sourcePath, "Click to place a note");

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        await Task.Delay(200);

        await vm.LoadDocumentAsync(sourcePath);
        await Task.Delay(400);

        await vm.AnnotationGestures.ToggleStickyNoteToolCommand.Execute();
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl");
        await ViewerPages.WaitForPageShownAsync(window, viewer!);

        var center = PageCenterInWindow(window, viewer!, vm)!.Value;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
        });
        for (var i = 0; i < 5; i++) { await Task.Delay(100); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        vm.StickyNotes.StickyNotePopup.Should().NotBeNull("precondition: the card must be open before typing into it");

        window.KeyTextInput("Committed via Escape");
        await KeyboardTestHelpers.FlushDispatcherAsync();

        await window.PressEscapeAsync();
        for (var i = 0; i < 5; i++) { await Task.Delay(50); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }

        vm.StickyNotes.StickyNotePopup.Should().BeNull("Escape must commit and collapse the card, same as clicking away");

        var note = vm.PdfCoreDocument!.GetPage(1).GetAnnotations()
            .Single(a => a.Subtype == PdfAnnotationSubtype.Text);
        note.Contents.Should().Be("Committed via Escape");

        window.Close();
        Cleanup(tempDir);
    }

    [FixedAvaloniaFact]
    public async Task ClickingAnExistingNotesCard_ReopensItInEditMode_PrefilledWithItsCurrentText()
    {
        var (sourcePath, _, tempDir) = MakePaths();
        TestPdfGenerator.CreateSimpleTextPdf(sourcePath, "Existing note fixture");

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        await Task.Delay(200);

        await vm.LoadDocumentAsync(sourcePath);
        await Task.Delay(400);

        // Create the note directly — this test's own subject is reopening a
        // note that already exists, not how it got there.
        await vm.AnnotationGestures.AddStickyNoteAnnotationAsync("Existing note text");
        vm.PdfCoreDocument!.GetPage(1).GetAnnotations()
            .Count(a => a.Subtype == PdfAnnotationSubtype.Text).Should().Be(1, "precondition");

        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl");
        vm.PageLayout.ViewMode = PdfViewMode.SinglePage;
        await ViewerPages.WaitForPageShownAsync(window, viewer!);

        var noteAnnotation = vm.PdfCoreDocument!.GetPage(1).GetAnnotations()
            .Single(a => a.Subtype == PdfAnnotationSubtype.Text);
        // A point well inside the card's top-left corner — valid regardless
        // of the card's actual size (icon-sized pre-#1794, post-it-sized
        // after), as long as it is at least PdfAnnotation.TextIconSize on a
        // side, which #1794's default card comfortably is.
        var pointInsideCardPdf = (
            X: noteAnnotation.Rect.Left + PdfAnnotation.TextIconSize / 2,
            Y: noteAnnotation.Rect.Top - PdfAnnotation.TextIconSize / 2);
        var windowPoint = PdfPointToWindow(window, viewer!, vm, pointInsideCardPdf);
        windowPoint.Should().NotBeNull();

        vm.StickyNotes.StickyNotePopup.Should().BeNull("precondition: nothing open yet");

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(windowPoint!.Value, MouseButton.Left);
            window.MouseUp(windowPoint!.Value, MouseButton.Left);
        });
        for (var i = 0; i < 5; i++) { await Task.Delay(100); window.UpdateLayout(); }

        vm.StickyNotes.StickyNotePopup.Should().NotBeNull(
            "a real plain click (no drag) on an EXISTING note's card must reopen it for " +
            "editing in place — ambient, regardless of which tool is currently active");
        vm.StickyNotes.StickyNotePopup!.Text.Should().Be("Existing note text",
            "the reopened card must be pre-filled with the note's CURRENT text");
        vm.StickyNotes.StickyNotePopup!.Rect.Should().Be(noteAnnotation.Rect,
            "editing in place means the SAME rect — no visual jump to a different position/size");

        window.Close();
        Cleanup(tempDir);
    }

    /// <summary>The middle of a resting note's icon (#2455: at rest a note is only its icon).</summary>
    private static Point IconCenterInWindow(MainWindow window, PdfViewerControl viewer, MainWindowViewModel vm, PdfRectangle iconRect) =>
        PdfPointToWindow(window, viewer, vm,
            (X: iconRect.Left + PdfAnnotation.TextIconSize / 2, Y: iconRect.Top - PdfAnnotation.TextIconSize / 2))!.Value;

    [FixedAvaloniaFact]
    public async Task ShortPressRelease_OnARestingNote_EntersEditInPlace_RectUnchanged()
    {
        // #1794's click-vs-drag disambiguation: a press-and-release with no
        // meaningful movement is a CLICK (edit in place), not a drag.
        var (sourcePath, _, tempDir) = MakePaths();
        TestPdfGenerator.CreateSimpleTextPdf(sourcePath, "Short click fixture");

        var (vm, window, viewer, originalRect) = await PlaceCardThenReturnToRestAsync(sourcePath);
        var iconRect = vm.PdfCoreDocument!.GetPage(1).GetAnnotations()
            .Single(a => a.Subtype == PdfAnnotationSubtype.Text).Rect;
        var iconCenter = IconCenterInWindow(window, viewer, vm, iconRect);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(iconCenter, MouseButton.Left);
            window.MouseUp(iconCenter, MouseButton.Left);
        });
        for (var i = 0; i < 5; i++) { await Task.Delay(100); window.UpdateLayout(); }

        vm.StickyNotes.StickyNotePopup.Should().NotBeNull(
            "a press/release with no movement on a resting note's icon must open it, not move it");
        // originalRect (from PlaceCardThenReturnToRestAsync) is the CARD's rect (the linked
        // /Popup's /Rect): a click opens the card there and changes neither rect.
        vm.StickyNotes.StickyNotePopup!.DisplayRect.Should().Be(originalRect, "the card opens at its /Popup /Rect");

        var note = vm.PdfCoreDocument!.GetPage(1).GetAnnotations()
            .Single(a => a.Subtype == PdfAnnotationSubtype.Text);
        note.PopupRect.Should().Be(originalRect, "a click must never change the card's /Rect");
        note.Rect.Should().Be(iconRect, "a click must never change the note's own /Rect");

        window.Close();
        Cleanup(tempDir);
    }

    [FixedAvaloniaFact]
    public async Task RealDragPastTheThreshold_OnANotesIcon_MovesTheNoteAndItsCard_QpdfIndependentlySeesBoth()
    {
        // CLAUDE.md's no-self-oracle rule: prove the moved rects landed in the SAVED BYTES via
        // qpdf's own independent parse, not just excise's in-memory PdfCoreDocument.
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed [requires: tool:qpdf]");

        var (sourcePath, outputPath, tempDir) = MakePaths();
        TestPdfGenerator.CreateSimpleTextPdf(sourcePath, "Drag fixture");

        var (vm, window, viewer, originalRect) = await PlaceCardThenReturnToRestAsync(sourcePath);
        var originalIconRect = vm.PdfCoreDocument!.GetPage(1).GetAnnotations()
            .Single(a => a.Subtype == PdfAnnotationSubtype.Text).Rect;

        // #2455: at rest the note is its icon, so the icon is what a drag picks up.
        var dragStart = IconCenterInWindow(window, viewer, vm, originalIconRect);
        // Comfortably past PdfViewerControl's 5-DIP click/drag threshold in both axes.
        var dragEnd = new Point(dragStart.X + 60, dragStart.Y + 40);

        await Dispatcher.UIThread.InvokeAsync(() => window.MouseDown(dragStart, MouseButton.Left));
        await Task.Delay(50);
        await Dispatcher.UIThread.InvokeAsync(() => window.MouseMove(dragEnd));
        await Task.Delay(50);
        await Dispatcher.UIThread.InvokeAsync(() => window.MouseUp(dragEnd, MouseButton.Left));
        for (var i = 0; i < 5; i++) { await Task.Delay(100); window.UpdateLayout(); }

        vm.StickyNotes.StickyNotePopup.Should().BeNull("a drag must move the note, not open it");

        var note = vm.PdfCoreDocument!.GetPage(1).GetAnnotations()
            .Single(a => a.Subtype == PdfAnnotationSubtype.Text);
        var movedIcon = note.Rect;
        // Screen right+down maps to PDF right (+X) and down (-Y) — CLAUDE.md's pdfY/screenY rule.
        movedIcon.Left.Should().BeGreaterThan(originalIconRect.Left, "dragging right on screen moves the note right");
        movedIcon.Top.Should().BeLessThan(originalIconRect.Top, "dragging down on screen lowers the note's pdfY");
        (movedIcon.Right - movedIcon.Left).Should().BeApproximately(originalIconRect.Right - originalIconRect.Left, 0.5,
            "a move translates the rect; it must not resize the icon");

        var movedRect = note.PopupRect!.Value;
        (movedRect.Left - originalRect.Left).Should().BeApproximately(movedIcon.Left - originalIconRect.Left, 0.5,
            "the card moves with the note, by the same distance");
        (movedRect.Top - originalRect.Top).Should().BeApproximately(movedIcon.Top - originalIconRect.Top, 0.5);
        (movedRect.Top - movedRect.Bottom).Should().BeApproximately(originalRect.Top - originalRect.Bottom, 0.5,
            "a move must not resize the card");

        await vm.SaveFileAsAsync(outputPath);
        window.Close();

        var annotations = QpdfReferenceTool.ListAnnotations(outputPath);
        annotations.Should().NotBeNull("qpdf must be able to enumerate the saved file's annotations");
        var savedNote = annotations!.Single(a => a.Subtype == "Text");
        Math.Abs(savedNote.Left - movedIcon.Left).Should().BeLessThan(0.5,
            "qpdf's own parse of the saved bytes sees the moved note");
        Math.Abs(savedNote.Top - movedIcon.Top).Should().BeLessThan(0.5);
        var savedPopup = annotations!.Single(a => a.Subtype == "Popup");
        Math.Abs(savedPopup.Left - movedRect.Left).Should().BeLessThan(0.5,
            "qpdf's own parse of the saved bytes sees the moved /Popup /Rect");
        Math.Abs(savedPopup.Top - movedRect.Top).Should().BeLessThan(0.5);

        Cleanup(tempDir);
    }

    [FixedAvaloniaFact]
    public async Task RealMenuClick_EntersStickyNoteMode_AndEscapeCommitsTheNote()
    {
        // The coverage gap #1789's sweep left: the "Place Sticky Note (click
        // page)" menu item is entered via vm.ToggleStickyNoteToolCommand
        // .Execute() everywhere else in this file (fine for the OTHER tests,
        // which are really about the card, not the menu). #1794 removed the
        // old "Done" button this test used to click; Escape is its
        // keyboard-driven replacement, exercised end to end here.
        var (sourcePath, outputPath, tempDir) = MakePaths();
        TestPdfGenerator.CreateSimpleTextPdf(sourcePath, "Click to place a note");

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        await Task.Delay(200);

        await vm.LoadDocumentAsync(sourcePath);
        await Task.Delay(400);

        // "Place Sticky Note (click page)" has no x:Name (MainWindow.axaml:309)
        // — found by its Command binding, same as the coverage inventory does
        // when a static XAML scan cannot otherwise name it.
        var menuItem = window.GetLogicalDescendants().OfType<MenuItem>()
            .FirstOrDefault(m => m.Command == vm.AnnotationGestures.ToggleStickyNoteToolCommand);
        menuItem.Should().NotBeNull("MainWindow.axaml must still bind a menu item to ToggleStickyNoteToolCommand");

        RaisePointerPressRelease(menuItem!, window);
        await KeyboardTestHelpers.FlushDispatcherAsync();
        // As ViewToggleMenuInteractionTests notes: a pointer press/release on a
        // CLOSED menu's item does not itself run the command — the explicit
        // Click event is what a real open-menu selection ultimately raises.
        menuItem!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        await KeyboardTestHelpers.FlushDispatcherAsync();

        vm.AnnotationTools.IsStickyNoteToolActive.Should().BeTrue(
            "a real click on \"Place Sticky Note (click page)\" must enter sticky-note mode");

        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl");
        await ViewerPages.WaitForPageShownAsync(window, viewer!);
        var center = PageCenterInWindow(window, viewer!, vm)!.Value;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
        });
        for (var i = 0; i < 5; i++) { await Task.Delay(100); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        vm.StickyNotes.StickyNotePopup.Should().NotBeNull("precondition: the card must be open before typing into it");

        window.KeyTextInput("Committed via Escape from the menu flow");
        await KeyboardTestHelpers.FlushDispatcherAsync();

        await window.PressEscapeAsync();
        for (var i = 0; i < 5; i++) { await Task.Delay(50); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }

        vm.StickyNotes.StickyNotePopup.Should().BeNull("Escape must collapse the card, same as click-away");

        await vm.SaveFileAsAsync(outputPath);
        using var reopened = PdfDocument.Open(File.ReadAllBytes(outputPath));
        reopened.GetPage(1).GetAnnotations()
            .Single(a => a.Subtype == PdfAnnotationSubtype.Text).Contents
            .Should().Be("Committed via Escape from the menu flow");

        window.Close();
        Cleanup(tempDir);
    }

    [FixedAvaloniaFact]
    public async Task PlaceEditAndSave_SurvivesReload_WithPopupAndOpenState()
    {
        // #1788's end-to-end promise: a note placed and edited through the
        // REAL click/typing gestures, then saved, must round-trip through an
        // independent PdfDocument.Open — /Popup, /Open and the final /Contents
        // all present, not just what excise's own live objects report.
        var (sourcePath, outputPath, tempDir) = MakePaths();
        TestPdfGenerator.CreateSimpleTextPdf(sourcePath, "Round trip fixture");

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        await Task.Delay(200);

        await vm.LoadDocumentAsync(sourcePath);
        await Task.Delay(400);

        await vm.AnnotationGestures.ToggleStickyNoteToolCommand.Execute();
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl");
        await ViewerPages.WaitForPageShownAsync(window, viewer!);

        var center = PageCenterInWindow(window, viewer!, vm)!.Value;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
        });
        for (var i = 0; i < 5; i++) { await Task.Delay(100); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }

        window.KeyTextInput("Final wording for the note");
        await KeyboardTestHelpers.FlushDispatcherAsync();

        // Save WITHOUT clicking away first — proving the pre-save flush (#1788:
        // "a note left open persists as open") carries the still-open card's
        // latest text into the saved file.
        vm.StickyNotes.StickyNotePopup.Should().NotBeNull("precondition: still open when Save runs");
        await vm.SaveFileAsAsync(outputPath);

        using var reopened = PdfDocument.Open(File.ReadAllBytes(outputPath));
        var annotations = reopened.GetPage(1).GetAnnotations();
        var note = annotations.Single(a => a.Subtype == PdfAnnotationSubtype.Text);
        var popup = annotations.Single(a => a.Subtype == PdfAnnotationSubtype.Popup);

        note.Contents.Should().Be("Final wording for the note");
        note.IsOpen.Should().BeTrue("the note was left open at save time and must persist as open");
        popup.IsOpen.Should().BeTrue();

        var parentRef = popup.RawDictionary.GetOptional("Parent");
        (reopened.Resolve(parentRef!) as Excise.Objects.Primitives.PdfDictionary)
            .Should().BeSameAs(note.RawDictionary,
                "/Parent must resolve back to the SAME reloaded /Text dictionary");

        window.Close();
        Cleanup(tempDir);
    }

    [FixedAvaloniaFact]
    public async Task PlaceAndSave_QpdfIndependentlySeesBothTheNoteAndItsPopup()
    {
        // PlaceEditAndSave_SurvivesReload_WithPopupAndOpenState above asks
        // excise's OWN PdfDocument.Open whether the /Parent<->/Popup link
        // round-tripped — proof the writer and reader agree, not proof about
        // the file (CLAUDE.md's no-self-oracle rule, same one #933 applies to
        // pixels). qpdf parses the saved bytes independently and has never
        // heard of PdfAnnotationAuthoring.
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed [requires: tool:qpdf]");

        var (sourcePath, outputPath, tempDir) = MakePaths();
        TestPdfGenerator.CreateSimpleTextPdf(sourcePath, "Qpdf independent check fixture");

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        await Task.Delay(200);

        await vm.LoadDocumentAsync(sourcePath);
        await Task.Delay(400);

        await vm.AnnotationGestures.ToggleStickyNoteToolCommand.Execute();
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl");
        await ViewerPages.WaitForPageShownAsync(window, viewer!);
        var center = PageCenterInWindow(window, viewer!, vm)!.Value;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
        });
        for (var i = 0; i < 5; i++) { await Task.Delay(100); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }

        window.KeyTextInput("Seen independently by qpdf");
        await KeyboardTestHelpers.FlushDispatcherAsync();
        vm.StickyNotes.CommitOpenStickyNotePopup();
        await KeyboardTestHelpers.FlushDispatcherAsync();

        await vm.SaveFileAsAsync(outputPath);
        window.Close();

        var check = QpdfReferenceTool.Check(outputPath);
        check.Should().NotBeNull();
        check!.Value.Success.Should().BeTrue($"qpdf must consider the saved file structurally sound:\n{check.Value.Output}");

        var annotations = QpdfReferenceTool.ListAnnotations(outputPath);
        annotations.Should().NotBeNull("qpdf must be able to enumerate the saved file's annotations");
        annotations!.Should().Contain(a => a.Subtype == "Text" && a.Contents == "Seen independently by qpdf",
            "qpdf's own parser, not excise's, must find the note text in a /Text annotation");
        annotations.Should().Contain(a => a.Subtype == "Popup",
            "qpdf's own parser must find the linked /Popup annotation #1788 authors alongside /Text");

        Cleanup(tempDir);
    }

    /// <summary>
    /// #1842 step 0 (d): <c>InvalidatePageCache</c> — named for the single-page
    /// bitmap cache — also drops the per-page annotation cache hover hit-tests read,
    /// and must keep doing so in continuous view (#1794). A drag moves the card on
    /// the SAME document in place; the cached <see cref="PdfAnnotation"/> wrappers
    /// captured the card's old /Rect, so until the cache is dropped the note hovers
    /// at its old position and not at its new one.
    ///
    /// <para>A bare viewer, not MainWindow: the app's move path also bumps
    /// <c>RenderVersion</c>, which clears the same cache through the continuous
    /// invalidation, and would hide a regression in this one.</para>
    /// </summary>
    [FixedAvaloniaFact]
    public async Task DragThenHover_InContinuousView_InvalidatePageCacheDropsTheStaleAnnotationHitTest()
    {
        const string contents = "Drag-then-hover fixture";
        var fixture = TestPdfGenerator.CreateSimplePdf("Continuous-view sticky note");
        var document = PdfDocument.Open(fixture);
        var pageBox = document.GetPage(1).CropBox.Normalize();
        var icon = new PdfRectangle(pageBox.Left + 120, pageBox.Top - 330, pageBox.Left + 120 + PdfAnnotation.TextIconSize,
            pageBox.Top - 330 + PdfAnnotation.TextIconSize);
        var card = new PdfRectangle(pageBox.Left + 120, pageBox.Top - 380, pageBox.Left + 200, pageBox.Top - 330);
        document.AddTextAnnotation(1, icon, contents, popupRect: card);

        var viewer = new PdfViewerControl();
        var window = new Window { Content = viewer, Width = 900, Height = 700 };
        window.Show();
        viewer.Document = document;
        viewer.ViewMode = PdfViewMode.Continuous;
        try
        {
            var items = viewer.ContinuousPart.ContinuousItems!;
            await Controls.ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 1);

            var border = ContinuousPages.BorderOf(items.ContainerFromIndex(0));
            border.Should().NotBeNull("fixture: page 1's slot border is realized");
            Point ToWindow(double pdfX, double pdfY)
            {
                double scale = PdfViewerControl.PointsToDip * viewer.ZoomLevel;
                return border!.TranslatePoint(
                    new Point((pdfX - pageBox.Left) * scale, (pageBox.Top - pdfY) * scale), window)!.Value;
            }

            string? hovered = null;
            viewer.AnnotationHovered += (_, e) => hovered = e.DisplayText;
            StickyNoteMovedEventArgs? moved = null;
            viewer.StickyNoteMoved += (_, e) =>
            {
                moved = e;
                // What the app's move does to the document: rewrite the note's /Rect and its
                // linked /Popup's in place, then tell the viewer its caches are stale.
                var note = document.GetPage(1).GetAnnotations().Single(a => a.Subtype == PdfAnnotationSubtype.Text);
                var movedNote = document.MoveTextAnnotation(1, note, e.NewIconRect);
                document.MoveTextAnnotationPopup(movedNote, e.NewCardRect);
                viewer.InvalidatePageCache();
            };

            async Task MoveAsync(Point p)
            {
                await Dispatcher.UIThread.InvokeAsync(() => window.MouseMove(p));
                for (int i = 0; i < 4; i++) { await Task.Delay(25); window.UpdateLayout(); }
            }

            // #2455: at rest a note is its icon, so the icon is what hovers and drags.
            var cardCenter = ToWindow((icon.Left + icon.Right) / 2, (icon.Top + icon.Bottom) / 2);
            var offPage = ToWindow(pageBox.Left - 20, pageBox.Top - 100); // the letterbox margin left of the page
            await MoveAsync(offPage);
            await MoveAsync(cardCenter);
            hovered.Should().Contain(contents, "fixture: hovering the resting icon reports the note (and caches the page's annotations)");

            // A real drag, far enough that the new card does not overlap the old one.
            var dragEnd = new Point(cardCenter.X + 160, cardCenter.Y + 120);
            await Dispatcher.UIThread.InvokeAsync(() => window.MouseDown(cardCenter, MouseButton.Left));
            await Task.Delay(50);
            await Dispatcher.UIThread.InvokeAsync(() => window.MouseMove(dragEnd));
            await Task.Delay(50);
            await Dispatcher.UIThread.InvokeAsync(() => window.MouseUp(dragEnd, MouseButton.Left));
            for (int i = 0; i < 4; i++) { await Task.Delay(25); window.UpdateLayout(); }
            moved.Should().NotBeNull("a drag past the threshold on a resting icon in continuous view moves it");
            var newIcon = moved!.NewIconRect;
            (newIcon.Left > icon.Right || newIcon.Top < icon.Bottom).Should().BeTrue(
                "fixture: the moved icon must not overlap the old one, or a stale hit-test could still land");

            var newCenter = ToWindow((newIcon.Left + newIcon.Right) / 2, (newIcon.Top + newIcon.Bottom) / 2);
            await MoveAsync(offPage);
            hovered.Should().BeNull("fixture: off the page nothing is hovered");
            await MoveAsync(newCenter);
            hovered.Should().Contain(contents,
                "after InvalidatePageCache the hover hit-test must see the note where it now is, in continuous view too");
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
            document.Dispose();
        }
    }

    /// <summary>
    /// #1842 step 4: a structural refresh (<c>RefreshContinuousLayout</c>, the path the
    /// app takes after a document mutation, #917/#1651) drops the per-page hit-test
    /// caches through the continuous invalidation alone. <see
    /// cref="DragThenHover_InContinuousView_InvalidatePageCacheDropsTheStaleAnnotationHitTest"/>
    /// pins the other clearing path; here <c>InvalidatePageCache</c> is never called,
    /// so only the continuous invalidation can make the moved note hover.
    /// </summary>
    [FixedAvaloniaFact]
    public async Task MovedInPlace_ThenRefreshContinuousLayout_TheNoteHoversWhereItNowIs()
    {
        const string contents = "Refresh-then-hover fixture";
        var document = PdfDocument.Open(TestPdfGenerator.CreateSimplePdf("Continuous-view refresh"));
        var pageBox = document.GetPage(1).CropBox.Normalize();
        var icon = new PdfRectangle(pageBox.Left + 120, pageBox.Top - 330, pageBox.Left + 120 + PdfAnnotation.TextIconSize,
            pageBox.Top - 330 + PdfAnnotation.TextIconSize);
        var card = new PdfRectangle(pageBox.Left + 120, pageBox.Top - 380, pageBox.Left + 200, pageBox.Top - 330);
        var movedIcon = new PdfRectangle(icon.Left + 200, icon.Bottom - 100, icon.Right + 200, icon.Top - 100);
        document.AddTextAnnotation(1, icon, contents, popupRect: card);

        var viewer = new PdfViewerControl();
        var window = new Window { Content = viewer, Width = 900, Height = 700 };
        window.Show();
        viewer.Document = document;
        viewer.ViewMode = PdfViewMode.Continuous;
        try
        {
            var items = viewer.ContinuousPart.ContinuousItems!;
            string? hovered = null;
            viewer.AnnotationHovered += (_, e) => hovered = e.DisplayText;

            async Task<string?> HoverAsync(PdfRectangle rect)
            {
                await Controls.ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 1);
                var border = ContinuousPages.BorderOf(items.ContainerFromIndex(0));
                border.Should().NotBeNull("fixture: page 1's slot border is realized");
                double scale = PdfViewerControl.PointsToDip * viewer.ZoomLevel;
                var center = border!.TranslatePoint(new Point(
                    ((rect.Left + rect.Right) / 2 - pageBox.Left) * scale,
                    (pageBox.Top - (rect.Top + rect.Bottom) / 2) * scale), window)!.Value;
                var offPage = border.TranslatePoint(new Point(-20 * scale, 100 * scale), window)!.Value;
                await Dispatcher.UIThread.InvokeAsync(() => window.MouseMove(offPage));
                for (int i = 0; i < 4; i++) { await Task.Delay(25); window.UpdateLayout(); }
                await Dispatcher.UIThread.InvokeAsync(() => window.MouseMove(center));
                for (int i = 0; i < 4; i++) { await Task.Delay(25); window.UpdateLayout(); }
                return hovered;
            }

            (await HoverAsync(icon)).Should().Contain(contents, "fixture: the resting icon hovers (and is cached)");

            var note = document.GetPage(1).GetAnnotations().Single(a => a.Subtype == PdfAnnotationSubtype.Text);
            document.MoveTextAnnotation(1, note, movedIcon);
            viewer.RefreshContinuousLayout();
            // The refresh resets the viewer's hover state without raising an event;
            // forget the last reported value too, or a stale one would pass below.
            hovered = null;

            (await HoverAsync(movedIcon)).Should().Contain(contents,
                "after a structural refresh the hover hit-test must see the note where it now is");
            (await HoverAsync(icon)).Should().BeNull("and no longer where it was");
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
            document.Dispose();
        }
    }

    // ── shared workflow helper ───────────────────────────────────────────────

    /// <summary>
    /// Click-to-place a note, type nothing, and click away — leaving a
    /// RESTING note (no card open) at its default placed rect. Drag-to-move
    /// (#1794) only applies to a resting note; several tests below start from
    /// exactly this state.
    /// </summary>
    private static async Task<(MainWindowViewModel Vm, MainWindow Window, PdfViewerControl Viewer, PdfRectangle Rect)>
        PlaceCardThenReturnToRestAsync(string sourcePath)
    {
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        await Task.Delay(200);

        await vm.LoadDocumentAsync(sourcePath);
        await Task.Delay(400);

        await vm.AnnotationGestures.ToggleStickyNoteToolCommand.Execute();
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
        await ViewerPages.WaitForPageShownAsync(window, viewer);

        var center = PageCenterInWindow(window, viewer, vm)!.Value;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
        });
        for (var i = 0; i < 5; i++) { await Task.Delay(100); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        vm.StickyNotes.StickyNotePopup.Should().NotBeNull("precondition: placing opens the card in edit mode");
        // #2455: a new card closed empty leaves no note, so give it text.
        vm.StickyNotes.StickyNotePopup!.Text = "Resting note";

        var away = AwayFromCenter(window, viewer);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(away, MouseButton.Left);
            window.MouseUp(away, MouseButton.Left);
        });
        for (var i = 0; i < 5; i++) { await Task.Delay(100); window.UpdateLayout(); }
        vm.StickyNotes.StickyNotePopup.Should().BeNull("precondition: back to resting before the test's own gesture");

        // #1797: callers use this rect to compute where to click/drag the
        // RESTING CARD on screen — that's the linked /Popup's own /Rect now,
        // not the note's icon-sized anchor (its own /Rect).
        var note = vm.PdfCoreDocument!.GetPage(1).GetAnnotations()
            .Single(a => a.Subtype == PdfAnnotationSubtype.Text);
        var cardRect = note.PopupRect
            ?? throw new InvalidOperationException("precondition: a freshly-placed note must have a linked /Popup");

        return (vm, window, viewer, cardRect);
    }

    private static void RaisePointerPressRelease(Control target, Visual root)
    {
        var pointer = new global::Avalonia.Input.Pointer(
            global::Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
        var pos = new Point(4, 4);
        target.RaiseEvent(new PointerPressedEventArgs(
            target, pointer, root, pos, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
            KeyModifiers.None));
        target.RaiseEvent(new PointerReleasedEventArgs(
            target, pointer, root, pos, 0,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
            KeyModifiers.None, MouseButton.Left));
    }

    // ── shared geometry helpers ──────────────────────────────────────────────

    private static Point? PageCenterInWindow(
        Window window, PdfViewerControl viewer, MainWindowViewModel vm)
    {
        var overlay = viewer.PageCanvas();
        if (overlay == null) return null;
        var page = vm.PdfCoreDocument!.GetPage(1);
        var localCenter = new Point(
            page.VisualWidth * 120.0 / 72.0 / 2.0,
            page.VisualHeight * 120.0 / 72.0 / 2.0);
        return overlay.TranslatePoint(localCenter, window);
    }

    /// <summary>
    /// A point guaranteed to land inside <c>DocumentArea</c> itself — not
    /// derived from the overlay canvas, so it stays valid even when the
    /// note/card sit somewhere the overlay's own geometry would overlap.
    /// Near DocumentArea's bottom-left corner, away from a page-centre note.
    /// </summary>
    private static Point AwayFromCenter(Window window, PdfViewerControl viewer)
    {
        var documentArea = (Control)window.FindControl<Control>("DocumentArea")!;
        var b = documentArea.Bounds;
        var local = new Point(Math.Min(10, b.Width - 1), Math.Max(0, b.Height - 10));
        return documentArea.TranslatePoint(local, window) ?? local;
    }

    private static Point? PdfPointToWindow(
        Window window, PdfViewerControl viewer, MainWindowViewModel vm, (double X, double Y) pdfPoint)
    {
        var overlay = viewer.PageCanvas();
        if (overlay == null) return null;
        var page = vm.PdfCoreDocument!.GetPage(1);
        const double dpi = 120.0;
        var localX = pdfPoint.X * dpi / 72.0;
        // PDF is bottom-left, the overlay canvas is top-left (CLAUDE.md's
        // pdfY/screenY rule) — flip against the page's own height in DIPs.
        var localY = (page.MediaBox.Normalize().Top - pdfPoint.Y) * dpi / 72.0;
        return overlay.TranslatePoint(new Point(localX, localY), window);
    }

    private static (string source, string output, string dir) MakePaths()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "Excise.AppStickyNoteTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        return (Path.Combine(tempDir, "source.pdf"), Path.Combine(tempDir, "output.pdf"), tempDir);
    }

    private static void Cleanup(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch { }
    }
}
