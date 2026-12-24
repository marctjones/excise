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
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using SkiaSharp;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// Each annotation tool used as a person uses it, with only the mouse and the keyboard on the real
/// window: pick the tool, draw or type, put the tool down, delete, undo, save and open again; and
/// every tool followed by every other one.
/// </summary>
/// <remarks>Where a gesture lands, to the point, is <see cref="AnnotationToolPlacementSweepTests"/>' job.</remarks>
[Collection("AvaloniaTests")]
public sealed class AnnotationToolUsabilityTests : IDisposable
{
    private const string Text = "Mark these words";

    /// <summary>Where the tools draw, in points; the words are below it.</summary>
    private static readonly PdfRectangle Area = new(150, 640, 270, 700);

    private static readonly (double X, double Y) Blank = (400, 690);

    private readonly string _dir = Directory.CreateTempSubdirectory("excise-tools-").FullName;
    private MainWindowViewModel _vm = null!;
    private MainWindow _window = null!;
    private PdfViewerControl _viewer = null!;

    public void Dispose()
    {
        _window?.Close();
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    // ── the tools ───────────────────────────────────────────────────────────

    private static readonly string[] AnnotationTools =
    [
        "Highlight", "Underline", "StrikeOut", "Squiggly", "Square", "Circle", "FreeText", "ImageStamp",
        "Ink", "Line", "Arrow", "Polygon", "PolyLine", "StickyNote", "Approved", "Check", "Today's Date",
    ];

    /// <summary>The other tools that own the page's clicks; they add no annotation.</summary>
    private static readonly string[] OtherTools = ["Select", "Add Text", "Redact"];

    /// <summary>
    /// One tool for each way of working on the page. The rest share a gesture with one of these;
    /// all twenty against each other take two minutes, so to try that put them all here.
    /// </summary>
    private static readonly string[] OneOfEachGesture =
        ["Highlight", "Square", "FreeText", "Ink", "Line", "PolyLine", "StickyNote", "Check", .. OtherTools];

    public static TheoryData<string> Tools() => new(AnnotationTools);

    private static PdfAnnotationSubtype SubtypeOf(string tool) => tool switch
    {
        "Highlight" => PdfAnnotationSubtype.Highlight,
        "Underline" => PdfAnnotationSubtype.Underline,
        "StrikeOut" => PdfAnnotationSubtype.StrikeOut,
        "Squiggly" => PdfAnnotationSubtype.Squiggly,
        "Square" => PdfAnnotationSubtype.Square,
        "Circle" => PdfAnnotationSubtype.Circle,
        "FreeText" => PdfAnnotationSubtype.FreeText,
        "Ink" => PdfAnnotationSubtype.Ink,
        "Line" or "Arrow" => PdfAnnotationSubtype.Line,
        "Polygon" => PdfAnnotationSubtype.Polygon,
        "PolyLine" => PdfAnnotationSubtype.PolyLine,
        "StickyNote" => PdfAnnotationSubtype.Text,
        _ => PdfAnnotationSubtype.Stamp,
    };

    private Button ButtonOf(string tool) => _window.FindControl<Button>(tool switch
    {
        "Select" => "ToolbarSelectTextButton",
        "Add Text" => "ToolbarTypeButton",
        "Redact" => "ToolbarRedactButton",
        "Approved" or "Check" or "Today's Date" => "AnnotationToolbarStampButton",
        _ => $"AnnotationToolbar{tool}Button",
    })!;

    private async Task PickAsync(string tool, bool byKeyboard = false)
    {
        var button = ButtonOf(tool);
        await PressAsync(button, byKeyboard);
        if (button.Flyout is Flyout { Content: Panel choices })
        {
            await UntilAsync(() => choices.IsEffectivelyVisible, "the Stamp list opens");
            var choice = choices.Children.OfType<Button>().Single(b => tool.Equals(b.Content));
            choice.BringIntoView();
            await PressAsync(choice, byKeyboard);
            await UntilAsync(() => !button.Flyout.IsOpen, "a choice closes the Stamp list");
        }
        await FlushAsync();
        await PageShownAsync();
    }

    private async Task PressAsync(Button button, bool byKeyboard)
    {
        if (byKeyboard)
        {
            button.Focus(NavigationMethod.Tab).Should().BeTrue($"{button.Name ?? button.Content} takes the keyboard");
            var top = TopLevel.GetTopLevel(button)!;
            top.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            top.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            await FlushAsync();
        }
        else
        {
            await ClickAsync(button);
        }
    }

    /// <summary>The tool's own gesture, started but not finished where it can be left so.</summary>
    private async Task BeginAsync(string tool)
    {
        if (tool is "Polygon" or "PolyLine")
        {
            await ClickPageAsync(Area.Left, Area.Bottom);
            await ClickPageAsync(Area.Right, Area.Bottom);
            await ClickPageAsync(Area.Right, Area.Top);
        }
        else
        {
            await UseAsync(tool);
        }
    }

    /// <summary>The tool's own gesture, start to finish, as the status bar or habit tells a person to do it.</summary>
    private async Task UseAsync(string tool, bool byKeyboard = false)
    {
        switch (tool)
        {
            case "Highlight" or "Underline" or "StrikeOut" or "Squiggly":
                var letters = _vm.PdfCoreDocument!.GetPage(1).Letters;
                var (first, last) = (letters[0].GlyphRectangle, letters[^1].GlyphRectangle);
                await DragPageAsync((first.Left + 1, (first.Bottom + first.Top) / 2), (last.Right - 1, (first.Bottom + first.Top) / 2));
                break;
            case "Polygon" or "PolyLine":
                await BeginAsync(tool);
                if (byKeyboard)
                    await _window.PressEnterAsync();
                else
                    await ClickPageAsync(Area.Right, Area.Top); // the second click of a double-click
                break;
            case "StickyNote" or "Check" or "Today's Date":
                await ClickPageAsync((Area.Left + Area.Right) / 2, (Area.Bottom + Area.Top) / 2);
                break;
            default:
                await DragPageAsync((Area.Left, Area.Top), (Area.Right, Area.Bottom));
                break;
        }
        if (tool is "FreeText" or "StickyNote")
        {
            await UntilAsync(() => _window.FocusManager.GetFocusedElement() is TextBox, $"{tool} takes typing at once");
            await _window.TypeTextAsync("Typed");
            await _window.PressEscapeAsync();
        }
        await FlushAsync();
    }

    // ── tests ───────────────────────────────────────────────────────────────

    [FixedAvaloniaTheory(Timeout = 60000)]
    [MemberData(nameof(Tools))]
    public async Task ByMouse_DrawPutTheToolDownDeleteUndoSaveAndReopen(string tool)
    {
        await OpenAsync();
        await PickAsync(tool);
        ButtonOf(tool).Classes.Should().Contain("active", "the toolbar shows which tool is on");

        await UseAsync(tool);
        await ClickAsync(ButtonOf("Select"));

        _vm.ArmedAnnotationTool.Should().BeNull("Select puts the tool down");
        ShouldHaveOnly(tool);

        await UseTheReadingToolOnThePageAsync();
        ShouldHaveOnly(tool);

        // Delete it from its right-click menu, and take that back.
        var on = PointOn(Annotations().Single());
        await RightClickAndChooseAsync(on, "_Delete Annotation");
        await UntilAsync(() => Annotations().Length == 0, "Delete Annotation deletes it");
        await _window.PressKeyAsync(Key.Z, RawInputModifiers.Control);
        await UntilAsync(() => Annotations().Length == 1, "Ctrl+Z brings it back");

        await ShouldSurviveSavingAsync(tool);
    }

    [FixedAvaloniaTheory(Timeout = 60000)]
    [MemberData(nameof(Tools))]
    public async Task ByKeyboard_PickFinishPutTheToolDownUndoAndRedo(string tool)
    {
        await OpenAsync();
        await PickAsync(tool, byKeyboard: true);
        await UseAsync(tool, byKeyboard: true);

        await _window.PressEscapeAsync();
        await FlushAsync();
        _vm.ArmedAnnotationTool.Should().BeNull("Escape puts the tool down");
        ShouldHaveOnly(tool);

        await _window.PressKeyAsync(Key.Z, RawInputModifiers.Control);
        await UntilAsync(() => Annotations().Length == 0, "Ctrl+Z takes it back");
        await _window.PressKeyAsync(Key.Y, RawInputModifiers.Control);
        await UntilAsync(() => Annotations().Length == 1, "Ctrl+Y puts it on again");
        ShouldHaveOnly(tool);
    }

    /// <summary>
    /// One long sitting that goes from every kind of tool straight to every other: what the last tool drew
    /// is kept, also when it was not finished, and only the new tool draws.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 240000)]
    public async Task EveryKindOfTool_TakesOverFromEveryOther_AndWhatWasDrawnIsKept()
    {
        await OpenAsync();
        string? from = null;
        foreach (var to in EveryPairOf(OneOfEachGesture))
        {
            await PickAsync(to);
            if (from != null)
                ShouldHaveDrawn(from, $"switching from {from} to {to} keeps what was drawn");
            await ClearAsync();

            await BeginAsync(to);
            if (to is "Polygon" or "PolyLine" or "Check" or "Today's Date")
                Annotations().Should().BeEmpty($"after {from}, {to} waits for the shape to be finished, or the mark moved");
            else
                ShouldHaveDrawn(to, $"after {from}, only {to} draws");
            if (to == "Select")
                await ClickPageAsync(Blank.X, Blank.Y); // or the next tool would act on the selected words
            from = to;
        }
    }

    /// <summary>A walk over the tools in which every one is followed at least once by every other.</summary>
    private static IEnumerable<string> EveryPairOf(string[] tools)
    {
        for (var i = 0; i < tools.Length; i++)
        {
            for (var j = i + 1; j < tools.Length; j++)
            {
                yield return tools[i];
                yield return tools[j];
            }
            if (i < tools.Length - 1)
                yield return tools[i];
        }
    }

    private void ShouldHaveDrawn(string tool, string because)
    {
        if (OtherTools.Contains(tool))
            Annotations().Should().BeEmpty(because);
        else
            Annotations().Should().ContainSingle(because).Which.Subtype.Should().Be(SubtypeOf(tool), because);
    }

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData("Line")]
    [InlineData("Arrow")]
    public async Task ALine_CanBeDrawnByTwoClicks_AndEscapeDropsAFirstClick(string tool)
    {
        await OpenAsync();
        await PickAsync(tool);

        await ClickPageAsync(Area.Left, Area.Top);
        await _window.PressEscapeAsync();
        _vm.ArmedAnnotationTool.Should().NotBeNull("the first Escape drops the click, not the tool");

        await ClickPageAsync(Area.Left, Area.Top);
        Annotations().Should().BeEmpty("a line needs its other end");
        await ClickPageAsync(Area.Right, Area.Bottom);

        var line = Annotations().Should().ContainSingle().Which.LineEndpoints!.Value;
        line.X1.Should().BeApproximately(Area.Left, 1);
        line.Y1.Should().BeApproximately(Area.Top, 1);
        line.X2.Should().BeApproximately(Area.Right, 1);
        line.Y2.Should().BeApproximately(Area.Bottom, 1);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task APolygon_ClosesOnItsFirstCorner()
    {
        await OpenAsync();
        var button = ButtonOf("Polygon");
        var before = button.TranslatePoint(default, _window);
        await PickAsync("Polygon");
        // The theme shrinks a pressed button for a moment, so wait for it to be back.
        await UntilAsync(() => button.TranslatePoint(default, _window) == before,
            "the hint must not push the button from under the pointer");
        await BeginAsync("Polygon");
        _window.FindControl<TextBlock>("ToolContextHintText")!.IsEffectivelyVisible.Should().BeTrue("the page says how to finish");

        await ClickPageAsync(Area.Left, Area.Bottom);

        Annotations().Should().ContainSingle().Which.Vertices.Should().HaveCount(3);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AnUnfinishedPolyline_IsKeptBySaving_AndStaysOnItsPageWhenThePageIsTurned()
    {
        await OpenAsync();
        await PickAsync("PolyLine");
        await BeginAsync("PolyLine");
        for (var i = 0; i < 6 && _vm.CurrentPageIndex == 0; i++) // it scrolls to the foot of the page first
            await _window.PressKeyAsync(Key.PageDown);
        _vm.CurrentPageIndex.Should().Be(1);
        ShouldHaveOnly("PolyLine");
        _vm.PdfCoreDocument!.GetPage(2).GetAnnotations().Should().BeEmpty();

        await ClearAsync();
        _vm.CurrentPageIndex = 0;
        await PageShownAsync();
        await BeginAsync("PolyLine");
        await ShouldSurviveSavingAsync("PolyLine");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task HiddenAnnotations_LeaveNothingOnThePage_WhileAToolIsOnOrNot()
    {
        await OpenAsync();
        await PickAsync("Line");
        using var empty = await CaptureAsync();
        await PickAsync("Square");
        await UseAsync("Square");
        var on = PointOn(Annotations().Single());
        await PickAsync("Line");
        using (var shown = await CaptureAsync())
        {
            var (x, y) = ViewerPixel((Area.Left + Area.Right) / 2, (Area.Bottom + Area.Top) / 2);
            shown.GetPixel(x, y).Should().Be(empty.GetPixel(x, y), "nothing is laid over an annotation");
            AnnotationPlacementAccuracyTests.ChangedBounds(empty, shown).Width.Should().BeGreaterThan(0, "the square itself is drawn");
        }

        _vm.ToggleAnnotationsCommand.Execute().Subscribe();
        using (var hidden = await CaptureAsync())
            AnnotationPlacementAccuracyTests.ChangedBounds(empty, hidden).Should().Be(default(Rect), "a hidden annotation leaves nothing");

        await ClickAsync(ButtonOf("Select"));
        await PageShownAsync();
        _window.MouseMove(on());
        await FlushAsync();
        _viewer.LockBadgeAnnotation.Should().BeNull("there is nothing there to lock");
    }

    // ── the page ────────────────────────────────────────────────────────────

    private async Task OpenAsync()
    {
        var source = Path.Combine(_dir, "in.pdf");
        var picture = Path.Combine(_dir, "picture.png");
        using (var doc = PdfDocument.CreateNew())
        {
            using (var g = doc.Pages.AddBlank().GetGraphics())
            {
                g.DrawString(Text, PdfFont.Helvetica(18), PdfBrush.Black, 150, 590);
                g.Flush();
            }
            doc.Pages.AddBlank();
            doc.Save(source);
        }
        using (var bitmap = new SKBitmap(16, 8))
        {
            bitmap.Erase(SKColors.SteelBlue);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(picture, data.ToArray());
        }

        _vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        _vm.SetImageStampPathProviderForTests(() => Task.FromResult<string?>(picture));
        _window = new MainWindow(new InMemorySettingsStore()) { DataContext = _vm, Width = 1200, Height = 560 };
        _window.Show();
        _viewer = _window.FindControl<PdfViewerControl>("PdfViewerControl")!;
        await _vm.LoadDocumentAsync(source);
        await ClickAsync(_window.FindControl<Button>("ToolbarAnnotateButton")!);
        await PageShownAsync();
    }

    private PdfAnnotation[] Annotations() => _vm.PdfCoreDocument!.GetPage(1).GetAnnotations()
        .Where(a => a.Subtype != PdfAnnotationSubtype.Popup).ToArray();

    private void ShouldHaveOnly(string tool) =>
        Annotations().Should().ContainSingle($"one use of {tool} makes one annotation").Which.Subtype.Should().Be(SubtypeOf(tool));

    private async Task ShouldSurviveSavingAsync(string tool)
    {
        var output = Path.Combine(_dir, "out.pdf");
        await _vm.SaveFileAsAsync(output);
        using var reopened = PdfDocument.Open(File.ReadAllBytes(output));
        reopened.GetPage(1).GetAnnotations().Where(a => a.Subtype != PdfAnnotationSubtype.Popup)
            .Should().ContainSingle("it is in the saved file").Which.Subtype.Should().Be(SubtypeOf(tool));
    }

    /// <summary>With the tool down, a click and a drag on the page draw nothing more.</summary>
    private async Task UseTheReadingToolOnThePageAsync()
    {
        await PageShownAsync();
        await ClickPageAsync(Blank.X, Blank.Y);
        await DragPageAsync(Blank, (Blank.X + 50, Blank.Y - 20));
    }

    private async Task ClearAsync()
    {
        for (var i = 0; i < 5 && Annotations().Length > 0; i++)
            await _window.PressKeyAsync(Key.Z, RawInputModifiers.Control);
        Annotations().Should().BeEmpty("Ctrl+Z takes back what was drawn");
    }

    /// <summary>A point on the annotation's own ink, for a right-click or a hover.</summary>
    private Func<Point> PointOn(PdfAnnotation annotation)
    {
        var r = annotation.Rect.Normalize();
        return annotation.Subtype == PdfAnnotationSubtype.Text
            ? () => WindowPoint(r.Left + 5, r.Top - 5)
            : () => WindowPoint((r.Left + r.Right) / 2, (r.Bottom + r.Top) / 2);
    }

    private Point WindowPoint(double x, double y)
    {
        var page = _viewer.CurrentPage;
        var crop = _vm.PdfCoreDocument!.GetPage(page).EffectiveCropBox;
        var shown = _viewer.GetViewerPositionForPageRect(page, crop)!.Value;
        var scale = shown.Width / crop.Width;
        return _viewer.TranslatePoint(new Point(shown.X + x * scale, shown.Y + (crop.Top - y) * scale), _window)!.Value;
    }

    private (int X, int Y) ViewerPixel(double x, double y)
    {
        var p = _window.TranslatePoint(WindowPoint(x, y), _viewer)!.Value;
        return ((int)p.X, (int)p.Y);
    }

    private async Task ClickPageAsync(double x, double y)
    {
        var p = WindowPoint(x, y);
        _window.MouseMove(p);
        _window.MouseDown(p, MouseButton.Left);
        _window.MouseUp(p, MouseButton.Left);
        await FlushAsync();
    }

    private async Task DragPageAsync((double X, double Y) from, (double X, double Y) to)
    {
        var (a, b) = (WindowPoint(from.X, from.Y), WindowPoint(to.X, to.Y));
        _window.MouseMove(a);
        _window.MouseDown(a, MouseButton.Left);
        _window.MouseMove(a + (b - a) / 2);
        _window.MouseMove(b);
        _window.MouseUp(b, MouseButton.Left);
        await FlushAsync();
    }

    private static async Task ClickAsync(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        await FlushAsync();
        var p = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseMove(p);
        top.MouseDown(p, MouseButton.Left);
        top.MouseUp(p, MouseButton.Left);
        await FlushAsync();
    }

    private async Task RightClickAndChooseAsync(Func<Point> on, string header)
    {
        await PageShownAsync();
        _window.MouseMove(on());
        _window.MouseDown(on(), MouseButton.Right);
        _window.MouseUp(on(), MouseButton.Right);
        var item = _viewer.ContextMenu!.GetLogicalDescendants().OfType<MenuItem>().Single(i => header.Equals(i.Header));
        await UntilAsync(() => item.IsEffectivelyVisible && item.Bounds.Height > 0, $"the right-click menu offers {header}");
        await ClickAsync(item);
    }

    private async Task<SKBitmap> CaptureAsync()
    {
        _window.MouseMove(new Point(2, 2));
        await PageShownAsync();
        await AnnotationPlacementAccuracyTests.WaitForFinalSinglePageRender(_window, _viewer);
        return AnnotationPlacementAccuracyTests.Capture(_window, _viewer);
    }

    /// <summary>Wait for the view the tool uses to be laid out: drawing tools show one page, the others may scroll.</summary>
    private async Task PageShownAsync()
    {
        await FlushAsync();
        if (_viewer.ViewMode == PdfViewMode.SinglePage)
            await SinglePageViewerWaits.WaitForSinglePageLaidOutAsync(_window, _viewer);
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
