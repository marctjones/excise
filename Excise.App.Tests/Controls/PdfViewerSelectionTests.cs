using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Excise.App.Tests.Utilities;
using Excise.Core.Graphics;
using Xunit;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.Tests.Controls;

/// <summary>
/// GUI coverage for the text-selection highlight ("selection box"), #815.
///
/// These drive a REAL routed pointer gesture (press at a known glyph → drag to
/// another glyph) through the control's interaction pipeline and assert that the
/// TextSelectionLayer acquires highlight rectangles at the correct ON-SCREEN
/// position.
///
/// The position oracle is deliberately NOT <c>PdfRectangleToDips</c> compared to
/// itself (that is tautological and blind to the exact "highlight far to the
/// left" layout regression the axaml <c>ZoomHost</c> centering fixes). Instead we
/// verify the drawn rectangles' real layout geometry: (1) the highlight canvas
/// and the page image share an origin, and (2) each drawn rect lands at the
/// glyph's MediaBox fraction inside the page image's bounds — computed
/// independently from PDF content coordinates. An origin/centering offset trips
/// both.
/// </summary>
[Collection("AvaloniaTests")]
public class PdfViewerSelectionTests
{
    [FixedAvaloniaTheory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public async Task SinglePageDrag_DrawsHighlightOverSelectedGlyphs_AtCorrectOnPagePositions(int rotation)
    {
        // Text placed well away from the left/top edges so an origin/centering
        // offset in the overlay would push the highlight off the glyphs.
        var bytes = TestPdfGenerator.CreatePdfWithTextAtPosition("SELECTME", x: 220, y: 500, fontSize: 24);

        PdfCoreDocument doc = null!;
        PdfViewerControl control = null!;
        Window window = null!;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            doc = PdfCoreDocument.Open(bytes);
            doc.GetPage(1).Rotation = rotation;
            control = new PdfViewerControl { Document = doc, CurrentPage = 1 };
            window = new Window { Content = control, Width = 900, Height = 1000 };
            window.Show();
        });

