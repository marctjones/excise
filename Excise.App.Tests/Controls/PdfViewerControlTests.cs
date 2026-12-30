using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Excise.Authoring.Editing;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.App.Tests.Utilities;
using Xunit;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.Tests.Controls;

/// <summary>
/// Basic GUI verification tests for PdfViewerControl.
/// Ensures the control can be instantiated, loaded with documents,
/// and responds correctly to zoom/navigation commands.
/// </summary>
[Collection("AvaloniaTests")]
public class PdfViewerControlTests
{

    #region Instantiation Tests

    [FixedAvaloniaFact]
    public void PdfViewerControl_CanBeInstantiated()
    {
        // Act
        var control = new PdfViewerControl();

        // Assert
        control.Should().NotBeNull();
    }

    [FixedAvaloniaFact]
    public void PdfViewerControl_HasDefaultProperties()
    {
        // Arrange & Act
        var control = new PdfViewerControl();

        // Assert
        control.ZoomLevel.Should().Be(1.0);
        control.CurrentPage.Should().Be(1);
        control.InteractionMode.Should().Be(InteractionMode.None);
        control.Document.Should().BeNull();
    }

    [FixedAvaloniaFact]
    public void PdfViewerControl_IsKeyboardFocusable_AndExposesAutomationName()
    {
        var control = new PdfViewerControl();

        control.Focusable.Should().BeTrue();
        AutomationProperties.GetName(control).Should().Be("PDF viewer, no document loaded");
        AutomationProperties.GetHelpText(control).Should().Contain("Use Page Up and Page Down");
    }

    /// <summary>
    /// The viewer's error state shows and hides the error overlay.
    /// </summary>
    [FixedAvaloniaFact]
    public void PdfViewerControl_ErrorState_ShowsAndHidesTheErrorOverlay()
    {
        var control = new PdfViewerControl();
        var window = new Window { Content = control };
        window.Show();
        control.ErrorOverlay.IsVisible.Should().BeFalse();

        control.SetValue(PdfViewerControl.ErrorMessageProperty, "Failed to render page: planted");
        control.SetValue(PdfViewerControl.HasErrorProperty, true);

        control.ErrorOverlay.IsVisible.Should().BeTrue();
        control.ErrorMessageText.Text.Should().Be("Failed to render page: planted");

        control.SetValue(PdfViewerControl.HasErrorProperty, false);

        control.ErrorOverlay.IsVisible.Should().BeFalse();
        window.Close();
    }

    #endregion

    #region Document Loading Tests

