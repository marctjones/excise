using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.Annotations;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Drawing;
using Excise.Fonts;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using SkiaSharp;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// What is placed on a page is picked up with the mouse in the real window: moved (#2752), and cut,
/// copied and pasted (#2643) with the keyboard and the right-click menu.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class AnnotationSelectionTests : IDisposable
{
    private static readonly PdfRectangle Box = new(150, 640, 270, 700);

    private readonly string _dir = Directory.CreateTempSubdirectory("excise-move-").FullName;
    private readonly FakeAnnotationClipboard _clipboard = new();
    private readonly ToastService _toasts = new();
    private readonly List<string> _said = [];
    private MainWindowViewModel _vm = null!;
    private MainWindow _window = null!;
    private PdfViewerControl _viewer = null!;

    public AnnotationSelectionTests() => _toasts.ToastRequested += (_, e) => _said.Add($"{e.Message}|{e.Details}");

    public void Dispose()
    {
        MainTopLevel.View = null;
        _window?.Close();
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private static PdfAnnotation Add(PdfDocument document, string kind) => kind switch
    {
        "Line" => document.AddLineAnnotation(1, 150, 640, 270, 700),
        "Arrow" => document.AddArrowAnnotation(1, 150, 640, 270, 700),
        "Square" => document.AddSquareAnnotation(1, Box),
        "Circle" => document.AddCircleAnnotation(1, Box),
        "Ink" => document.AddInkAnnotation(1, [[(150, 640), (270, 700)]]),
        "Polygon" => document.AddPolygonAnnotation(1, [(150, 640), (270, 640), (210, 700)]),
        "FreeText" => document.AddFreeTextAnnotation(1, Box, "Words"),
        "Note" => document.AddTextAnnotation(1, new PdfRectangle(150, 640, 167, 657), "A note", popupRect: new PdfRectangle(300, 560, 500, 650)),
        "Signature" => document.AddSignaturePicture(1, Box, new byte[4 * 2 * 3], 4, 2, null, "Signature"),
        _ => document.AddStampAnnotation(1, Box, "Approved"),
    };

    /// <summary>Where a press picks it up: on its ink.</summary>
    private static (double X, double Y) On(string kind) => kind switch
    {
        "Square" => (150, 670),
        "Circle" => (210, 700),
        "Polygon" => (200, 640),
        "Note" => (156, 650),
        _ => (210, 670),
    };

    // ── moving (#2752) ──────────────────────────────────────────────────────

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData("Line")]
    [InlineData("Arrow")]
    [InlineData("Square")]
    [InlineData("Circle")]
    [InlineData("Ink")]
    [InlineData("Polygon")]
    [InlineData("FreeText")]
    [InlineData("Stamp")]
    [InlineData("Signature")]
    public async Task DraggingIt_MovesIt_AndOneUndoPutsItBack(string kind)
    {
        await OpenAsync(d => Add(d, kind));
        var before = Only().Rect;
        var (x, y) = On(kind);

        await DragAsync((x, y), (x + 60, y - 40));

        ShouldBeAt(Only(), before, 60, -40);
        _vm.FileState.AnnotationEditsCount.Should().Be(1, "closing or saving a signed file asks first because of it");
        _viewer.SelectionOutline.Should().NotBeNull("it stays selected");

        await _window.PressKeyAsync(Key.Z, RawInputModifiers.Control);
        ShouldBeAt(Only(), before, 0, 0);
        _vm.FileState.AnnotationEditsCount.Should().Be(0);

        await _window.PressKeyAsync(Key.Y, RawInputModifiers.Control);
        var output = Path.Combine(_dir, "out.pdf");
        await _vm.SaveFileAsAsync(output);
        using var saved = PdfDocument.Open(File.ReadAllBytes(output));
        ShouldBeAt(saved.GetPage(1).GetAnnotations().Single(), before, 60, -40);

        await _window.PressKeyAsync(Key.Z, RawInputModifiers.Control);
        ShouldBeAt(Only(), before, 0, 0); // also after a save reopened the file
    }

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(PdfViewMode.SinglePage, 0)]
    [InlineData(PdfViewMode.SinglePage, 90)]
    [InlineData(PdfViewMode.Continuous, 270)]
    public async Task TheOutline_IsOnIt_AndFollowsTheDrag(PdfViewMode mode, int turned)
    {
        await OpenAsync(d => Add(d, "Stamp"));
        _vm.PageLayout.ViewMode = mode;
        _viewer.ViewRotation = turned;
        _vm.ZoomLevel = 0.5; // all of the page in the window, whichever way up
        await PageShownAsync();
        var from = CentreOf(Box);

        _window.MouseMove(from);
        _window.MouseDown(from, MouseButton.Left);
        ShouldBeNear(OutlineCentre(), from);
        var to = from + new Point(37, 22);
        _window.MouseMove(from + new Point(12, 9), RawInputModifiers.LeftMouseButton);
        _window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        ShouldBeNear(OutlineCentre(), to);
        Only().Rect.Should().Be(Box, "it is moved on release");
        _window.MouseUp(to, MouseButton.Left);
        await PageShownAsync();

        ShouldBeNear(CentreOf(Only().Rect), to);
        ShouldBeNear(OutlineCentre(), to);

        await _window.PressKeyAsync(Key.Z, RawInputModifiers.Control);
        await PageShownAsync();
        ShouldBeNear(OutlineCentre(), from);
        await _window.PressEscapeAsync();
        await ClickAsync(210, 670);
        _viewer.SelectionOutline.Should().NotBeNull("the mouse finds it where Undo put it");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Escape_PutsItBack_AndThenSelectsNothing()
    {
        await OpenAsync(d => Add(d, "Stamp"));
        var (a, b) = (WindowPoint(210, 670), WindowPoint(260, 600));
        _window.MouseMove(a);
        _window.MouseDown(a, MouseButton.Left);
        _window.MouseMove(b, RawInputModifiers.LeftMouseButton);
        await _window.PressEscapeAsync();
        _window.MouseUp(b, MouseButton.Left);
        await FlushAsync();

        Only().Rect.Should().Be(Box);
        _vm.AnnotationSelection.Selected.Should().NotBeNull();
        await _window.PressEscapeAsync();
        _vm.AnnotationSelection.Selected.Should().BeNull();
        _viewer.SelectionOutline.Should().BeNull();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ItStaysOnThePage()
    {
        await OpenAsync(d => Add(d, "Stamp"));
        await DragAsync((210, 670), (3, 670));
        Only().Rect.Left.Should().BeApproximately(0, 0.01);
        Only().Rect.Width.Should().BeApproximately(Box.Width, 0.01);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ALockedOne_StaysAndSaysSo()
    {
        await OpenAsync(d => Add(d, "Stamp").SetAnnotationLocked(true));
        await DragAsync((210, 670), (270, 630));

        Only().Rect.Should().Be(Box);
        _said.Should().ContainSingle().Which.Should().StartWith("This annotation is locked|");
        _vm.FileState.AnnotationEditsCount.Should().Be(0);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ADocumentThatForbidsComments_KeepsItWhereItIs_ButLetsItBeCopied()
    {
        const int annotate = 1 << 5;
        await OpenAsync(d => Add(d, "Stamp"), permissions: -4 & ~annotate);
        _vm.Permissions.EnforceDocumentRestrictions = true;

        await DragAsync((210, 670), (270, 630));
        Only().Rect.Should().Be(Box);
        _said.Should().ContainSingle(s => s.Contains("/P bit 6"));

        await _window.PressKeyAsync(Key.C, RawInputModifiers.Control);
        await UntilAsync(() => _clipboard.Annotation != null, "it is on the clipboard");
        await _window.PressKeyAsync(Key.V, RawInputModifiers.Control);
        await _window.PressKeyAsync(Key.X, RawInputModifiers.Control);
        Only().Rect.Should().Be(Box);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ADocumentThatForbidsCopying_LetsItBeCut_WithNothingForOtherApps()
    {
        const int extract = 1 << 4;
        await OpenAsync(d => Add(d, "Stamp"), permissions: -4 & ~extract);
        _vm.Permissions.EnforceDocumentRestrictions = true;
        await ClickAsync(210, 670);

        await _window.PressKeyAsync(Key.C, RawInputModifiers.Control);
        _clipboard.Annotation.Should().BeNull();
        _said.Should().ContainSingle(s => s.Contains("/P bit 5"));

        await _window.PressKeyAsync(Key.X, RawInputModifiers.Control);
        await UntilAsync(() => Annotations().Length == 0, "it is cut");
        _clipboard.HadPicture.Should().BeFalse();
        await _window.PressKeyAsync(Key.V, RawInputModifiers.Control);
        Annotations().Should().ContainSingle();
    }

    /// <summary>An empty box around words, and a note's page, leave the words to the mouse.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TextInsideAnEmptyBox_IsStillSelected()
    {
        await OpenAsync(d => d.AddSquareAnnotation(1, new PdfRectangle(140, 570, 400, 620)));
        await DragAsync((155, 595), (290, 595));

        _vm.TextSelection.Text.Should().Contain("Mark");
        _vm.AnnotationSelection.Selected.Should().BeNull();
        Only().Rect.Should().Be(new PdfRectangle(140, 570, 400, 620));
    }

    // ── cut, copy, paste (#2643) ────────────────────────────────────────────

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData("Stamp", true)]
    [InlineData("Signature", true)]
    [InlineData("Arrow", true)]
    [InlineData("FreeText", false)]
    public async Task CopyAndPaste_WithTheKeyboard(string kind, bool picture)
    {
        await OpenAsync(d => Add(d, kind));
        var before = Only().Rect;
        await ClickAsync(On(kind).X, On(kind).Y);

        await _window.PressKeyAsync(Key.C, RawInputModifiers.Control);
        await UntilAsync(() => _clipboard.Annotation != null, "it is on the clipboard");
        _clipboard.HadPicture.Should().Be(picture);
        _clipboard.Text.Should().Be(picture ? null : "Words");
        _vm.FileState.AnnotationEditsCount.Should().Be(0);

        await _window.PressKeyAsync(Key.V, RawInputModifiers.Control);
        await PageShownAsync();
        Annotations().Should().HaveCount(2);
        ShouldBeAt(Annotations()[1], before, 12, -12);
        _vm.AnnotationSelection.Selected!.Annotation.RawDictionary.Should().BeSameAs(Annotations()[1].RawDictionary, "it can be dragged on from there");

        await _window.PressKeyAsync(Key.Z, RawInputModifiers.Control);
        Only().Rect.Should().Be(before);
        _vm.FileState.AnnotationEditsCount.Should().Be(0);
        await _window.PressKeyAsync(Key.Y, RawInputModifiers.Control);
        Annotations().Should().HaveCount(2);
    }

    /// <summary>One thing is selected at a time: what was pasted replaces the selected text, so Copy is never in doubt.</summary>
    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(PdfViewMode.SinglePage)]
    [InlineData(PdfViewMode.Continuous)]
    public async Task PastingWhileTextIsSelected_SelectsOnlyWhatWasPasted(PdfViewMode mode)
    {
        await OpenAsync(d => Add(d, "Stamp"));
        _viewer.ViewMode = mode;
        await PageShownAsync();
        await ClickAsync(On("Stamp").X, On("Stamp").Y);
        await _window.PressKeyAsync(Key.C, RawInputModifiers.Control);
        await UntilAsync(() => _clipboard.Annotation != null, "it is on the clipboard");
        await DragAsync((155, 595), (290, 595));
        _vm.TextSelection.Text.Should().Contain("Mark");
        _vm.AnnotationSelection.Selected.Should().BeNull("selecting text drops the annotation");

        await _window.PressKeyAsync(Key.V, RawInputModifiers.Control);
        await PageShownAsync();

        Annotations().Should().HaveCount(2);
        _vm.AnnotationSelection.Selected.Should().NotBeNull();
        _vm.TextSelection.Text.Should().BeNullOrEmpty();
        _vm.TextSelection.IsCopyable.Should().BeFalse();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ACutStamp_GoesOntoThePageInView_AndEachUndoTakesOneStepBack()
    {
        await OpenAsync(d => Add(d, "Stamp"));
        await ClickAsync(210, 670);
        await _window.PressKeyAsync(Key.X, RawInputModifiers.Control);
        await UntilAsync(() => Annotations().Length == 0, "it is cut");
        _vm.History.UndoMenuHeader.Should().Contain("Cut stamp");

        _viewer.CurrentPage = 2;
        await PageShownAsync();
        await _window.PressKeyAsync(Key.V, RawInputModifiers.Control);
        Annotations().Should().BeEmpty();
        Annotations(2).Should().ContainSingle().Which.Rect.Should().Be(Box, "it keeps its place on the page");

        var output = Path.Combine(_dir, "out.pdf");
        await _vm.SaveFileAsAsync(output);
        await _window.PressKeyAsync(Key.Z, RawInputModifiers.Control);
        Annotations(2).Should().BeEmpty();
        await _window.PressKeyAsync(Key.Z, RawInputModifiers.Control);
        Only().Rect.Should().Be(Box);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ANote_IsCutAndPasted_FromTheRightClickMenu_WhereTheMenuWasOpened()
    {
        await OpenAsync(d => d.AddReply(1, Add(d, "Note"), "An answer"));
        await ClickAsync(156, 650); // opens its card, which takes the keyboard
        _vm.StickyNotes.StickyNotePopup.Should().NotBeNull();

        await RightClickAndChooseAsync(156, 650, "Cu_t");
        await UntilAsync(() => Annotations().Length == 0, "the note is cut");
        _clipboard.Text.Should().Be("A note");

        await RightClickAndChooseAsync(400, 690, "_Paste");
        await UntilAsync(() => Annotations().Length == 2, "the note comes back with the reply to it");
        var note = Annotations().Single(a => !a.IsReply);
        note.Contents.Should().Be("A note");
        note.Rect.Left.Should().BeApproximately(400, 1);
        note.Rect.Top.Should().BeApproximately(690, 1);
        note.PopupRect.Should().NotBeNull();
        Annotations().Single(a => a.IsReply).Contents.Should().Be("An answer");
    }

    /// <summary>With the caret in the note's card, Cut, Copy and Paste are for its text.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task WhileTheNotesTextIsTyped_TheMenuActsOnTheText()
    {
        await OpenAsync(d => Add(d, "Note"));
        await ClickAsync(156, 650);
        await UntilAsync(() => _window.FocusManager.GetFocusedElement() is TextBox, "the card takes the keyboard");
        _vm.AnnotationSelection.Selected.Should().NotBeNull();

        _vm.CanCopyText.Should().BeFalse("Command-C must reach the card");
        await _window.PressKeyAsync(Key.Back);
        await _window.PressKeyAsync(Key.X, RawInputModifiers.Control);
        Annotations().Should().ContainSingle();
        _clipboard.Annotation.Should().BeNull();

        await _window.PressEscapeAsync();
        await UntilAsync(() => _vm.StickyNotes.StickyNotePopup == null, "Escape closes the card");
        _vm.CanCopyText.Should().BeTrue("the note is still selected, and nothing is being typed");
        await _window.PressKeyAsync(Key.C, RawInputModifiers.Control);
        await UntilAsync(() => _clipboard.Annotation != null, "it is on the clipboard");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Delete_RemovesTheSelectedOne_AndPasteWithNothingCopiedSaysSo()
    {
        await OpenAsync(d => Add(d, "Stamp"));
        await _window.PressKeyAsync(Key.Delete);
        Annotations().Should().ContainSingle("nothing is selected");
        await _window.PressKeyAsync(Key.V, RawInputModifiers.Control);
        _said.Should().ContainSingle().Which.Should().StartWith("Nothing to paste");

        await ClickAsync(210, 670);
        await _window.PressKeyAsync(Key.Delete);
        Annotations().Should().BeEmpty();
        await PageShownAsync();
        _viewer.SelectionOutline.Should().BeNull();
        await _window.PressKeyAsync(Key.Z, RawInputModifiers.Control);
        Annotations().Should().ContainSingle();
    }

    /// <summary>The production clipboard, not the fake: what Copy puts there Paste reads, and other apps find a picture.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TheRealClipboard_HoldsTheAnnotationAndAPicture()
    {
        await OpenAsync(d => Add(d, "Stamp"));
        MainTopLevel.View = _window;
        var clipboard = new AvaloniaAnnotationClipboard();
        (await clipboard.GetAsync()).Should().BeNull();
        using var picture = new SKBitmap(4, 4);

        (await clipboard.SetAsync([1, 2, 3], picture, null)).Should().BeTrue();

        (await clipboard.GetAsync()).Should().Equal(1, 2, 3);
        var data = await _window.Clipboard!.TryGetDataAsync();
        data!.Formats.Should().Contain(DataFormat.Bitmap);
    }

    // ── helpers ─────────────────────────────────────────────────────────────

    private sealed class FakeAnnotationClipboard : IAnnotationClipboard
    {
        internal byte[]? Annotation { get; private set; }
        internal bool HadPicture { get; private set; }
        internal string? Text { get; private set; }

        public Task<bool> SetAsync(byte[] annotation, SKBitmap? picture, string? text)
        {
            (Annotation, HadPicture, Text) = (annotation, picture != null, text);
            return Task.FromResult(true);
        }

        public Task<byte[]?> GetAsync() => Task.FromResult(Annotation);
    }

    private async Task OpenAsync(Action<PdfDocument> add, int? permissions = null)
    {
        var source = Path.Combine(_dir, "in.pdf");
        using (var doc = PdfDocument.CreateNew())
        {
            using (var g = doc.Pages.AddBlank().GetGraphics())
            {
                g.DrawString("Mark these words", PdfFont.Helvetica(18), PdfBrush.Black, 150, 590);
                g.Flush();
            }
            doc.Pages.AddBlank();
            add(doc);
            if (permissions is { } allowed)
                doc.Save(source, new PdfEncryptionOptions { UserPassword = "", OwnerPassword = "owner", Permissions = allowed });
            else
                doc.Save(source);
        }

        _vm = MainWindowViewModelTestFactory.Create(
            thumbnailPrewarmEnabled: false, annotationClipboard: _clipboard, toastService: _toasts);
        _window = new MainWindow(new InMemorySettingsStore()) { DataContext = _vm, Width = 1200, Height = 700 };
        _window.Show();
        _viewer = _window.FindControl<PdfViewerControl>("PdfViewerControl")!;
        await _vm.LoadDocumentAsync(source);
        await PageShownAsync();
        _said.Clear();
    }

    private PdfAnnotation[] Annotations(int page = 1) => _vm.PdfCoreDocument!.GetPage(page).GetAnnotations()
        .Where(a => a.Subtype != PdfAnnotationSubtype.Popup).ToArray();

    private PdfAnnotation Only() => Annotations().Should().ContainSingle().Which;

    private static void ShouldBeAt(PdfAnnotation annotation, PdfRectangle before, double dx, double dy)
    {
        // The mouse moves in whole pixels of a page that is not shown at a whole size.
        annotation.Rect.Left.Should().BeApproximately(before.Left + dx, 1);
        annotation.Rect.Bottom.Should().BeApproximately(before.Bottom + dy, 1);
        annotation.Rect.Width.Should().BeApproximately(before.Width, 0.01);
        annotation.Rect.Height.Should().BeApproximately(before.Height, 0.01);
    }

    private static void ShouldBeNear(Point point, Point expected) =>
        ((Vector)(point - expected)).Length.Should().BeLessThan(1.5, $"{point} is to be at {expected}");

    private Point CentreOf(PdfRectangle rect) =>
        _viewer.TranslatePoint(_viewer.GetViewerPositionForPageRect(1, rect)!.Value.Center, _window)!.Value;

    private Point OutlineCentre()
    {
        _window.UpdateLayout();
        return _viewer.TranslatePoint(_viewer.SelectionOutline!.Value.Center, _window)!.Value;
    }

    private Point WindowPoint(double x, double y)
    {
        var at = _viewer.GetViewerPositionForPageRect(_viewer.CurrentPage, new PdfRectangle(x - 20, y - 20, x + 20, y + 20))!.Value;
        return _viewer.TranslatePoint(at.Center, _window)!.Value;
    }

    private async Task ClickAsync(double x, double y)
    {
        var p = WindowPoint(x, y);
        _window.MouseMove(p);
        _window.MouseDown(p, MouseButton.Left);
        _window.MouseUp(p, MouseButton.Left);
        await FlushAsync();
    }

    private async Task DragAsync((double X, double Y) from, (double X, double Y) to)
    {
        var (a, b) = (WindowPoint(from.X, from.Y), WindowPoint(to.X, to.Y));
        _window.MouseMove(a);
        _window.MouseDown(a, MouseButton.Left);
        _window.MouseMove(a + (b - a) / 2, RawInputModifiers.LeftMouseButton);
        _window.MouseMove(b, RawInputModifiers.LeftMouseButton);
        _window.MouseUp(b, MouseButton.Left);
        await PageShownAsync();
    }

    private async Task RightClickAndChooseAsync(double x, double y, string header)
    {
        await PageShownAsync();
        var p = WindowPoint(x, y);
        _window.MouseMove(p);
        _window.MouseDown(p, MouseButton.Right);
        _window.MouseUp(p, MouseButton.Right);
        var items = _viewer.ContextMenu!.GetLogicalDescendants().OfType<MenuItem>().Where(i => header.Equals(i.Header)).ToList();
        await UntilAsync(() => items.Any(i => i.IsEffectivelyVisible && i.Bounds.Height > 0), $"the right-click menu offers {header}");
        var item = items.Single(i => i.IsEffectivelyVisible);
        var top = TopLevel.GetTopLevel(item)!;
        await FlushAsync();
        var on = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), top)!.Value;
        top.MouseMove(on);
        top.MouseDown(on, MouseButton.Left);
        top.MouseUp(on, MouseButton.Left);
        await FlushAsync();
    }

    private async Task PageShownAsync()
    {
        await FlushAsync();
        if (_viewer.ViewMode == PdfViewMode.SinglePage)
            await ViewerPages.WaitForPageShownAsync(_window, _viewer);
        else
            await AnnotationPlacementAccuracyTests.WaitForContinuousPageRendered(_window, _viewer, _viewer.CurrentPage);
        await FlushAsync();
    }

    private static async Task FlushAsync()
    {
        Dispatcher.UIThread.RunJobs();
        await Task.Yield();
    }

    private async Task UntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            (DateTime.UtcNow < deadline).Should().BeTrue(what);
            _window.UpdateLayout();
            await FlushAsync();
            await Task.Delay(10);
        }
    }
}
