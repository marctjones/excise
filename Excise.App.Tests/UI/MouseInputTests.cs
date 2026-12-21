using System;
using System.Reactive.Threading.Tasks;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;
using Excise.Avalonia.Controls;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.TestSupport;
using Xunit;
using Excise.App.Tests.Utilities.Fakes;
namespace Excise.App.Tests.UI;

/// <summary>
/// Headless GUI tests for mouse/pointer input: clicks, drags, double-clicks,
/// hover states, and wheel scroll. Covers discrete events, multi-step drag
/// operations, and compound workflows.
/// </summary>
[Collection("AvaloniaTests")]
public class MouseInputTests : IDisposable
{
    // Copying writes only to the clipboard; Excise keeps no record of it (#2469).
    private readonly FakeTextClipboard _clipboard = new();

    /// <summary>
    /// Every window this class shows is closed after the test, including
    /// when it fails (#706). These tests previously showed windows and never
    /// closed them, so they accumulated for the whole run and perturbed
    /// pointer routing and focus for every later test.
    /// </summary>
    private readonly ShownWindowTracker _windows = new();
    private readonly List<string> _tempDirs = new();

    public void Dispose()
    {
        _windows.Dispose();
        foreach (var dir in _tempDirs)
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    private readonly ITestOutputHelper _out;
    public MouseInputTests(ITestOutputHelper o) { _out = o; }

    // Use Pragmatic book as it has:
    // - 193 internal-link annotations for in-page link tests
    // - Multiple pages of body text for selection tests
    // - Predictable layout for coordinate-based hit tests
    //
    // This used to be a hardcoded personal-document path that exists on no
    // machine but the original author's — every test below gated on
    // File.Exists(PragmaticBook) has silently skipped everywhere else since
    // this file was written (the #619 "invisible coverage loss" pattern;
    // same bug independently found and fixed in MultiEmbeddedFontLayoutTests.cs
    // and InPageLinkClickTests.cs this session). Resolved via the shared
    // TestRepoLayout locator every other local-corpus test in this project
    // uses (#1768 — the hand-rolled walk here only worked by accident: it is
    // unbounded and this worktree happens to nest inside the main checkout).
    // The tests below that only need SOME multi-page document with body text
    // (continuous scroll/zoom/pan, outline navigation) use a small synthetic
    // fixture instead — #1768's wall-time requirement — leaving only the
    // link and letter-hit-test tests, which need the book's real content,
    // gated on this corpus.
    private const string PragmaticBookRelativePath =
        "test-pdfs/local-real-world/business-success-with-open-source_P1.0.pdf";
    private static readonly string? PragmaticBook = TestRepoLayout.FindFile(PragmaticBookRelativePath);
    private const double RenderDpi = 120.0;

    private static string PragmaticBookAbsenceReason() =>
        TestRepoLayout.AbsenceReason("Pragmatic book (local-real-world corpus)", PragmaticBookRelativePath);

    private MainWindowViewModel CreateViewModel()
    {
        // #861: this class repeatedly opens a 455-page local-real-world book.
        // Thumbnail prewarm is production behavior, but it is not the mouse
        // input surface under test here; leaving it on starts background
        // full-book thumbnail work that survives long enough to inflate the
        // serial class peak by GiB.
        return MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false, clipboard: _clipboard);
    }