    [FixedAvaloniaFact]
    public async Task PdfViewerControl_CanLoadDocument()
    {
        // Arrange
        var pdfPath = TestPdfGenerator.CreateSimplePdf("PdfViewerControlTests_LoadDoc");
        var control = new PdfViewerControl();

        // Act
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var doc = PdfCoreDocument.Open(pdfPath);
            control.Document = doc;
        });

        // Give time for rendering
        await Task.Delay(500);

        // Assert
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            control.Document.Should().NotBeNull();
            control.Document!.PageCount.Should().BeGreaterThan(0);
        });

        // Cleanup
        control.Document?.Dispose();
    }

    [FixedAvaloniaFact]
    public async Task PdfViewerControl_LoadMultiPageDocument_ShowsPageCount()
    {
        // Arrange
        var pdfPath = TestPdfGenerator.CreateMultiPagePdf("PdfViewerControlTests_MultiPage", pageCount: 3);
        var control = new PdfViewerControl();

        // Act
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var doc = PdfCoreDocument.Open(pdfPath);
            control.Document = doc;
        });

        await Task.Delay(500);

        // Assert
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            control.Document.Should().NotBeNull();
            control.Document!.PageCount.Should().Be(3);
        });

        // Cleanup
        control.Document?.Dispose();
    }

    [FixedAvaloniaFact]
    public async Task PdfViewerControl_DocumentAutomationHelpText_IncludesPageTextPreview()
    {
        var pdfPath = TestPdfGenerator.CreateSimpleTextPdf("PdfViewerControlTests_AutomationPreview", "Accessible Preview Text");
        var control = new PdfViewerControl();

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            control.Document = PdfCoreDocument.Open(pdfPath);
        });

        await Task.Delay(500);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            AutomationProperties.GetName(control).Should().Be("PDF viewer, page 1 of 1");
            // The preview is built only for an attached automation client (#2303).
            AutomationProperties.GetHelpText(control).Should().NotContain("Accessible Preview Text");
            ControlAutomationPeer.CreatePeerForElement(control);
            AutomationProperties.GetHelpText(control).Should().Contain("Accessible Preview Text");
        });

        control.Document?.Dispose();
    }

    #endregion

    #region Zoom Tests

    [FixedAvaloniaFact]
    public void PdfViewerControl_ZoomIn_IncreasesZoomLevel()
    {
        // Arrange
        var control = new PdfViewerControl();
        var initialZoom = control.ZoomLevel;

        // Act
        Dispatcher.UIThread.Invoke(() =>
        {
            control.ZoomLevel = initialZoom * 1.25; // Simulate zoom in
        });

        // Assert
        control.ZoomLevel.Should().BeGreaterThan(initialZoom);
    }

    [FixedAvaloniaFact]
    public void PdfViewerControl_ZoomOut_DecreasesZoomLevel()
    {
        // Arrange
        var control = new PdfViewerControl();
        control.ZoomLevel = 2.0;

        // Act
        Dispatcher.UIThread.Invoke(() =>
        {
            control.ZoomLevel = 2.0 / 1.25; // Simulate zoom out
        });

        // Assert
        control.ZoomLevel.Should().BeLessThan(2.0);
    }

    [FixedAvaloniaFact]
    public void PdfViewerControl_ZoomLevel_CanBeSetDirectly()
    {
        // Arrange
        var control = new PdfViewerControl();

        // Act
        Dispatcher.UIThread.Invoke(() =>
        {
            control.ZoomLevel = 1.5;
        });

        // Assert
        control.ZoomLevel.Should().Be(1.5);
    }

    [FixedAvaloniaFact]
    public void PdfViewerControl_KeyboardZoomShortcuts_UpdateZoom()
    {
        var control = new PdfViewerControl();

        RaiseViewerKey(control, Key.OemPlus, KeyModifiers.Control);

        control.ZoomLevel.Should().Be(1.25);
        AutomationProperties.GetItemStatus(control).Should().Contain("zoom 125");

        RaiseViewerKey(control, Key.D0, KeyModifiers.Control);

        control.ZoomLevel.Should().Be(1.0);
    }

    #endregion

    #region Page Navigation Tests

    [FixedAvaloniaFact]
    public async Task PdfViewerControl_CurrentPage_CanBeChanged()
    {
        // Arrange
        var pdfPath = TestPdfGenerator.CreateMultiPagePdf("PdfViewerControlTests_Navigation", pageCount: 3);
        var control = new PdfViewerControl();

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var doc = PdfCoreDocument.Open(pdfPath);
            control.Document = doc;
        });

        await Task.Delay(500);

        // Act
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            control.CurrentPage = 2;
        });

        // Assert
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            control.CurrentPage.Should().Be(2);
        });

        // Cleanup
        control.Document?.Dispose();
    }

    [FixedAvaloniaFact]
    public async Task PdfViewerControl_CanNavigateToLastPage()
    {
        // Arrange
        var pdfPath = TestPdfGenerator.CreateMultiPagePdf("PdfViewerControlTests_LastPage", pageCount: 5);
        var control = new PdfViewerControl();

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var doc = PdfCoreDocument.Open(pdfPath);
            control.Document = doc;
        });

        await Task.Delay(500);

        // Act
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            control.CurrentPage = control.Document!.PageCount;
        });

        // Assert
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            control.CurrentPage.Should().Be(5);
        });

        // Cleanup
        control.Document?.Dispose();
    }

    [FixedAvaloniaFact]
    public async Task PdfViewerControl_KeyboardPageShortcuts_UpdateCurrentPage()
    {
        var pdfPath = TestPdfGenerator.CreateMultiPagePdf("PdfViewerControlTests_AccessibleKeyboard", pageCount: 3);
        var control = new PdfViewerControl();

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            control.Document = PdfCoreDocument.Open(pdfPath);

            RaiseViewerKey(control, Key.PageDown);
            control.CurrentPage.Should().Be(2);

            RaiseViewerKey(control, Key.End);
            control.CurrentPage.Should().Be(3);

            RaiseViewerKey(control, Key.PageUp);
            control.CurrentPage.Should().Be(2);

            RaiseViewerKey(control, Key.Home);
            control.CurrentPage.Should().Be(1);
        });

        control.Document?.Dispose();
    }

    #endregion

    private static void RaiseViewerKey(PdfViewerControl control, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        var args = new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Route = RoutingStrategies.Tunnel | RoutingStrategies.Bubble,
            Key = key,
            KeyModifiers = modifiers,
        };
        control.RaiseEvent(args);
        args.Handled.Should().BeTrue();
    }

    #region Interaction Mode Tests

    [FixedAvaloniaFact]
    public void PdfViewerControl_InteractionMode_CanBeChanged()
    {
        // Arrange
        var control = new PdfViewerControl();

        // Act
        Dispatcher.UIThread.Invoke(() =>
        {
            control.InteractionMode = InteractionMode.Redaction;
        });

        // Assert
        control.InteractionMode.Should().Be(InteractionMode.Redaction);
    }

    [FixedAvaloniaFact]
    public void PdfViewerControl_InteractionMode_CanBeSwitched()
    {
        // Arrange
        var control = new PdfViewerControl();
        control.InteractionMode = InteractionMode.Redaction;

        // Act
        Dispatcher.UIThread.Invoke(() =>
        {
            control.InteractionMode = InteractionMode.TextSelection;
        });

        // Assert
        control.InteractionMode.Should().Be(InteractionMode.TextSelection);
    }

    [FixedAvaloniaFact]
    public async Task PdfViewerControl_TypewriterOperations_ShowEditorForCurrentPage()
    {
        var control = new PdfViewerControl();

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var doc = PdfCoreDocument.CreateNew();
            doc.Pages.AddBlank(300, 400);
            doc.Pages.AddBlank(300, 400);
            control.Document = doc;
            control.CurrentPage = 1;
            control.InteractionMode = InteractionMode.Typewriter;
            control.TypewriterTextOperations = new[]
            {
                PdfTypewriterTextOperation.Create(
                    1,
                    new PdfRectangle(40, 250, 240, 290),
                    "Visible note"),
                PdfTypewriterTextOperation.Create(
                    2,
                    new PdfRectangle(40, 250, 240, 290),
                    "Other page note"),
            };
        });

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var layer = control.PageLayerCanvas(PageLayer.Typewriter);

            layer.Should().NotBeNull();
            layer!.Children.Should().HaveCount(1);
        });

        control.Document?.Dispose();
    }

    #endregion

    #region Event Tests

    [FixedAvaloniaFact]
    public async Task PdfViewerControl_PageChanged_FiresEvent()
    {
        // Arrange
        var pdfPath = TestPdfGenerator.CreateMultiPagePdf("PdfViewerControlTests_PageEvent", pageCount: 3);
        var control = new PdfViewerControl();
        int? observedPageNumber = null;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var doc = PdfCoreDocument.Open(pdfPath);
            control.Document = doc;
            // Subscribe inside the same UI-thread queue to guarantee the
            // handler is wired before any later property change can route
            // through it. We filter on PageNumber == 2 so the page-1 render
            // that the Document setter kicks off doesn't trip us.
            control.PageChanged += (s, e) =>
            {
                if (e.PageNumber == 2) observedPageNumber = e.PageNumber;
            };
        });

        // Act
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            control.CurrentPage = 2;
        });

        // Poll for the event with a long deadline. The PageChanged chain is:
        //   property hook → async void OnCurrentPageChanged
        //                 → await RenderCurrentPageAsync (Task.Run + dispatcher hop)
        //                 → PageChanged?.Invoke(...)
        // Under shared-dispatcher load (other AvaloniaFact tests sharing the
        // process) the threadpool render and the dispatcher round-trip can
        // run several seconds. Polling lets us yield back to the dispatcher
        // repeatedly so its work queue actually drains.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (DateTime.UtcNow < deadline && observedPageNumber == null)
        {
            await Task.Delay(50);
        }

        // Assert
        observedPageNumber.Should().Be(2,
            "PageChanged should fire after CurrentPage advances; if this times out, " +
            "the OnCurrentPageChanged → RenderCurrentPageAsync → event chain stalled.");

        // Cleanup
        control.Document?.Dispose();
    }

    #endregion

    #region Continuous View Mode (#371)

    [FixedAvaloniaFact]
    public void ViewMode_DefaultsToSinglePage()
    {
        new PdfViewerControl().ViewMode.Should().Be(PdfViewMode.SinglePage);
    }

    [FixedAvaloniaFact]
    public void EnteringAnEditingMode_InContinuous_StaysThere()
    {
        // #2873: every tool works in the view the reader is in.
        foreach (var editing in new[] { InteractionMode.Redaction, InteractionMode.FormAuthoring })
        {
            var control = new PdfViewerControl { ViewMode = PdfViewMode.Continuous };

            control.InteractionMode = editing;

            control.ViewMode.Should().Be(PdfViewMode.Continuous);
        }
    }

    [FixedAvaloniaFact]
    public void EnteringTextSelection_InContinuous_StaysInContinuous()
    {
        // #815: selecting text is a reading-view affordance, not an edit. Entering
        // it must keep the continuous reading view rather than snapping to
        // single-page (which is what made it undiscoverable).
        var control = new PdfViewerControl { ViewMode = PdfViewMode.Continuous };

        control.InteractionMode = InteractionMode.TextSelection;

        control.ViewMode.Should().Be(PdfViewMode.Continuous,
            "text selection works in the continuous view and must not force single-page");
    }

    [FixedAvaloniaFact]
    public void ContinuousMode_BuildsOneSlotPerPage()
    {
        // Open from bytes and delete the temp file up front: opening by
        // path keeps a live file stream, and deleting a still-open file
        // throws IOException on Windows (fine on Unix — which is why this
        // only surfaced when #647's Windows CI leg first got this far).
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"excise_cont_{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 3);
        var bytes = System.IO.File.ReadAllBytes(path);
        System.IO.File.Delete(path);

        var control = new PdfViewerControl { Document = PdfCoreDocument.Open(bytes) };
        control.ViewMode = PdfViewMode.Continuous;

        var items = control.ContinuousPart.ContinuousItems!;
        items.ItemsSource.Should().NotBeNull();
        items.ItemsSource!.Cast<PdfPageSlot>().Select(s => s.PageNumber)
            .Should().Equal(1, 2, 3);
    }

    [FixedAvaloniaFact]
    public void ContinuousSlot_DisplayWidthScalesWithZoom()
    {
        var control = new PdfViewerControl { Document = PdfCoreDocument.Open(TestPdfGenerator.CreateSimplePdf("zoom")) };
        control.ViewMode = PdfViewMode.Continuous;

        var slot = control.ContinuousPart.ContinuousItems!
            .ItemsSource!.Cast<PdfPageSlot>().First();
        var widthAt1x = slot.DisplayWidth;
        widthAt1x.Should().BeGreaterThan(0);

        control.ZoomLevel = 2.0;

        slot.DisplayWidth.Should().BeApproximately(widthAt1x * 2.0, 0.5,
            "page slots resize with zoom so the reading view scales");
    }

    [FixedAvaloniaFact]
    public void ContinuousMode_TwoPages_ShowsRowsOfTwo_AndTheCoverAlone()
    {
        // #2313: Two Pages lays the page list out in rows; with a cover, page 1 sits alone
        // on the right and the rest pair up as 2|3, 4|5.
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"excise_spread_{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 5);
        var bytes = System.IO.File.ReadAllBytes(path);
        System.IO.File.Delete(path);

        var control = new PdfViewerControl { Document = PdfCoreDocument.Open(bytes) };
        control.ViewMode = PdfViewMode.Continuous;
        control.PageSpread = PdfPageSpread.TwoPages;
        Dispatcher.UIThread.RunJobs();

        var rows = control.ContinuousPart.ContinuousItems!.ItemsSource!.Cast<PdfSpreadRow>().ToArray();
        rows.Select(r => (r.Left?.PageNumber, r.Right?.PageNumber)).Should().Equal(
            ((int?)1, (int?)2), (3, 4), (5, null));

        control.PageSpread = PdfPageSpread.TwoPagesWithCover;
        Dispatcher.UIThread.RunJobs();
        rows = control.ContinuousPart.ContinuousItems!.ItemsSource!.Cast<PdfSpreadRow>().ToArray();
        rows.Select(r => (r.Left?.PageNumber, r.Right?.PageNumber)).Should().Equal(
            ((int?)null, (int?)1), (2, 3), (4, 5));

        control.PageSpread = PdfPageSpread.Single;
        Dispatcher.UIThread.RunJobs();
        control.ContinuousPart.ContinuousItems!.ItemsSource!.Cast<PdfPageSlot>().Should().HaveCount(5);
    }

    [Fact]
    public void TwoPageLayout_SharesRowTops_AndHitTestsEachHalf()
    {
        // #2313: pages in one row share a top and the row height is the taller page's; the
        // hit test finds the right-hand page by x, and the gap between them maps to nothing.
        var slots = new List<PdfPageSlot>
        {
            new(1, 600, 800, 1.0),
            new(2, 500, 700, 1.0),
            new(3, 600, 800, 1.0),
        };
        var rows = PdfSpreadRow.Build(slots, coverAlone: false);
        ContinuousPageView.ApplySpreadLayout(rows, 1.0);

        slots[0].TopDip.Should().Be(slots[1].TopDip);
        slots[1].RowHeightDip.Should().Be(slots[0].DisplayHeight);
        slots[2].TopDip.Should().Be(Math.Ceiling(slots[0].DisplayHeight) + PdfViewerControl.PageGapDip, "layout gives a page whole pixels");
        PdfViewerControl.FindTopVisibleContinuousPage(slots, slots[2].TopDip + 1).Should().Be(3);

        var column = rows[0].ColumnWidth;
        var rowWidth = (2 * column) + PdfViewerControl.PageGapDip;
        var itemsWidth = rowWidth + 100;   // the row is centred: 50 dip either side
        var rightPageLeft = 50 + column + PdfViewerControl.PageGapDip + ((column - slots[1].DisplayWidth) / 2);

        PdfViewerControl.TryMapContinuousPointToPage(slots, itemsWidth, new Point(rightPageLeft + 5, 10), out var page, out var local)
            .Should().BeTrue();
        page.Should().Be(2);
        local.X.Should().BeApproximately(5, 1e-9);

        PdfViewerControl.TryMapContinuousPointToPage(slots, itemsWidth, new Point(55, 10), out page, out _).Should().BeTrue();
        page.Should().Be(1);

        PdfViewerControl.TryMapContinuousPointToPage(slots, itemsWidth, new Point(50 + column + 6, 10), out _, out _)
            .Should().BeFalse("the gap between the pages is not a page");
        PdfViewerControl.TryMapContinuousPointToPage(slots, itemsWidth, new Point(rightPageLeft + 5, slots[1].DisplayHeight + 5), out _, out _)
            .Should().BeFalse("below the shorter page, beside the taller one, is not a page");
    }

    [FixedAvaloniaFact]
    public void ContinuousMode_CachesSlotTopOffsetsForScrollLookup()
    {
        // Bytes-based open + upfront delete: see ContinuousMode_BuildsOneSlotPerPage.
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"excise_cont_offsets_{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 3);
        var bytes = System.IO.File.ReadAllBytes(path);
        System.IO.File.Delete(path);

        var control = new PdfViewerControl { Document = PdfCoreDocument.Open(bytes) };
        control.ViewMode = PdfViewMode.Continuous;

        var slots = control.ContinuousPart.ContinuousItems!
            .ItemsSource!.Cast<PdfPageSlot>().ToArray();

        slots[0].TopDip.Should().Be(0);
        slots[1].TopDip.Should().BeApproximately(
            slots[0].DisplayHeight + 12.0,
            0.01,
            "slot offsets should be precomputed once instead of summed on every scroll event");
        PdfViewerControl.FindTopVisibleContinuousPage(slots, slots[1].TopDip + 1)
            .Should().Be(2);

        // #2331: a page shorter than the viewport can never reach the top, so
        // at the end of the scroll range the current page is the last page.
        var lastSlot = slots[^1];
        var maxOffset = lastSlot.TopDip + lastSlot.DisplayHeight - (lastSlot.DisplayHeight * 1.5);
        var viewportAtEnd = lastSlot.DisplayHeight * 1.5;
        PdfViewerControl.FindReadingContinuousPage(slots, maxOffset, viewportAtEnd)
            .Should().Be(slots.Length, "the last page is wholly in view, the page above it only half");
        PdfViewerControl.FindReadingContinuousPage(slots, slots[1].TopDip, slots[1].DisplayHeight)
            .Should().Be(2);

        // Several whole pages in view (a small zoom): the first of them is the reader's page.
        PdfViewerControl.FindReadingContinuousPage(slots, 0, slots[0].DisplayHeight * 3)
            .Should().Be(1, "with pages 1 and 2 both whole on screen, the reader is on page 1");

        // #1650: the page a "current page" command acts on is the page with the
        // MOST VISIBLE AREA, which is a different question. Scroll so that only
        // the last 2 dip of page 1 are on screen and the rest of the viewport
        // is page 2: top-visible says 1, most-visible says 2, and the commands
        // must follow most-visible. Before this, Remove Current Page there
        // removed page 1.
        var sliver = slots[0].TopDip + slots[0].DisplayHeight - 2;
        var viewport = slots[1].DisplayHeight;

        PdfViewerControl.FindTopVisibleContinuousPage(slots, sliver)
            .Should().Be(1, "page 1 still owns the top edge of the viewport");
        PdfViewerControl.FindReadingContinuousPage(slots, sliver, viewport)
            .Should().Be(2, "page 2 fills the viewport; page 1 has 2 dip of it");

        // At the top of the document, both agree.
        PdfViewerControl.FindReadingContinuousPage(slots, 1, viewport)
            .Should().Be(1);

        // No viewport yet (a measure pass before the scroll viewer is sized):
        // fall back rather than answer page 1 regardless of the offset.
        PdfViewerControl.FindReadingContinuousPage(slots, slots[1].TopDip + 1, 0)
            .Should().Be(2);
    }

    [FixedAvaloniaFact]
    public void ContinuousGrid_AlignsToQuantumAndExpandsBeyondViewportForScrollCoalescing()
    {
        // #848: the single sliding band was replaced by a grid of quantum-aligned
        // cells. Overscan + quantum alignment still hold, now per cell: nearby
        // scroll offsets require the same (Col, Row) cells → same cache keys.
        var slot = new PdfPageSlot(pageNumber: 1, widthPt: 612, heightPt: 792, zoom: 2.0);

        var cells = PdfViewerControl.RequiredTileCells(
            slot.DisplayWidth, slot.DisplayHeight, pageTopDip: 0,
            viewportOffset: new Vector(0, 600), viewport: new Size(900, 500),
            PdfViewerControl.ContinuousTileQuantumDip, PdfViewerControl.ContinuousTileOverscanDip);

        cells.Should().NotBeEmpty();

        foreach (var c in cells)
        {
            (c.XDip % PdfViewerControl.ContinuousTileQuantumDip).Should().Be(0,
                "cell starts are on the quantum lattice so nearby scroll offsets reuse the same cache key");
            (c.YDip % PdfViewerControl.ContinuousTileQuantumDip).Should().Be(0);
        }

        double coverTop = cells.Min(c => c.YDip);
        double coverBottom = cells.Max(c => c.YDip + c.HeightDip);
        coverTop.Should().BeLessThanOrEqualTo(600,
            "the grid should extend before the visible viewport to absorb small scroll deltas");
        coverBottom.Should().BeGreaterThanOrEqualTo(1_100,
            "the grid should cover the visible viewport plus overscan");
    }

    [Fact]
    public void ContinuousMosaic_TilesCellsEdgeToEdge_NoGapNoOverlap()
    {
        // #848 seam fix: cells are composited into ONE bitmap by laying them out
        // edge-to-edge at cumulative integer pixel offsets. This pins that the
        // mosaic tiles the buffer exactly — every cell abuts its neighbours with no
        // gap (which would be a seam) and no overlap, and the total equals the sum
        // of column widths / row heights. A 2x3 grid with uneven (edge) cell sizes.
        var cells = new[]
        {
            (Col: 0, Row: 0, PxW: 640, PxH: 640),
            (Col: 1, Row: 0, PxW: 640, PxH: 640),
            (Col: 2, Row: 0, PxW: 385, PxH: 640),  // right edge column: narrower
            (Col: 0, Row: 1, PxW: 640, PxH: 206),  // bottom edge row: shorter
            (Col: 1, Row: 1, PxW: 640, PxH: 206),
            (Col: 2, Row: 1, PxW: 385, PxH: 206),
        };

        var (totalW, totalH, offsets) = PdfViewerControl.ComputeMosaic(cells);

        totalW.Should().Be(640 + 640 + 385, "columns tile the full width with no gap/overlap");
        totalH.Should().Be(640 + 206, "rows tile the full height with no gap/overlap");

        // Every cell's rect stays inside the buffer and abuts its right/bottom
        // neighbour exactly (this cell's right edge == next column's left edge).
        var byCell = cells.ToDictionary(c => (c.Col, c.Row));
        foreach (var c in cells)
        {
            var (x, y) = offsets[(c.Col, c.Row)];
            (x + c.PxW).Should().BeLessThanOrEqualTo(totalW);
            (y + c.PxH).Should().BeLessThanOrEqualTo(totalH);

            if (byCell.TryGetValue((c.Col + 1, c.Row), out var right))
                offsets[(right.Col, right.Row)].Item1.Should().Be(x + c.PxW,
                    "the right neighbour starts exactly where this cell ends — no seam, no overlap");
            if (byCell.TryGetValue((c.Col, c.Row + 1), out var below))
                offsets[(below.Col, below.Row)].Item2.Should().Be(y + c.PxH,
                    "the cell below starts exactly where this cell ends — no seam, no overlap");
        }
    }

    #endregion
}