        // Wait until the page image has rendered (real Bounds) and the page's
        // letters are available.
        Image? pdfImage = null;
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            bool ready = false;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                window.UpdateLayout();
                pdfImage = control.SinglePagePart.PdfImage;
                ready = pdfImage is { } img
                        && img.IsAttachedToVisualTree()
                        && img.Bounds.Width > 1
                        && doc.GetPage(1).Letters.Count > 0;
            });
            if (ready) break;
            await Task.Delay(100);
        }

        var letters = doc.GetPage(1).Letters;
        letters.Should().NotBeEmpty("the test PDF has extractable glyphs to select");

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.UpdateLayout();
            control.InteractionMode = InteractionMode.TextSelection;

            var overlay = control.SinglePagePart.OverlayCanvas!;
            overlay.IsAttachedToVisualTree().Should().BeTrue();

            // Press at the visually leftmost glyph, drag to the rightmost. Pointer
            // positions are reported relative to the OverlayCanvas (the control
            // reads the press point off it), so rootVisual == overlay makes
            // GetPosition an identity and the injected DIP point is what the
            // hit-test sees.
            var leftmost = letters.OrderBy(l => l.GlyphRectangle.Left).First();
            var rightmost = letters.OrderByDescending(l => l.GlyphRectangle.Right).First();
            var anchorDip = control.SinglePagePart.GlyphRectToViewerDipsForTest(leftmost.GlyphRectangle);
            var focusDip = control.SinglePagePart.GlyphRectToViewerDipsForTest(rightmost.GlyphRectangle);
            RaiseSelectionDrag(overlay, anchorDip.Center, focusDip.Center);
        });

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var layer = control.SinglePagePart.TextSelectionLayer!;
            var overlay = control.SinglePagePart.OverlayCanvas!;
            var img = control.SinglePagePart.PdfImage!;

            var rects = layer.Children.OfType<Rectangle>().ToList();

            // 1) A real, multi-glyph selection was drawn.
            rects.Should().NotBeEmpty("dragging across the line must draw a highlight");
            rects.Count.Should().BeGreaterThanOrEqualTo(2,
                "dragging from the leftmost to the rightmost glyph highlights several glyphs");

            // 2) Layout oracle A — the highlight layer and the page image share an
            //    origin. The "highlight far to the left" regression breaks exactly
            //    this (overlay anchored at the widened grid's left edge while the
            //    image centers), and PdfRectangleToDips cannot see it.
            var sharedOrigin = overlay.TranslatePoint(new Point(0, 0), img);
            sharedOrigin.Should().NotBeNull();
            sharedOrigin!.Value.X.Should().BeApproximately(0, 1.5,
                "the selection overlay and the page image must share a horizontal origin");
            sharedOrigin.Value.Y.Should().BeApproximately(0, 1.5,
                "the selection overlay and the page image must share a vertical origin");

            // 3) Layout oracle B — EVERY drawn highlight lands on a real glyph.
            //    Each letter's expected on-screen rect is computed independently
            //    from PDF content coordinates (visual = content shifted to the
            //    MediaBox origin, Y flipped; rotation-0 page) as a fraction of the
            //    page image bounds. A drawn rect, translated into the page image's
            //    own coordinate space, must have its center inside one of those
            //    expected glyph rects. An origin/centering offset moves the drawn
            //    rects off every glyph and trips this — PdfRectangleToDips cannot.
            var page = doc.GetPage(1);
            var mb = page.MediaBox.Normalize();
            double imgW = img.Bounds.Width, imgH = img.Bounds.Height;
            imgW.Should().BeGreaterThan(0);

            Rect ExpectedGlyphImageRect(Excise.Core.Graphics.Letter l)
            {
                var g = l.GlyphRectangle;
                // Independent quarter-turn geometry, not the production mapper (#1983).
                var (left, top, right, bottom, width, height) = rotation switch
                {
                    90 => (g.Bottom - mb.Bottom, g.Left - mb.Left, g.Top - mb.Bottom, g.Right - mb.Left, mb.Height, mb.Width),
                    180 => (mb.Right - g.Right, g.Bottom - mb.Bottom, mb.Right - g.Left, g.Top - mb.Bottom, mb.Width, mb.Height),
                    270 => (mb.Top - g.Top, mb.Right - g.Right, mb.Top - g.Bottom, mb.Right - g.Left, mb.Height, mb.Width),
                    _ => (g.Left - mb.Left, mb.Top - g.Top, g.Right - mb.Left, mb.Top - g.Bottom, mb.Width, mb.Height)
                };
                double x0 = left / width * imgW;
                double y0 = top / height * imgH;
                double x1 = right / width * imgW;
                double y1 = bottom / height * imgH;
                return new Rect(x0, y0, x1 - x0, y1 - y0);
            }
            var expectedGlyphRects = letters.Select(ExpectedGlyphImageRect).ToList();
            double pad = Math.Max(4.0, imgW * 0.02); // glyph-metric slack

            foreach (var r in rects)
            {
                var tl = r.TranslatePoint(new Point(0, 0), img);
                tl.Should().NotBeNull("each highlight rect must be resolvable into page-image space");
                var drawn = new Rect(tl!.Value.X, tl.Value.Y, r.Bounds.Width, r.Bounds.Height);

                // On-page.
                drawn.X.Should().BeGreaterThanOrEqualTo(-pad, "highlight must not spill off the left of the page");
                drawn.Y.Should().BeGreaterThanOrEqualTo(-pad, "highlight must not spill off the top of the page");
                drawn.Right.Should().BeLessThanOrEqualTo(imgW + pad, "highlight must not spill off the right of the page");
                drawn.Bottom.Should().BeLessThanOrEqualTo(imgH + pad, "highlight must not spill off the bottom of the page");

                // Sits on a real glyph.
                var c = drawn.Center;
                expectedGlyphRects.Should().Contain(
                    e => c.X >= e.X - pad && c.X <= e.Right + pad && c.Y >= e.Y - pad && c.Y <= e.Bottom + pad,
                    "every drawn highlight rect must sit over one of the page's glyphs, not off to the side");
            }

            // The highlight as a whole spans a meaningful width of the line (a
            // left-to-right drag, not a single-glyph blip).
            bool vertical = rotation is 90 or 270;
            var drawnStart = rects.Min(r => vertical
                ? r.TranslatePoint(new Point(0, 0), img)!.Value.Y
                : r.TranslatePoint(new Point(0, 0), img)!.Value.X);
            var drawnEnd = rects.Max(r => vertical
                ? r.TranslatePoint(new Point(0, 0), img)!.Value.Y + r.Bounds.Height
                : r.TranslatePoint(new Point(0, 0), img)!.Value.X + r.Bounds.Width);
            (drawnEnd - drawnStart).Should().BeGreaterThan((vertical ? imgH : imgW) * 0.05,
                "dragging across the line must select more than a single glyph at every rotation");
        });

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.Close();
            doc.Dispose();
        });
    }

    [FixedAvaloniaFact]
    public async Task ClearSelectionHighlight_EmptiesTheLayer()
    {
        var bytes = TestPdfGenerator.CreatePdfWithTextAtPosition("CLEARME", x: 200, y: 480, fontSize: 24);

        PdfCoreDocument doc = null!;
        PdfViewerControl control = null!;
        Window window = null!;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            doc = PdfCoreDocument.Open(bytes);
            control = new PdfViewerControl { Document = doc, CurrentPage = 1 };
            window = new Window { Content = control, Width = 900, Height = 1000 };
            window.Show();
        });

        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            bool ready = false;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                window.UpdateLayout();
                var img = control.SinglePagePart.PdfImage;
                ready = img is { } i && i.Bounds.Width > 1 && doc.GetPage(1).Letters.Count > 0;
            });
            if (ready) break;
            await Task.Delay(100);
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.UpdateLayout();
            control.InteractionMode = InteractionMode.TextSelection;
            var overlay = control.SinglePagePart.OverlayCanvas!;
            var letters = doc.GetPage(1).Letters;
            var a = control.SinglePagePart.GlyphRectToViewerDipsForTest(letters[0].GlyphRectangle);
            var f = control.SinglePagePart.GlyphRectToViewerDipsForTest(letters[^1].GlyphRectangle);
            RaiseSelectionDrag(overlay, a.Center, f.Center);

            control.SinglePagePart.TextSelectionLayer!.Children.OfType<Rectangle>()
                .Should().NotBeEmpty("a drag drew a highlight");

            control.ClearSelectionHighlight();

            control.SinglePagePart.TextSelectionLayer!.Children
                .Should().BeEmpty("ClearSelectionHighlight removes every highlight rect");
        });

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.Close();
            doc.Dispose();
        });
    }

    // ── Continuous (reading) view selection (#815) ──────────────────────────

    [FixedAvaloniaFact]
    public async Task ContinuousViewDrag_DrawsPerPageHighlight_OverSelectedGlyphs()
    {
        var bytes = TestPdfGenerator.CreatePdfWithTextAtPosition("READINGVIEW", x: 180, y: 520, fontSize: 26);

        PdfCoreDocument doc = null!;
        PdfViewerControl control = null!;
        Window window = null!;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            doc = PdfCoreDocument.Open(bytes);
            control = new PdfViewerControl { Document = doc, CurrentPage = 1 };
            control.ViewMode = PdfViewMode.Continuous;
            window = new Window { Content = control, Width = 900, Height = 1100 };
            window.Show();
        });

        // Wait for continuous slots to exist and the items panel to lay out.
        ItemsControl items = null!;
        PdfPageSlot slot = null!;
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            bool ready = false;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                window.UpdateLayout();
                items = control.ContinuousPart.ContinuousItems!;
                slot = items.ItemsSource?.Cast<PdfPageSlot>().FirstOrDefault()!;
                ready = slot != null && items.Bounds.Width > 1 && slot.DisplayWidth > 1
                        && doc.GetPage(1).Letters.Count > 0;
            });
            if (ready) break;
            await Task.Delay(100);
        }

        slot.Should().NotBeNull("continuous view builds one slot for the single page");
        var letters = doc.GetPage(1).Letters;
        letters.Should().NotBeEmpty();

        double zoom = 0, itemsWidth = 0, topDip = 0, dispW = 0;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            zoom = control.ZoomLevel;
            itemsWidth = items.Bounds.Width;
            topDip = slot.TopDip;
            dispW = slot.DisplayWidth;
        });

        var page = doc.GetPage(1);
        var mb = page.MediaBox.Normalize();
        double upp = PdfViewerControl.PointsToDip * zoom;   // page-local DIP per PDF point
        double xOffset = Math.Max(0, (itemsWidth - dispW) / 2);

        // Rotation-0 page: page-local DIP of a content point. Items-coordinate =
        // page-local + centering x-offset + slot top.
        Point ItemsCenter(Excise.Core.Graphics.Letter l)
        {
            var g = l.GlyphRectangle;
            double localX = ((g.Left + g.Right) / 2 - mb.Left) * upp;
            double localY = (mb.Top - (g.Top + g.Bottom) / 2) * upp;
            return new Point(xOffset + localX, topDip + localY);
        }

        var leftmost = letters.OrderBy(l => l.GlyphRectangle.Left).First();
        var rightmost = letters.OrderByDescending(l => l.GlyphRectangle.Right).First();

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            control.InteractionMode = InteractionMode.TextSelection;
            // Text selection must NOT force single-page anymore (#815).
            control.ViewMode.Should().Be(PdfViewMode.Continuous,
                "text selection is a read affordance and stays in the continuous reading view");

            RaiseSelectionDrag(items, ItemsCenter(leftmost), ItemsCenter(rightmost));
        });

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            // The page's slot got highlight rects; no other slot did.
            var slots = items.ItemsSource!.Cast<PdfPageSlot>().ToList();
            var target = slots.Single(s => s.PageNumber == 1);
            target.SelectionRects.Count.Should().BeGreaterThanOrEqualTo(2,
                "dragging across the line highlights several glyphs on that page");
            slots.Where(s => s.PageNumber != 1).Should().OnlyContain(s => s.SelectionRects.Count == 0,
                "only the page under the drag is highlighted");

            // Each highlight rect sits over a real glyph, at its independently
            // computed page-local position (visual = content shifted to MediaBox
            // origin, Y flipped; rotation-0 page). This is not ToContinuousDips
            // compared to itself — the expected geometry is derived by hand.
            Rect ExpectedLocal(Excise.Core.Graphics.Letter l)
            {
                var g = l.GlyphRectangle;
                double x = (g.Left - mb.Left) * upp;
                double y = (mb.Top - g.Top) * upp;
                return new Rect(x, y, g.Width * upp, g.Height * upp);
            }
            var expected = letters.Select(ExpectedLocal).ToList();
            double pad = Math.Max(4.0, dispW * 0.02);

            foreach (var hl in target.SelectionRects)
            {
                // On-page.
                hl.X.Should().BeGreaterThanOrEqualTo(-pad);
                hl.Y.Should().BeGreaterThanOrEqualTo(-pad);
                (hl.X + hl.Width).Should().BeLessThanOrEqualTo(slot.DisplayWidth + pad);
                (hl.Y + hl.Height).Should().BeLessThanOrEqualTo(slot.DisplayHeight + pad);

                // Centered on a real glyph.
                double cx = hl.X + hl.Width / 2, cy = hl.Y + hl.Height / 2;
                expected.Should().Contain(
                    e => cx >= e.X - pad && cx <= e.Right + pad && cy >= e.Y - pad && cy <= e.Bottom + pad,
                    "every continuous-view highlight rect must sit over one of the page's glyphs");
            }
        });

        // The bound data renders as real, POSITIONED Rectangles — this catches a
        // silent ReflectionBinding failure that would collapse every highlight to
        // (0,0) while the SelectionRects data still looked correct.
        await Dispatcher.UIThread.InvokeAsync(() => window.UpdateLayout());
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var target = items.ItemsSource!.Cast<PdfPageSlot>().Single(s => s.PageNumber == 1);
            var container = items.GetRealizedContainers()
                .FirstOrDefault(c => (c.DataContext as PdfPageSlot)?.PageNumber == 1);
            container.Should().NotBeNull("page 1 is at the top of the reading view and must be realized");

            var drawn = container!.GetVisualDescendants().OfType<Rectangle>().ToList();
            drawn.Count.Should().Be(target.SelectionRects.Count,
                "every bound highlight becomes a rendered Rectangle");

            // Each rendered highlight is actually POSITIONED (the Canvas.Left/Top
            // setters ran) at its bound page-local X — translating the
            // Rectangle into the page Border (page-local space) lands near a bound
            // X, not collapsed to 0. (~2px slack for the Border thickness.)
            var pageBorder = container!.GetVisualDescendants().OfType<Border>().First();
            var xs = drawn
                .Select(r => r.TranslatePoint(new Point(0, 0), pageBorder))
                .Where(p => p.HasValue).Select(p => p!.Value.X).ToList();
            xs.Should().HaveCount(drawn.Count, "every highlight resolves into the page border");
            xs.Should().Contain(v => v > 1,
                "highlight Rectangles are offset horizontally, not collapsed to x=0");
            xs.Should().OnlyContain(
                v => target.SelectionRects.Any(r => Math.Abs(r.X - v) < 2.5),
                "each rendered highlight's position matches a bound highlight X");

            // #906 note: these setters were {ReflectionBinding X/Y} and are now
            // compiled bindings scoped with x:DataType on the Style. A compiled
            // binding resolved against the WRONG type fails silently at 0 — so
            // the "not collapsed to x=0" assertion above is what proves the
            // re-scoping worked, and a clean build proves nothing.
        });

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            control.ClearContinuousSelectionHighlight();
            items.ItemsSource!.Cast<PdfPageSlot>()
                .Should().OnlyContain(s => s.SelectionRects.Count == 0,
                    "ClearContinuousSelectionHighlight empties every page's highlight");

            window.Close();
            doc.Dispose();
        });
    }

    [FixedAvaloniaFact]
    public async Task ContinuousViewSelection_SpansPages_HighlightsBothAndCopiesCombinedText()
    {
        // #832: a two-page doc; dragging from a glyph on page 1 to a glyph on
        // page 2 must highlight BOTH pages and copy the combined text — no longer
        // clamped to the anchor page.
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"excise_sel_{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 2);
        var bytes = System.IO.File.ReadAllBytes(path);
        System.IO.File.Delete(path);

        PdfCoreDocument doc = null!;
        PdfViewerControl control = null!;
        Window window = null!;
        string? copiedText = null;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            doc = PdfCoreDocument.Open(bytes);
            control = new PdfViewerControl { Document = doc };
            control.ViewMode = PdfViewMode.Continuous;
            control.TextSelected += (_, e) => copiedText = e.Text;
            window = new Window { Content = control, Width = 900, Height = 1100 };
            window.Show();
        });

        ItemsControl items = null!;
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            bool ready = false;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                window.UpdateLayout();
                items = control.ContinuousPart.ContinuousItems!;
                ready = items.ItemsSource?.Cast<PdfPageSlot>().Count() == 2 && items.Bounds.Width > 1
                        && doc.GetPage(2).Letters.Count > 0;
            });
            if (ready) break;
            await Task.Delay(100);
        }

        var p1Letters = doc.GetPage(1).Letters;
        var p2Letters = doc.GetPage(2).Letters;
        p1Letters.Should().NotBeEmpty();
        p2Letters.Should().NotBeEmpty();

        double zoom = 0, itemsWidth = 0;
        PdfPageSlot slot1 = null!, slot2 = null!;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            zoom = control.ZoomLevel;
            itemsWidth = items.Bounds.Width;
            var slots = items.ItemsSource!.Cast<PdfPageSlot>().ToList();
            slot1 = slots[0];
            slot2 = slots[1];
        });

        double upp = PdfViewerControl.PointsToDip * zoom;

        // Items-space center of a glyph on a given page slot (rotation-0).
        Point ItemsCenter(PdfPageSlot s, Excise.Core.Document.PdfPage pg, Excise.Core.Graphics.Letter l)
        {
            var mb = pg.MediaBox.Normalize();
            var g = l.GlyphRectangle;
            double localX = ((g.Left + g.Right) / 2 - mb.Left) * upp;
            double localY = (mb.Top - (g.Top + g.Bottom) / 2) * upp;
            double xOffset = Math.Max(0, (itemsWidth - s.DisplayWidth) / 2);
            return new Point(xOffset + localX, s.TopDip + localY);
        }

        var page1 = doc.GetPage(1);
        var page2 = doc.GetPage(2);
        var startGlyph = p1Letters.OrderBy(l => l.GlyphRectangle.Left).First();   // start of page 1
        var endGlyph = p2Letters.OrderByDescending(l => l.GlyphRectangle.Right).First(); // end of page 2

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            control.InteractionMode = InteractionMode.TextSelection;
            control.ViewMode.Should().Be(PdfViewMode.Continuous,
                "entering text selection must NOT force single-page in the reading view (#815)");

            RaiseSelectionDrag(items, ItemsCenter(slot1, page1, startGlyph), ItemsCenter(slot2, page2, endGlyph));
        });

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            slot1.SelectionRects.Count.Should().BeGreaterThan(0,
                "the anchor page is highlighted from the anchor glyph onward");
            slot2.SelectionRects.Count.Should().BeGreaterThan(0,
                "#832: the focus page is highlighted too — selection is no longer clamped to the anchor page");

            copiedText.Should().NotBeNull("releasing the drag copies the selection");
            copiedText!.Should().Contain("Page 1", "the combined text includes the anchor page");
            copiedText.Should().Contain("Page 2", "the combined text spans into the focus page");
        });

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.Close();
            doc.Dispose();
        });
    }

    /// <summary>
    /// #840 — regression guard for the invisible-sliver highlight (#833). The
    /// existing continuous-drag test asserts the drawn highlight Rectangles' COUNT
    /// and X-POSITION but never their WIDTH, which is exactly how #833 shipped: on
    /// a font that reports ~0 glyph width the highlights rendered as zero-width
    /// slivers over visible text. This drives the full pipeline — degenerate-width
    /// extraction → <c>EffectiveHighlightRect</c> widening → per-slot SelectionRects
    /// → bound, laid-out <c>Rectangle</c> visuals — on a page whose font has an
    /// all-zero <c>/Widths</c> array, and asserts the RENDERED rectangles are at
    /// least half a glyph-advance wide, not slivers.
    /// </summary>
    [FixedAvaloniaFact]
    public async Task ContinuousViewDrag_DegenerateWidthFont_RendersHighlightsAtRealWidth_NotSlivers()
    {
        const double advance = 16, fontSize = 24;
        var bytes = DegenerateWidthPdf("HIGHZERO", x: 120, y: 560, fontSize: fontSize, advance: advance);

        PdfCoreDocument doc = null!;
        PdfViewerControl control = null!;
        Window window = null!;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            doc = PdfCoreDocument.Open(bytes);
            control = new PdfViewerControl { Document = doc, CurrentPage = 1 };
            control.ViewMode = PdfViewMode.Continuous;
            window = new Window { Content = control, Width = 900, Height = 1100 };
            window.Show();
        });

        ItemsControl items = null!;
        PdfPageSlot slot = null!;
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            bool ready = false;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                window.UpdateLayout();
                items = control.ContinuousPart.ContinuousItems!;
                slot = items.ItemsSource?.Cast<PdfPageSlot>().FirstOrDefault()!;
                ready = slot != null && items.Bounds.Width > 1 && slot.DisplayWidth > 1
                        && doc.GetPage(1).Letters.Count > 0;
            });
            if (ready) break;
            await Task.Delay(100);
        }

        var letters = doc.GetPage(1).Letters;
        letters.Should().NotBeEmpty();

        // Fixture sanity: the font really reports degenerate glyph widths — this is
        // the state EffectiveHighlightRect exists to rescue. If excise ever grows an
        // AFM-fallback that fills these in, this fails loudly and the test is
        // measuring the wrong thing.
        letters.Should().Contain(l => l.GlyphRectangle.Width < 0.2 * l.FontSize,
            "the all-zero /Widths font must extract as ~0-width glyphs, or this test does not exercise the sliver path");

        double zoom = 0, itemsWidth = 0, topDip = 0, dispW = 0;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            zoom = control.ZoomLevel;
            itemsWidth = items.Bounds.Width;
            topDip = slot.TopDip;
            dispW = slot.DisplayWidth;
        });

        var page = doc.GetPage(1);
        var mb = page.MediaBox.Normalize();
        double upp = PdfViewerControl.PointsToDip * zoom;
        double xOffset = Math.Max(0, (itemsWidth - dispW) / 2);

        Point ItemsCenter(Excise.Core.Graphics.Letter l)
        {
            var g = l.GlyphRectangle;
            double localX = ((g.Left + g.Right) / 2 - mb.Left) * upp;
            double localY = (mb.Top - (g.Top + g.Bottom) / 2) * upp;
            return new Point(xOffset + localX, topDip + localY);
        }

        var leftmost = letters.OrderBy(l => l.GlyphRectangle.Left).First();
        var rightmost = letters.OrderByDescending(l => l.GlyphRectangle.Right).First();

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            control.InteractionMode = InteractionMode.TextSelection;
            RaiseSelectionDrag(items, ItemsCenter(leftmost), ItemsCenter(rightmost));
        });

        await Dispatcher.UIThread.InvokeAsync(() => window.UpdateLayout());
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var target = items.ItemsSource!.Cast<PdfPageSlot>().Single(s => s.PageNumber == 1);
            target.SelectionRects.Count.Should().BeGreaterThanOrEqualTo(2,
                "the drag across the degenerate-width line must highlight several glyphs");

            // Model: every highlight rect was widened off the sliver.
            double minModelWidth = 0.5 * advance * upp;
            target.SelectionRects.Should().OnlyContain(r => r.Width >= minModelWidth,
                "EffectiveHighlightRect must widen ~0-width glyphs to ~their advance, not leave slivers");

            // Rendered: the widened width survives binding + layout into the drawn
            // Rectangle visuals (the assertion #833's test was missing).
            var container = items.GetRealizedContainers()
                .FirstOrDefault(c => (c.DataContext as PdfPageSlot)?.PageNumber == 1);
            container.Should().NotBeNull();
            var drawn = container!.GetVisualDescendants().OfType<Rectangle>().ToList();
            drawn.Count.Should().Be(target.SelectionRects.Count, "every bound highlight becomes a Rectangle");
            drawn.Should().OnlyContain(r => r.Bounds.Width >= minModelWidth,
                "rendered highlight Rectangles must be at least half a glyph-advance wide — a sliver here is the #833 leak");
        });

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.Close();
            doc.Dispose();
        });
    }

    /// <summary>
    /// A single-page PDF whose font declares an all-zero <c>/Widths</c> array, so
    /// excise extracts ~0-width glyphs (positions still correct — each glyph is
    /// placed with an explicit <c>Td</c> advance). This is the real-PDF form of
    /// <c>DegenerateGlyphWidthTests.WorryAs()</c>: the exact input
    /// <c>EffectiveHighlightRect</c> (#833) must widen so selection highlights are
    /// visible rather than sliver-thin.
    /// </summary>
    private static byte[] DegenerateWidthPdf(string text, double x, double y, double fontSize, double advance)
    {
        var widths = string.Join(" ", Enumerable.Repeat("0", 95)); // chars 32..126

        var sb = new System.Text.StringBuilder();
        sb.Append($"BT /F1 {fontSize:0} Tf {x:0} {y:0} Td ");
        foreach (var c in text)
            sb.Append($"({c}) Tj {advance:0} 0 Td ");
        sb.Append("ET");
        var content = sb.ToString();

        var outSb = new System.Text.StringBuilder();
        var offsets = new System.Collections.Generic.List<int>();
        void Obj(string s) { offsets.Add(outSb.Length); outSb.Append(s); }

        outSb.Append("%PDF-1.7\n");
        Obj("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Obj("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        Obj("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] " +
            "/Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>\nendobj\n");
        Obj($"4 0 obj\n<< /Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n");
        Obj("5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica " +
            $"/FirstChar 32 /LastChar 126 /Widths [{widths}] >>\nendobj\n");

        int xref = outSb.Length;
        outSb.Append("xref\n0 6\n0000000000 65535 f \n");
        foreach (var o in offsets) outSb.Append(o.ToString("D10")).Append(" 00000 n \n");
        outSb.Append("trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF");

        return System.Text.Encoding.ASCII.GetBytes(outSb.ToString());
    }

    /// <summary>
    /// Press → move → release reported relative to <paramref name="rootVisual"/>,
    /// so GetPosition(rootVisual) is an identity and the injected DIP points are
    /// exactly what the selection hit-test observes.
    /// </summary>
    private static void RaiseSelectionDrag(Control rootVisual, Point start, Point end)
    {
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);

        rootVisual.RaiseEvent(new PointerPressedEventArgs(
            rootVisual, pointer, rootVisual, start, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
            KeyModifiers.None));

        rootVisual.RaiseEvent(new PointerEventArgs(
            InputElement.PointerMovedEvent, rootVisual, pointer, rootVisual, end, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other),
            KeyModifiers.None));

        rootVisual.RaiseEvent(new PointerReleasedEventArgs(
            rootVisual, pointer, rootVisual, end, 0,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
            KeyModifiers.None, MouseButton.Left));
    }
}