    /// <summary>
    /// A small synthetic multi-page document for tests that only need SOME
    /// multi-page content — continuous-scroll extent, zoom, pan — not the
    /// real book's links or letters. #1768: swapping this in for the 455-page
    /// book removed the sole source of ContinuousScrollViewer's 30-second
    /// layout deadline in this file (it existed because virtualizing 455 slot
    /// heights genuinely takes real wall-clock time; 40 synthetic pages lay
    /// out fast enough that the poll below usually returns on its first try).
    /// </summary>
    private static string CreateSyntheticMultiPageDoc(string tempDir, int pageCount = 40)
    {
        Directory.CreateDirectory(tempDir);
        var path = Path.Combine(tempDir, $"synthetic-{pageCount}p.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount);
        return path;
    }

    #region Discrete Event Tests

    // #1768: ClickInViewer_FocusesTheViewer deleted — its own comment called
    // its only assertion "soft" (`viewer.IsVisible.Should().BeTrue()`, which
    // is true before any click too). No independent coverage lost.

    [FixedAvaloniaFact]
    public async Task ClickOnOutlineTreeNode_NavigatesToPage()
    {
        // When the user clicks a node in the outline (TOC) tree, it should
        // navigate to that page. This is the GUI path for outline navigation.
        // #1768: no longer needs the real book — a synthetic 8-page document
        // with a bookmark past page 5 exercises the same VM binding path.
        var tempDir = Path.Combine(Path.GetTempPath(), "excise-mouse-outline-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var plain = Path.Combine(tempDir, "plain.pdf");
        var outlined = Path.Combine(tempDir, "outlined.pdf");
        TestPdfGenerator.CreateMultiPagePdf(plain, pageCount: 8);
        using (var document = PdfDocument.Open(plain))
        {
            document.AddOutlineItem("Chapter One", 1);
            document.AddOutlineItem("Chapter Two", 7);
            document.Save(outlined);
        }

        var vm = CreateViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        _windows.Show(window);
        await UiWait.WindowReadyAsync(window);

        await vm.LoadDocumentAsync(outlined);
        await Task.Delay(300);

        var targetNode = vm.OutlineNodes
            .FirstOrDefault(n => n.PageNumber.HasValue && n.PageNumber.Value > 5);
        targetNode.Should().NotBeNull("the synthetic document's second bookmark points at page 7");

        var initialPage = vm.CurrentPageIndex;
        _out.WriteLine($"Initial page: {initialPage + 1}, target: {targetNode!.PageNumber}");

        // Programmatically select the outline node (simulates click→selection→navigation).
        // Direct VM manipulation verifies the binding path exists; the real
        // click path is exercised by OutlineTreeNavigationTests.
        vm.SelectedOutlineNode = targetNode;
        await UiWait.UntilAsync(() => vm.CurrentPageIndex == targetNode.PageNumber!.Value - 1, window);

        vm.CurrentPageIndex.Should().Be(targetNode.PageNumber!.Value - 1,
            "selecting outline node must navigate to its page");

        try { Directory.Delete(tempDir, recursive: true); } catch { /* best effort */ }
    }

    [FixedAvaloniaFact]
    public async Task ClickOnLinkAnnotation_FiresLinkClickedEvent()
    {
        // When the user clicks a link annotation, PdfViewerControl should
        // fire LinkClicked. Existing test InPageLinkClickTests covers this
        // fully, but we include it here for completeness of the mouse-input
        // matrix.
        //
        Assert.SkipWhen(PragmaticBook == null, PragmaticBookAbsenceReason());
        // #653: this test's PragmaticBook path was broken (a hardcoded
        // personal path) for so long it never actually ran. Once fixed, it
        // failed for a reason unrelated to the book's size or a layout-timing
        // race: the app's default ViewMode is Continuous (restored in
        // 543ada9), and Continuous mode hides the single-page ScrollViewer
        // (OnViewModeChanged sets `_scrollViewer.IsVisible = false`). This
        // test computes its simulated click point via
        // InteractionLayer.TranslatePoint(..., window) — Avalonia's
        // TranslatePoint walks the visual ancestor chain and returns null
        // (silently ?? defaulted to (0,0) here) the moment any ancestor isn't
        // part of a live, visible layout, which is exactly what an
        // IsVisible=false ScrollViewer does. The resulting click landed at
        // window (0,0), never on the link. (Note: InteractionLayer's own
        // Bounds is a red herring here — it has no explicit size and is
        // always 0,0,0,0 in *either* view mode; the production click
        // dispatch is deliberately attached at the UserControl root instead,
        // per the comment in PdfViewerControl.axaml.cs InitializeComponent
        // — "Pre-fix attachment was on _interactionLayer (zero-sized —
        // never received events)". Asserting on InteractionLayer.Bounds
        // would just time out waiting for something that never happens.)
        // Every other InteractionLayer-based test in this file forces
        // single-page as a side effect of setting IsTextSelectionMode/
        // IsRedactionMode; this one never did, so it silently relied on
        // single-page having been the default. Continuous mode has since
        // grown its own link hit-testing (#667; ContinuousLinkInteractionTests)
        // — this test's scope stays single-page, forced explicitly here.
        var vm = CreateViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        _windows.Show(window);
        await UiWait.WindowReadyAsync(window);
        vm.ViewMode = PdfViewMode.SinglePage;

        await vm.LoadDocumentAsync(PragmaticBook);
        var indexDeadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < indexDeadline &&
               (vm.OperationStatus?.StartsWith("Indexing") ?? false))
            await Task.Delay(200);
        await Task.Delay(500);

        // Find a link on an early page.
        int linkPage = -1;
        PdfLink? targetLink = null;
        for (int p = 7; p <= 15 && p <= vm.TotalPages; p++)
        {
            var links = vm.PdfCoreDocument!.GetPage(p).GetLinks();
            var first = links.FirstOrDefault(l => l.DestinationPage != p);
            if (first != null) { linkPage = p; targetLink = first; break; }
        }
        targetLink.Should().NotBeNull("the Pragmatic book has internal links on its early pages");

        vm.CurrentPageIndex = linkPage - 1;

        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl");
        viewer.Should().NotBeNull();

        // Poll on the ScrollViewer that actually gates the click-point
        // translation (IsVisible + laid out), not a fixed number of retries.
        var scrollViewer = viewer!.SinglePagePart.PdfScrollViewer;
        scrollViewer.Should().NotBeNull();
        var layoutDeadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < layoutDeadline &&
               (!scrollViewer!.IsVisible || scrollViewer.Bounds == default(Rect)))
        {
            await Task.Delay(150);
            window.UpdateLayout();
        }
        scrollViewer!.IsVisible.Should().BeTrue(
            "PdfScrollViewer must be visible (single-page mode) before a click point can be translated through it");
        scrollViewer.Bounds.Should().NotBe(default(Rect),
            "PdfScrollViewer must be laid out before a click point can be translated through it");

        var interaction = viewer!.SinglePagePart.InteractionLayer;
        interaction.Should().NotBeNull("InteractionLayer must exist");
        var page = vm.PdfCoreDocument!.GetPage(linkPage);
        await ScrollContentRectIntoView(window, scrollViewer!, viewer!, targetLink.Rect, page);
        var pointInWindow = ToWindowPoint(targetLink.Rect, page, interaction!, window);

        bool linkFired = false;
        viewer!.LinkClicked += (_, args) => { linkFired = true; };

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(pointInWindow, MouseButton.Left);
            window.MouseUp(pointInWindow, MouseButton.Left);
        });
        for (int i = 0; i < 3; i++) { await Task.Delay(100); window.UpdateLayout(); }

        linkFired.Should().BeTrue(
            "clicking a link annotation must fire LinkClicked event");
    }

    // #1768: MouseWheelScrollDown_ScrollsViewerVertically and
    // CtrlWheelZoom_IncreasesZoomLevel deleted — the file's own comments
    // already called both "kept for history", superseded by the
    // CtrlWheelUp/Down/PlainWheel_RealGesture tests below, which drive the
    // real PointerWheelChanged handler these two bypassed by calling
    // ScrollViewer.LineDown()/ZoomInCommand directly.

    // ---- #827 batch C: real gesture wheel/pan/zoom coverage --------------
    // MouseWheelScrollDown / CtrlWheelZoom above are the legacy command-invoke
    // (LineDown / ZoomInCommand) versions kept for history. The ones below
    // drive REAL wheel/pointer gestures via window.MouseWheel / MouseDown so
    // they exercise the viewer's PointerWheelChanged and middle-button pan
    // handlers added for #827. Confirmed headless: window.MouseWheel routes to
    // our Tunnel handler, plain wheel drives native ScrollViewer scroll, and
    // window.MouseDown(Middle)+MouseMove delivers the pan drag — no raised-event
    // fallback was needed.

    private static readonly Point ViewerCenter = new(640, 450);

    /// <summary>
    /// #1768: opens the small synthetic multi-page document, not the real
    /// 455-page book — every caller below only needs SOME multi-page content
    /// to exercise continuous-scroll/zoom/pan, and virtualizing 40 slot
    /// heights instead of 455 removed the 30-second layout deadline these
    /// tests used to need. Instance rather than static: it shows a window,
    /// and the window tracker that guarantees the window is closed is
    /// per-test-instance (#706).
    /// </summary>
    private async Task<(MainWindowViewModel vm, MainWindow window, PdfViewerControl viewer)>
        OpenBookAsync()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "excise-mouse-scroll-" + Guid.NewGuid().ToString("N"));
        _tempDirs.Add(tempDir);
        var path = CreateSyntheticMultiPageDoc(tempDir);

        var vm = CreateViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        _windows.Show(window);
        await UiWait.WindowReadyAsync(window);
        await vm.LoadDocumentAsync(path);
        await Task.Delay(300);
        window.UpdateLayout();
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl");
        viewer.Should().NotBeNull();
        return (vm, window, viewer!);
    }

    private static async Task<ScrollViewer> WaitForContinuousLaidOutAsync(
        MainWindow window, PdfViewerControl viewer)
    {
        var sv = viewer.ContinuousPart.ContinuousScrollViewer;
        sv.Should().NotBeNull();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline && sv!.Extent.Height <= 0)
        {
            await Task.Delay(150);
            window.UpdateLayout();
        }
        sv!.Extent.Height.Should().BeGreaterThan(0, "continuous content must be laid out");
        return sv;
    }

    [FixedAvaloniaFact]
    public async Task CtrlWheelUp_RealGesture_ZoomsIn()
    {
        var (_, window, viewer) = await OpenBookAsync();

        var before = viewer.ZoomLevel;
        await Dispatcher.UIThread.InvokeAsync(() =>
            window.MouseWheel(ViewerCenter, new Vector(0, 1), RawInputModifiers.Control));
        await Task.Delay(150);
        window.UpdateLayout();

        _out.WriteLine($"CtrlWheelUp zoom {before} -> {viewer.ZoomLevel}");
        viewer.ZoomLevel.Should().BeGreaterThan(before,
            "a real Ctrl+wheel-up gesture must route to PointerWheelChanged and zoom in");
    }

    [FixedAvaloniaFact]
    public async Task CtrlWheelDown_RealGesture_ZoomsOut()
    {
        var (_, window, viewer) = await OpenBookAsync();

        // Zoom in first so there is room to zoom back out (fit-width may start low).
        await Dispatcher.UIThread.InvokeAsync(() =>
            window.MouseWheel(ViewerCenter, new Vector(0, 1), RawInputModifiers.Control));
        await Task.Delay(150);
        window.UpdateLayout();
        var mid = viewer.ZoomLevel;

        await Dispatcher.UIThread.InvokeAsync(() =>
            window.MouseWheel(ViewerCenter, new Vector(0, -1), RawInputModifiers.Control));
        await Task.Delay(150);
        window.UpdateLayout();

        _out.WriteLine($"CtrlWheelDown zoom {mid} -> {viewer.ZoomLevel}");
        viewer.ZoomLevel.Should().BeLessThan(mid,
            "a real Ctrl+wheel-down gesture must zoom out");
    }

    [FixedAvaloniaFact]
    public async Task PlainWheel_RealGesture_ScrollsAndDoesNotZoom()
    {
        var (vm, window, viewer) = await OpenBookAsync();
        vm.IsContinuousView.Should().BeTrue("continuous scroll is the app's default view mode");
        var sv = await WaitForContinuousLaidOutAsync(window, viewer);

        var zoomBefore = viewer.ZoomLevel;
        var offsetBefore = sv.Offset;

        // Plain wheel (no modifier) scrolling down must move the ScrollViewer
        // offset and must NOT change zoom.
        for (int i = 0; i < 3; i++)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
                window.MouseWheel(ViewerCenter, new Vector(0, -1), RawInputModifiers.None));
            await Task.Delay(80);
            window.UpdateLayout();
        }

        _out.WriteLine($"PlainWheel offset {offsetBefore} -> {sv.Offset}, zoom {zoomBefore} -> {viewer.ZoomLevel}");
        sv.Offset.Y.Should().BeGreaterThan(offsetBefore.Y,
            "a plain wheel gesture must scroll natively (offset increases), not be consumed by zoom");
        viewer.ZoomLevel.Should().Be(zoomBefore,
            "a plain (no-Ctrl) wheel gesture must not change zoom");
    }

    [FixedAvaloniaFact]
    public async Task ContinuousScrollPastPageBoundary_UpdatesCurrentPage()
    {
        var (_, window, viewer) = await OpenBookAsync();
        var sv = await WaitForContinuousLaidOutAsync(window, viewer);

        viewer.CurrentPage.Should().Be(1);

        // Drive a real scroll offset well past the first page boundary. Setting
        // Offset is the same mechanism the scrollbar/wheel drive; it fires the
        // OffsetProperty subscription that syncs CurrentPage.
        await Dispatcher.UIThread.InvokeAsync(() =>
            sv.Offset = new Vector(sv.Offset.X, 2000));
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && viewer.CurrentPage == 1)
        {
            await Task.Delay(120);
            window.UpdateLayout();
        }

        _out.WriteLine($"After scroll past boundary CurrentPage={viewer.CurrentPage}");
        viewer.CurrentPage.Should().BeGreaterThan(1,
            "scrolling the continuous offset past a page boundary must advance CurrentPage");
    }

    [FixedAvaloniaFact]
    public async Task MiddleButtonDrag_RealGesture_PansScrollOffset()
    {
        var (_, window, viewer) = await OpenBookAsync();
        var sv = await WaitForContinuousLaidOutAsync(window, viewer);

        var before = sv.Offset;

        // Middle-button press, drag the pointer UP, release. Grabbing and
        // dragging up reveals content below, so the offset increases.
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(ViewerCenter, MouseButton.Middle);
            window.MouseMove(new Point(ViewerCenter.X, ViewerCenter.Y - 120),
                RawInputModifiers.MiddleMouseButton);
            window.MouseMove(new Point(ViewerCenter.X, ViewerCenter.Y - 250),
                RawInputModifiers.MiddleMouseButton);
            window.MouseUp(new Point(ViewerCenter.X, ViewerCenter.Y - 250), MouseButton.Middle);
        });
        await Task.Delay(150);
        window.UpdateLayout();

        _out.WriteLine($"MiddleDrag offset {before} -> {sv.Offset}");
        sv.Offset.Y.Should().BeGreaterThan(before.Y,
            "a middle-button drag upward must pan the ScrollViewer offset down");
    }

    [FixedAvaloniaFact]
    public async Task LeftButtonDrag_WithNoTool_PansScrollOffset()
    {
        var (vm, window, viewer) = await OpenBookAsync();
        var sv = await WaitForContinuousLaidOutAsync(window, viewer);

        vm.InteractionMode.Should().Be(InteractionMode.None, "the app starts with no tool active");
        var before = sv.Offset;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(ViewerCenter, MouseButton.Left);
            window.MouseMove(new Point(ViewerCenter.X, ViewerCenter.Y - 120),
                RawInputModifiers.LeftMouseButton);
            window.MouseMove(new Point(ViewerCenter.X, ViewerCenter.Y - 250),
                RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(ViewerCenter.X, ViewerCenter.Y - 250), MouseButton.Left);
        });
        await Task.Delay(150);
        window.UpdateLayout();

        _out.WriteLine($"LeftDrag offset {before} -> {sv.Offset}");
        sv.Offset.Y.Should().BeGreaterThan(before.Y,
            "dragging the page upward with the left button must scroll it down when no tool is active");
        vm.SelectedText.Should().BeNullOrEmpty("a plain drag must not select text");
    }

    /// <summary>
    /// #2320: with no tool active a drag that starts on text selects it, and Copy works on the
    /// result, as in every other reader; the tool stays unchanged.
    /// </summary>
    [FixedAvaloniaFact]
    public async Task LeftButtonDrag_WithNoTool_OverText_SelectsText_AndCopyIsAvailable()
    {
        var (vm, window, _) = await OpenBookAsync();
        vm.ViewMode = PdfViewMode.SinglePage;
        var viewer = await GetViewerReadyForModeAsync(window, InteractionMode.None);
        var page = vm.PdfCoreDocument!.GetPage(1);
        var ordered = TextSelectionEngine.SortReadingOrder(page.Letters!.ToList());
        ordered.Count.Should().BeGreaterThanOrEqualTo(5);
        var overlay = viewer.SinglePagePart.OverlayCanvas!;
        var anchorWindow = ToWindowPoint(ordered[0], page, overlay, window);
        var focusWindow = ToWindowPoint(ordered[3], page, overlay, window);

        string? selectedText = null;
        viewer.TextSelected += (_, e) => selectedText = e.Text;

        // Hovering text shows the I-beam with no tool active.
        await Dispatcher.UIThread.InvokeAsync(() => window.MouseMove(anchorWindow, RawInputModifiers.None));
        await UiWait.UntilAsync(() => viewer.Cursor?.ToString()?.Contains("Ibeam") == true, window);

        await Dispatcher.UIThread.InvokeAsync(() => window.MouseDown(anchorWindow, MouseButton.Left));
        await Task.Delay(50);
        await Dispatcher.UIThread.InvokeAsync(() => window.MouseMove(focusWindow, RawInputModifiers.LeftMouseButton));
        await Task.Delay(50);
        await Dispatcher.UIThread.InvokeAsync(() => window.MouseUp(focusWindow, MouseButton.Left));
        await UiWait.UntilAsync(() => vm.HasTextSelection, window);

        selectedText.Should().NotBeNullOrEmpty("a drag over text selects it with no tool active");
        vm.InteractionMode.Should().Be(InteractionMode.None, "selecting text must not switch tools");
        vm.CanCopyText.Should().BeTrue("Copy must work on a selection made with no tool active");
        Excise.App.Services.Input.WindowShortcutResolver.Resolve(Key.C, KeyModifiers.Control,
                new(vm.IsSearchVisible, vm.IsRedactionMode, vm.CanCopyText, false, false))
            .Should().Be(Excise.App.Services.Input.WindowShortcut.CopyText);

        // #2387: a click on blank page clears the selection. #2510: the blank point sits between
        // the page's two lines, right of them, so it is on screen at any zoom the viewer opens at;
        // (300, 300) fell below the window at fit width and the click never reached the page.
        var blank = ToWindowPoint(new PdfRectangle(400, page.Height - 150, 400, page.Height - 150), page, overlay, window);
        window.Bounds.Contains(blank).Should().BeTrue("the blank click must land in the window");
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(blank, MouseButton.Left);
            window.MouseUp(blank, MouseButton.Left);
        });
        await UiWait.UntilAsync(() => !vm.HasTextSelection, window);
        vm.HasTextSelection.Should().BeFalse("a click off text clears the selection");
        vm.CanCopyText.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task LeftButtonDrag_InTextSelectionMode_DoesNotPan()
    {
        var (vm, window, viewer) = await OpenBookAsync();
        var sv = await WaitForContinuousLaidOutAsync(window, viewer);

        await Dispatcher.UIThread.InvokeAsync(() => vm.IsTextSelectionMode = true);
        var before = sv.Offset;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(ViewerCenter, MouseButton.Left);
            window.MouseMove(new Point(ViewerCenter.X, ViewerCenter.Y - 120),
                RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(ViewerCenter.X, ViewerCenter.Y - 120), MouseButton.Left);
        });
        await Task.Delay(150);
        window.UpdateLayout();

        sv.Offset.Y.Should().Be(before.Y,
            "with text selection on, a left drag selects text; it must not also scroll the page");
    }

    [FixedAvaloniaFact]
    public async Task TextSelectionMode_ScrollBarShowsArrowCursor_PageShowsIBeam()
    {
        var (vm, window, viewer) = await OpenBookAsync();
        await WaitForContinuousLaidOutAsync(window, viewer);
        await Dispatcher.UIThread.InvokeAsync(() => vm.IsTextSelectionMode = true);

        // Over the page surface: the I-beam.
        await Dispatcher.UIThread.InvokeAsync(() =>
            window.MouseMove(ViewerCenter, RawInputModifiers.None));
        await UiWait.UntilAsync(() => viewer.Cursor?.ToString()?.Contains("Ibeam") == true, window);
        viewer.Cursor?.ToString().Should().Contain("Ibeam", "the page surface shows the I-beam in text-selection mode");

        // Over the vertical scroll bar: the normal arrow.
        Point barPoint = default;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.UpdateLayout();
            var bar = viewer.GetVisualDescendants().OfType<ScrollBar>()
                .First(b => b.Orientation == Orientation.Vertical && b.IsVisible && b.Bounds.Width > 0);
            barPoint = bar.TranslatePoint(new Point(bar.Bounds.Width / 2, bar.Bounds.Height / 2), window)!.Value;
            window.MouseMove(barPoint, RawInputModifiers.None);
        });
        await UiWait.UntilAsync(() => viewer.Cursor?.ToString()?.Contains("Arrow") == true, window);

        _out.WriteLine($"cursor over scroll bar at {barPoint}: {viewer.Cursor}");
        viewer.Cursor?.ToString().Should().Contain("Arrow",
            "the scroll bar must not inherit the text-selection I-beam");
    }

    [FixedAvaloniaFact]
    public async Task FitOnResize_RecomputesZoom()
    {
        // #1768: needs no book at all — any document with a page establishes
        // FitWidth mode. A single blank page is enough.
        var tempDir = Path.Combine(Path.GetTempPath(), "excise-mouse-fit-" + Guid.NewGuid().ToString("N"));
        _tempDirs.Add(tempDir);
        Directory.CreateDirectory(tempDir);
        var path = Path.Combine(tempDir, "one-page.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 1);

        var vm = CreateViewModel();
        await vm.LoadDocumentAsync(path);
        await Task.Delay(200);

        // Default fit mode is FitWidth. Setting the viewport width drives
        // ReapplyFitModeIfNeeded, which recomputes ZoomLevel from the width.
        vm.ViewportHeight = 900;
        vm.ViewportWidth = 700;
        await Task.Delay(50);
        var zoomNarrow = vm.ZoomLevel;

        vm.ViewportWidth = 1300;
        await Task.Delay(50);
        var zoomWide = vm.ZoomLevel;

        _out.WriteLine($"FitOnResize zoom@700={zoomNarrow} zoom@1300={zoomWide}");
        zoomWide.Should().BeGreaterThan(zoomNarrow,
            "a wider viewport under an active FitWidth mode must recompute a larger zoom via ReapplyFitModeIfNeeded");
    }

    #endregion

    #region Drag Operations

    [FixedAvaloniaFact]
    public async Task DragInTextSelectionMode_CreatesSelectionRect()
    {
        // When the user drags in text-selection mode, a selection rectangle
        // is drawn (via TextSelected event) and the text is extracted.
        // This is covered extensively by TextSelectionDragTests, but we
        // include a basic version here for the mouse-input matrix.
        Assert.SkipWhen(PragmaticBook == null, PragmaticBookAbsenceReason());

        var vm = CreateViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        _windows.Show(window);
        await UiWait.WindowReadyAsync(window);

        await vm.LoadDocumentAsync(PragmaticBook);
        var indexDeadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < indexDeadline &&
               (vm.OperationStatus?.StartsWith("Indexing") ?? false))
            await Task.Delay(200);
        await Task.Delay(500);

        const int targetPageNumber = 15;
        var page = vm.PdfCoreDocument!.GetPage(targetPageNumber);
        var letters = page.Letters?.ToList() ?? new List<Letter>();
        var ordered = TextSelectionEngine.SortReadingOrder(letters);
        ordered.Count.Should().BeGreaterThanOrEqualTo(5, "page 15 must have at least 5 letters to drag across");

        var anchor = ordered[0];
        var focus = ordered[4];

        vm.CurrentPageIndex = targetPageNumber - 1;
        vm.ViewMode = PdfViewMode.SinglePage; // #815: selection no longer forces single-page; these exercise the single-page path
        vm.IsTextSelectionMode = true;
        var viewer = await GetViewerReadyForModeAsync(window, InteractionMode.TextSelection);
        var overlay = viewer!.SinglePagePart.OverlayCanvas!;
        var anchorWindow = ToWindowPoint(anchor, page, overlay, window);
        var focusWindow = ToWindowPoint(focus, page, overlay, window);

        string? selectedText = null;
        viewer!.TextSelected += (_, e) => { selectedText = e.Text; };

        // Simulate drag: press → move → release.
        await Dispatcher.UIThread.InvokeAsync(() =>
            window.MouseDown(anchorWindow, MouseButton.Left));
        await Task.Delay(50);
        await Dispatcher.UIThread.InvokeAsync(() =>
            window.MouseMove(focusWindow));
        await Task.Delay(50);
        await Dispatcher.UIThread.InvokeAsync(() =>
            window.MouseUp(focusWindow, MouseButton.Left));
        for (int i = 0; i < 3; i++) { await Task.Delay(100); window.UpdateLayout(); }

        selectedText.Should().NotBeNullOrEmpty(
            "dragging across letters in text-selection mode must select text");
    }

    [FixedAvaloniaFact]
    public async Task DragInRedactionMode_CreatesRedactionRect()
    {
        // When the user drags in redaction mode, a redaction rectangle is
        // drawn and RedactionDrawn event fires. The rectangle coordinates
        // are adjusted for zoom level.
        var pdfPath = Path.Combine(
            Path.GetTempPath(),
            "excise-mouse-redaction",
            $"{Guid.NewGuid():N}.pdf");
        Directory.CreateDirectory(Path.GetDirectoryName(pdfPath)!);
        TestPdfGenerator.CreatePdfWithTextAt(pdfPath, "MOUSESECRET", 100, 400, 18);

        var vm = CreateViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        _windows.Show(window);
        await UiWait.WindowReadyAsync(window);

        await vm.LoadDocumentAsync(pdfPath);
        await Task.Delay(300);

        const int targetPageNumber = 1;
        vm.CurrentPageIndex = targetPageNumber - 1;
        vm.IsRedactionMode = true; // Sets InteractionMode to Redaction
        var viewer = await GetViewerReadyForModeAsync(window, InteractionMode.Redaction);

        RedactionDrawnEventArgs? redaction = null;
        viewer.RedactionDrawn += (_, e) => { redaction = e; };

        var page = vm.PdfCoreDocument!.GetPage(targetPageNumber);
        var overlay = viewer.SinglePagePart.OverlayCanvas!;
        var (startPoint, endPoint) = ToWindowDragPoints(
            new PdfRectangle(90, 375, 280, 430),
            page,
            overlay,
            window);

        await Dispatcher.UIThread.InvokeAsync(() =>
            window.MouseDown(startPoint, MouseButton.Left));
        await Task.Delay(50);
        await Dispatcher.UIThread.InvokeAsync(() =>
            window.MouseMove(endPoint));
        await Task.Delay(50);
        await Dispatcher.UIThread.InvokeAsync(() =>
            window.MouseUp(endPoint, MouseButton.Left));
        for (int i = 0; i < 3; i++) { await Task.Delay(100); window.UpdateLayout(); }

        redaction.Should().NotBeNull(
            "dragging in redaction mode must fire RedactionDrawn event");
        redaction!.PageArea.PageNumber.Should().Be(targetPageNumber);
        redaction.PageArea.Space.Should().Be(PdfCoordinateSpace.ViewerDips);
        redaction.PageArea.Dpi.Should().BeApproximately(RenderDpi, 0.5);
        redaction.PageArea.Width.Should().BeGreaterThan(0);
        redaction.PageArea.Height.Should().BeGreaterThan(0);
        _out.WriteLine($"Redaction rect: {redaction.PageArea}");
    }

    [FixedAvaloniaFact]
    public async Task MultiStepDrag_WithIntermediateMoves_TracksProgress()
    {
        // A realistic drag involves multiple MouseMove events between
        // MouseDown and MouseUp. The viewer should track the focus letter
        // as it moves, redrawing the selection incrementally.
        Assert.SkipWhen(PragmaticBook == null, PragmaticBookAbsenceReason());

        var vm = CreateViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        _windows.Show(window);
        await UiWait.WindowReadyAsync(window);

        await vm.LoadDocumentAsync(PragmaticBook);
        var indexDeadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < indexDeadline &&
               (vm.OperationStatus?.StartsWith("Indexing") ?? false))
            await Task.Delay(200);
        await Task.Delay(500);

        const int targetPageNumber = 15;
        var page = vm.PdfCoreDocument!.GetPage(targetPageNumber);
        var letters = page.Letters?.ToList() ?? new List<Letter>();
        var ordered = TextSelectionEngine.SortReadingOrder(letters);
        ordered.Count.Should().BeGreaterThanOrEqualTo(10, "page 15 must have at least 10 letters for a multi-step drag");

        var anchor = ordered[0];
        var mid = ordered[5];
        var focus = ordered[9];

        vm.CurrentPageIndex = targetPageNumber - 1;
        vm.ViewMode = PdfViewMode.SinglePage; // #815: selection no longer forces single-page; these exercise the single-page path
        vm.IsTextSelectionMode = true;
        var viewer = await GetViewerReadyForModeAsync(window, InteractionMode.TextSelection);
        var overlay = viewer!.SinglePagePart.OverlayCanvas!;
        var anchorWindow = ToWindowPoint(anchor, page, overlay, window);
        var midWindow = ToWindowPoint(mid, page, overlay, window);
        var focusWindow = ToWindowPoint(focus, page, overlay, window);

        var selectedTexts = new List<string>();
        viewer!.TextSelected += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.Text))
                selectedTexts.Add(e.Text);
        };

        // Multi-step drag: anchor → mid → focus
        await Dispatcher.UIThread.InvokeAsync(() =>
            window.MouseDown(anchorWindow, MouseButton.Left));
        await Task.Delay(50);

        await Dispatcher.UIThread.InvokeAsync(() =>
            window.MouseMove(midWindow));
        await Task.Delay(50);

        await Dispatcher.UIThread.InvokeAsync(() =>
            window.MouseMove(focusWindow));
        await Task.Delay(50);

        await Dispatcher.UIThread.InvokeAsync(() =>
            window.MouseUp(focusWindow, MouseButton.Left));
        for (int i = 0; i < 3; i++) { await Task.Delay(100); window.UpdateLayout(); }

        // At least one selection event should fire (at release, if not before).
        selectedTexts.Should().NotBeEmpty(
            "multi-step drag should produce at least one TextSelected event");
    }

    #endregion

    #region Multi-Click Semantics

    [FixedAvaloniaFact]
    public async Task SingleClickOnLetter_SelectsOnlyThatLetter()
    {
        // Clicking and immediately releasing on a single letter should
        // select only that letter's text (e.g., "H" not "Heartfelt").
        Assert.SkipWhen(PragmaticBook == null, PragmaticBookAbsenceReason());

        var vm = CreateViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        _windows.Show(window);
        await UiWait.WindowReadyAsync(window);

        await vm.LoadDocumentAsync(PragmaticBook);
        var indexDeadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < indexDeadline &&
               (vm.OperationStatus?.StartsWith("Indexing") ?? false))
            await Task.Delay(200);
        await Task.Delay(500);

        const int targetPageNumber = 15;
        var page = vm.PdfCoreDocument!.GetPage(targetPageNumber);
        var letters = page.Letters?.ToList() ?? new List<Letter>();
        var ordered = TextSelectionEngine.SortReadingOrder(letters);
        ordered.Should().NotBeEmpty("page 15 must have at least one letter to click");

        var singleLetter = ordered[0];

        vm.CurrentPageIndex = targetPageNumber - 1;
        vm.ViewMode = PdfViewMode.SinglePage; // #815: selection no longer forces single-page; these exercise the single-page path
        vm.IsTextSelectionMode = true;
        var viewer = await GetViewerReadyForModeAsync(window, InteractionMode.TextSelection);
        var overlay = viewer!.SinglePagePart.OverlayCanvas!;
        var letterWindow = ToWindowPoint(singleLetter, page, overlay, window);

        string? selectedText = null;
        viewer!.TextSelected += (_, e) => { selectedText = e.Text; };

        // Press and release at the same point.
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(letterWindow, MouseButton.Left);
            window.MouseUp(letterWindow, MouseButton.Left);
        });
        for (int i = 0; i < 3; i++) { await Task.Delay(100); window.UpdateLayout(); }

        selectedText.Should().Be(singleLetter.Value,
            "single-click on a letter must select only that letter");
    }

    [FixedAvaloniaFact]
    public async Task DoubleClickOnWord_SelectsTheWord()
    {
        // Rapid double-click on a letter should select the whole word
        // (if word-selection is implemented). If not, it falls back to
        // single-letter selection. This test documents current behavior.
        Assert.SkipWhen(PragmaticBook == null, PragmaticBookAbsenceReason());

        var vm = CreateViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        _windows.Show(window);
        await UiWait.WindowReadyAsync(window);

        await vm.LoadDocumentAsync(PragmaticBook);
        var indexDeadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < indexDeadline &&
               (vm.OperationStatus?.StartsWith("Indexing") ?? false))
            await Task.Delay(200);
        await Task.Delay(500);

        const int targetPageNumber = 15;
        var page = vm.PdfCoreDocument!.GetPage(targetPageNumber);
        var letters = page.Letters?.ToList() ?? new List<Letter>();
        var ordered = TextSelectionEngine.SortReadingOrder(letters);
        ordered.Count.Should().BeGreaterThanOrEqualTo(5, "page 15 must have at least 5 letters");

        var clickLetter = ordered[2]; // Middle of a word

        vm.CurrentPageIndex = targetPageNumber - 1;
        vm.ViewMode = PdfViewMode.SinglePage; // #815: selection no longer forces single-page; these exercise the single-page path
        vm.IsTextSelectionMode = true;
        var viewer = await GetViewerReadyForModeAsync(window, InteractionMode.TextSelection);
        var overlay = viewer!.SinglePagePart.OverlayCanvas!;
        var letterWindow = ToWindowPoint(clickLetter, page, overlay, window);

        string? selectedText = null;
        viewer!.TextSelected += (_, e) => { selectedText = e.Text; };

        // Double-click: press, release, press, release (rapid).
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(letterWindow, MouseButton.Left);
            window.MouseUp(letterWindow, MouseButton.Left);
        });
        await Task.Delay(100);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(letterWindow, MouseButton.Left);
            window.MouseUp(letterWindow, MouseButton.Left);
        });
        for (int i = 0; i < 3; i++) { await Task.Delay(100); window.UpdateLayout(); }

        // Current implementation: double-click produces a single-letter selection
        // because the viewer doesn't implement word-boundary detection in
        // MouseUp. Document this behavior; enhancement would be to implement
        // word selection via TextSelectionEngine word-boundary helpers.
        selectedText.Should().NotBeNullOrEmpty(
            "double-click must select at least one letter");
        _out.WriteLine($"Double-click selected: \"{selectedText}\" (word-boundary selection not yet implemented)");
    }

    #endregion

    #region Hover/State Tests

    [FixedAvaloniaFact]
    public async Task HoverOverLinkAnnotation_IndicatesInteractivity()
    {
        // When the user hovers over a link annotation, the viewer should
        // indicate it's clickable (cursor change to hand, visual feedback).
        // In headless mode, we can't easily detect cursor changes, but we
        // can verify that the link-hit-test infrastructure works.
        Assert.SkipWhen(PragmaticBook == null, PragmaticBookAbsenceReason());
        // #653: same root cause as ClickOnLinkAnnotation_FiresLinkClickedEvent
        // above (see the detailed comment there for why the failure was a
        // TranslatePoint-through-a-hidden-ancestor problem, not a
        // document-size/layout-timing race, and why InteractionLayer's own
        // Bounds is not the right thing to poll on). Continuous-mode link
        // hover is covered by ContinuousLinkInteractionTests (#667); this
        // test's scope stays single-page, forced here.
        var vm = CreateViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        _windows.Show(window);
        await UiWait.WindowReadyAsync(window);
        vm.ViewMode = PdfViewMode.SinglePage;

        await vm.LoadDocumentAsync(PragmaticBook);
        var indexDeadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < indexDeadline &&
               (vm.OperationStatus?.StartsWith("Indexing") ?? false))
            await Task.Delay(200);
        await Task.Delay(500);

        // Find a link to hover over.
        int linkPage = -1;
        PdfLink? targetLink = null;
        for (int p = 7; p <= 15 && p <= vm.TotalPages; p++)
        {
            var links = vm.PdfCoreDocument!.GetPage(p).GetLinks();
            var first = links.FirstOrDefault(l => l.DestinationPage != p);
            if (first != null) { linkPage = p; targetLink = first; break; }
        }
        targetLink.Should().NotBeNull("the Pragmatic book has internal links on its early pages");

        vm.CurrentPageIndex = linkPage - 1;

        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl");
        viewer.Should().NotBeNull();

        // Poll on the ScrollViewer that actually gates the click/hover-point
        // translation (IsVisible + laid out), not a fixed number of retries.
        var scrollViewer = viewer!.SinglePagePart.PdfScrollViewer;
        scrollViewer.Should().NotBeNull();
        var layoutDeadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < layoutDeadline &&
               (!scrollViewer!.IsVisible || scrollViewer.Bounds == default(Rect)))
        {
            await Task.Delay(150);
            window.UpdateLayout();
        }
        scrollViewer!.IsVisible.Should().BeTrue(
            "PdfScrollViewer must be visible (single-page mode) before a hover point can be translated through it");
        scrollViewer.Bounds.Should().NotBe(default(Rect),
            "PdfScrollViewer must be laid out before a hover point can be translated through it");

        var interaction = viewer!.SinglePagePart.InteractionLayer;
        interaction.Should().NotBeNull("InteractionLayer must exist");
        var page = vm.PdfCoreDocument!.GetPage(linkPage);
        await ScrollContentRectIntoView(window, scrollViewer!, viewer!, targetLink.Rect, page);
        var hoverPoint = ToWindowPoint(targetLink.Rect, page, interaction!, window);

        // Simulate hover (MouseMove without click).
        await Dispatcher.UIThread.InvokeAsync(() =>
            window.MouseMove(hoverPoint));
        await Task.Delay(150);

        // In a full UI, the cursor would change to Hand. In headless mode,
        // we verify the hit-test infrastructure by attempting a click and
        // confirming LinkClicked fires (which means the hover point was in
        // the link rect).
        bool linkFired = false;
        viewer!.LinkClicked += (_, args) => { linkFired = true; };

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(hoverPoint, MouseButton.Left);
            window.MouseUp(hoverPoint, MouseButton.Left);
        });
        for (int i = 0; i < 3; i++) { await Task.Delay(100); window.UpdateLayout(); }

        linkFired.Should().BeTrue(
            "hovering over (and clicking) a link must fire LinkClicked, " +
            "proving the link rect is correctly positioned");
    }

    #endregion

    #region Compound Workflows

    [FixedAvaloniaFact]
    public async Task OpenDocument_SelectText_VerifyCopiedText()
    {
        // End-to-end workflow: open PDF → switch to text-selection mode →
        // drag to select text → verify the clipboard gets the selected text.
        Assert.SkipWhen(PragmaticBook == null, PragmaticBookAbsenceReason());

        var vm = CreateViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        _windows.Show(window);
        await UiWait.WindowReadyAsync(window);

        // Step 1: Load document
        await vm.LoadDocumentAsync(PragmaticBook);
        var indexDeadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < indexDeadline &&
               (vm.OperationStatus?.StartsWith("Indexing") ?? false))
            await Task.Delay(200);
        await Task.Delay(500);

        vm.PdfCoreDocument.Should().NotBeNull();
        vm.TotalPages.Should().BeGreaterThan(0);

        // Step 2: Navigate to a page with text
        const int targetPageNumber = 15;
        var page = vm.PdfCoreDocument!.GetPage(targetPageNumber);
        var letters = page.Letters?.ToList() ?? new List<Letter>();
        var ordered = TextSelectionEngine.SortReadingOrder(letters);
        ordered.Count.Should().BeGreaterThanOrEqualTo(5, "page 15 must have at least 5 letters");

        vm.CurrentPageIndex = targetPageNumber - 1;

        // Step 3: Enable text-selection mode
        vm.ViewMode = PdfViewMode.SinglePage; // #815: selection no longer forces single-page; these exercise the single-page path
        vm.IsTextSelectionMode = true;
        var viewer = await GetViewerReadyForModeAsync(window, InteractionMode.TextSelection);
        viewer?.InteractionMode.Should().Be(Excise.Avalonia.Controls.InteractionMode.TextSelection);

        var initialHistoryCount = _clipboard.SetCount;

        // Step 4: Drag to select text
        var anchor = ordered[0];
        var focus = ordered[4];
        var expectedText = string.Concat(ordered.Take(5).Select(l => l.Value));

        var overlay = viewer!.SinglePagePart.OverlayCanvas!;
        var anchorWindow = ToWindowPoint(anchor, page, overlay, window);
        var focusWindow = ToWindowPoint(focus, page, overlay, window);

        await Dispatcher.UIThread.InvokeAsync(() =>
            window.MouseDown(anchorWindow, MouseButton.Left));
        await Task.Delay(50);
        await Dispatcher.UIThread.InvokeAsync(() =>
            window.MouseMove(focusWindow));
        await Task.Delay(50);
        await Dispatcher.UIThread.InvokeAsync(() =>
            window.MouseUp(focusWindow, MouseButton.Left));

        // Step 5: the selection is live — and NOTHING has been copied.
        // #1645: this used to assert the clipboard grew from the drag
        // alone. Selecting no longer copies: an ordinary click is a
        // one-character selection, and auto-copying it overwrote the user's
        // clipboard and pushed document fragments to every app that can read
        // it. The "not copied" half is the half that matters, so it is
        // asserted before the explicit copy below.
        for (int i = 0; i < 30 && string.IsNullOrEmpty(vm.SelectedText); i++)
            await Task.Delay(100);

        vm.SelectedText.Should().Be(expectedText, "the drag selects the text");
        _clipboard.SetCount.Should().Be(initialHistoryCount,
            "#1645: selecting must not copy — only an explicit Copy does");

        // Step 6: an explicit Copy puts exactly that text on the clipboard.
        await vm.CopyTextCommand.Execute().ToTask();
        for (int i = 0; i < 30 && _clipboard.SetCount == initialHistoryCount; i++)
            await Task.Delay(100);

        _clipboard.SetCount.Should().BeGreaterThan(initialHistoryCount,
            "Edit > Copy copies the live selection");
        _clipboard.Text.Should().Be(expectedText);
        _out.WriteLine($"Workflow complete: selected '{expectedText}', copied only on request");
    }

    #endregion

    #region Helpers

    /// <summary>
    /// #1768: the six call sites that used to follow an InteractionMode
    /// switch with a FIXED 10x150ms (1.5s) sleep, no matter how fast the
    /// mode actually propagated to the control — replaced with a poll on
    /// TWO conditions: InteractionMode itself (near-instant — it is a plain
    /// property set) AND the OverlayCanvas having a laid-out, non-zero size
    /// (the part that actually took the 1.5s: a hit-test point translated
    /// through an unlaid-out overlay silently lands at (0,0) and the click
    /// misses everything). The common case still returns almost
    /// immediately; a slow run gets the same 1.5s ceiling as before.
    /// </summary>
    private static async Task<PdfViewerControl> GetViewerReadyForModeAsync(
        MainWindow window, InteractionMode mode, int maxIterations = 10, int delayMs = 150)
    {
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
        for (int i = 0; i < maxIterations; i++)
        {
            var overlay = viewer.SinglePagePart.OverlayCanvas;
            if (viewer.InteractionMode == mode && overlay is { Bounds.Width: > 0 })
                break;
            await Task.Delay(delayMs);
            window.UpdateLayout();
        }
        viewer.InteractionMode.Should().Be(mode);
        await SinglePageViewerWaits.WaitForSinglePageLaidOutAsync(window, viewer);
        return viewer;
    }

    /// <summary>
    /// Scroll the single-page viewport so the given content rect is visible.
    /// Since the #693 display unification made fit-width actually fill the
    /// viewport, a link deep in the page can lie below the fold — a
    /// click/hover point translated to window coordinates would then land
    /// outside the viewer entirely and the event never reaches it.
    /// </summary>
    private static async Task ScrollContentRectIntoView(
        Window window, ScrollViewer scroller, PdfViewerControl viewer,
        PdfRectangle contentRect, PdfPage page)
    {
        var viewerRect = PdfCoordinateMapper.ToViewerDips(
            page, PdfPageRect.FromContentPoints(page.PageNumber, contentRect), RenderDpi);
        // Displayed position = viewer dips x zoom x 96/renderDpi (#693).
        var displayScale = viewer.ZoomLevel * 96.0 / 120.0;
        var targetY = Math.Max(0, viewerRect.Y * displayScale - scroller.Viewport.Height / 2);
        scroller.Offset = new Vector(scroller.Offset.X, targetY);
        await Task.Delay(100);
        window.UpdateLayout();
    }

    private static Point ToWindowPoint(Letter l, PdfPage page, Canvas overlay, Window window)
    {
        var r = l.GlyphRectangle;
        return ToWindowPoint(
            new PdfRectangle(
                (r.Left + r.Right) * 0.5,
                (r.Bottom + r.Top) * 0.5,
                (r.Left + r.Right) * 0.5,
                (r.Bottom + r.Top) * 0.5),
            page,
            overlay,
            window);
    }

    private static Point ToWindowPoint(PdfRectangle contentRect, PdfPage page, Canvas overlay, Window window)
    {
        var viewerPoint = PdfCoordinateMapper.ToViewerDips(
            page,
            PdfPageRect.FromContentPoints(page.PageNumber, contentRect),
            RenderDpi);
        return overlay.TranslatePoint(new Point(viewerPoint.X, viewerPoint.Y), window) ?? default;
    }

    private static (Point Start, Point End) ToWindowDragPoints(
        PdfRectangle contentRect,
        PdfPage page,
        Canvas overlay,
        Window window)
    {
        var viewerRect = PdfCoordinateMapper.ToViewerDips(
            page,
            PdfPageRect.FromContentPoints(page.PageNumber, contentRect),
            RenderDpi);
        var start = overlay.TranslatePoint(new Point(viewerRect.X, viewerRect.Y), window) ?? default;
        var end = overlay.TranslatePoint(new Point(viewerRect.Right, viewerRect.Y2), window) ?? default;
        return (start, end);
    }

    #endregion
}
