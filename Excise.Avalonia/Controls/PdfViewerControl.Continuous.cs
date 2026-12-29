using System;
using System.Collections.Generic;
using global::Avalonia;
using global::Avalonia.Controls;
using global::Avalonia.Media.Imaging;
using SkiaSharp;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The viewer's side of the continuous (reading) view mode (#371 part 2, #1842):
/// the tile and DPI constants and pure math the view and the tests share, the
/// view-mode switch, the public continuous API, and the wiring of
/// <see cref="ContinuousPageView"/>, which holds the pipeline; tests reach its
/// parts and seams through <c>ContinuousPart</c> itself (#1842 Phase B). The view is
/// read-only apart from form fields (#1807): entering an editing interaction
/// switches back to single-page (the <see cref="InteractionModeProperty"/>
/// class handler), so none of the security-critical redaction overlays run
/// there. Non-editing ambient affordances do: link click/hover hit-testing
/// maps pointer positions through the view's slot geometry (#667).
/// </summary>
public partial class PdfViewerControl
{
    /// <summary>The render-gate width a new viewer starts with: clamp(CPU - 1, 2, 6).</summary>
    internal static int DefaultContinuousRenderConcurrency => Math.Clamp(Environment.ProcessorCount - 1, 2, 6);
    // #615/#848: the cache bounds total resident BYTES, not a flat entry count.
    // Under the content-addressed grid (#848), tiles are now UNIFORM — every
    // interior cell is a full ContinuousTileQuantumDip square, edge cells smaller
    // — so the old 10x per-tile spread is gone. Since #1472/#1480 a tile holds one
    // render pixel per device pixel at every zoom up to the MaxContinuousDpi cap
    // (fewer above it), so a worst-case tile is a full quantum cell at device
    // resolution: at ContinuousTileQuantumDip=256 that is 256x256 px (~0.25MB) at
    // dpr 1 and 512x512 px (~1MB) at dpr 2, Bgra8888 4 bytes/px (see
    // SkiaInterop.ToAvaloniaBitmap). Measurement lives in
    // Excise.Avalonia.Tests/ContinuousCacheMemoryTests.cs, which drives the real
    // CellToRequest + EffectiveContinuousDpi + ContinuousTileByteSize code paths.
    //
    // Budget: ~200MB peak resident bytes. That holds ~200 worst-case tiles at dpr
    // 2, i.e. the visible grid of the current page plus a generous scroll-back
    // buffer, so scrolling away and back is a cache hit rather than a re-render —
    // the reuse the grid was designed to make free. The budget was set when tiles
    // were 1.56x (and zoomed out up to 25x) larger; it was deliberately left
    // alone by #1480, which changed pixel density, not retention policy (#1478).
    // If tile geometry changes (quantum, overscan, or the DPI model) re-run
    // ContinuousCacheMemoryTests and reconsider this number -- don't just restate it.
    internal const long ContinuousCacheByteBudget = 200L * 1024 * 1024;
    // #1466: page COMPOSITES are not in the tile budget above, and cannot be: a
    // composite is bound to an Image while its page is shown, so an LRU could not
    // evict it, and counting it there would only evict more tiles. They get their
    // own bound instead, which leaves tile retention exactly as it was.
    //
    // Only a realized page slot holds a composite (PdfPageSlot.Bitmap), at most
    // one: its visible band — the viewport plus ContinuousTileOverscanDip, snapped
    // to the tile grid and clipped to the page — at the render DPI. Every render
    // pass clears the composites of slots that are no longer realized, and
    // RecomposeSlotCore never publishes for one; container recycling cannot do it
    // (see OnContinuousContainerClearing), and before this a page jump kept every
    // composite it ever published. A replaced or cleared composite is released
    // once the binding has moved off it (PdfPageSlot.ReleaseAfterBindingMoves), so
    // the total is set by the current viewport, not by scroll or zoom history.
    //
    // Since #1472/#1480 it is set by the viewport ALONE. The render DPI tracks the
    // display (EffectiveContinuousDpi), so a composite holds at most one pixel per
    // device pixel of its band, and the bands of all realized pages together span
    // at most the viewport plus ContinuousTileOverscanDip plus one grid quantum on
    // each side. Page size and zoom no longer enter it. (Under the old 120 x dpr
    // floor the band grew as zoom shrank: the worst case was ~164 MiB at zoom 0.25,
    // and a D-size sheet needed ~760 MiB there, outside any bound.)
    //
    // Bound: 138 MiB = that device-pixel ceiling for a 2560x1440 DIP viewport at
    // dpr 2: (2560 + 2x512) x (1440 + 2x512) DIP at up to 2.021 px/DIP (dpr plus
    // integer-DPI rounding at zoom 0.25), 4 bytes/px. ContinuousCacheMemoryTests
    // derives it and sweeps pages up to D-size, viewports up to 2560x1440, dpr up
    // to 2 and zoom 0.25-5 against the per-viewport ceiling; measured worst 121.1 MB
    // (landscape Tabloid, 2x 2560x1440). OUTSIDE it: (1) a viewport larger
    // than 2560x1440 DIP or a dpr above 2; (2) a realized slot whose page has
    // scrolled out of viewport + overscan keeps its last composite until the page
    // stops being realized (RecomposeSlotCore keeps it rather than blanking a page
    // the panel still shows). If tile geometry, overscan or the DPI model changes,
    // re-run ContinuousCacheMemoryTests and re-derive this number.
    //
    // RecomposeSlotCore checks the bound after every composite it publishes and
    // traces a warning when the slots' composites exceed it, so a viewport
    // outside the envelope (or a regression inside it) is visible in a traced
    // live session rather than only in the memory tests.
    internal const long ContinuousCompositeByteBound = 138L * 1024 * 1024;
    internal const double PointsToDip = 96.0 / 72.0;
    /// <summary>The gap between pages, down and across (#2313); matches the DataTemplate Border bottom margin and the row Spacing.</summary>
    public const double PageGapDip = 12.0;
    internal const int ContinuousTileQuantumDip = 256;
    internal const int ContinuousTileOverscanDip = 256;

    // Sharp high-zoom (#371): render each continuous page at a DPI that scales
    // with zoom so it stays crisp instead of upscaling a fixed-DPI bitmap, capped
    // so deep zoom stays bounded. Realized pages render only the visible region
    // through RenderOptions.ClipRect rather than allocating a full-page bitmap.
    // 480 is 96 × 5, the largest zoom of the zoom commands: a page is drawn at the display's own
    // resolution at every one of them. Only what is in view is drawn, so 500 % holds what 100 % does.
    internal const int MaxContinuousDpi = 480;

    /// <summary>
    /// The continuous view's render DPI at zoom 1 on a 1× display (#1480): one
    /// render pixel per DIP. A slot lays a page point out at
    /// <see cref="PointsToDip"/> (96/72) DIP × zoom and an Avalonia DIP is 1/96
    /// inch, so <c>96 × zoom × dpr</c> DPI is exactly the display's device
    /// resolution. This is NOT <see cref="DefaultRenderDpi"/> (120): that is the
    /// single-page view's logical layout DPI, which the continuous view borrowed
    /// when it was created (#371) and which rendered 1.25× the display's linear
    /// resolution (1.56× the pixels) at every zoom.
    /// </summary>
    internal const int ContinuousBaseDpi = 96;

    /// <summary>
    /// Safety minimum for <see cref="EffectiveContinuousDpi"/>. Below the app's
    /// minimum zoom (0.25) it never binds on a real display; it only keeps a
    /// degenerate zoom from producing a zero-size raster. It is NOT a legibility
    /// floor: a floor above device resolution is what #1472 removed.
    /// </summary>
    internal const int MinContinuousDpi = 12;
    /// <summary>
    /// The render DPI chosen for a given zoom and display device-pixel-ratio
    /// (pure; unit-tested): <c>baseDpi × zoom × dpr</c>, so a continuous tile has
    /// one render pixel per device pixel at every zoom, capped at
    /// <c>maxDpi × dpr</c> (#683) so deep zoom stays bounded. The tile is laid out
    /// by its DIP dimensions, so render pixels change only sharpness, never
    /// geometry.
    /// <para>
    /// History, measured rather than restated (2026-09-13). #682 multiplied by the
    /// device-pixel-ratio to stop HiDPI text upscaling. #682's own reasoning
    /// ("a page point occupies ~2.67 device pixels" on a 2× display) describes
    /// 192 DPI, but the code rendered at 120 × dpr = 240. It also floored the DPI
    /// at 120 × dpr regardless of zoom, so zoomed-out pages rendered up to
    /// 1/zoom² more pixels than the screen shows (#1472: 25× at zoom 0.25).
    /// </para>
    /// <para>
    /// The extra 1.25× was not buying crispness. Against an independent oracle
    /// (mutool at the device resolution, IRS 1040 instructions p10 and p47),
    /// excise rendered 1:1 at 192 DPI matched mutool's edge energy (1.00×,
    /// mean abs error 1.59 / 1.82). The 240-DPI render downscaled to the same
    /// pixels was softer with bilinear resampling (0.90×, error 1.88 / 2.61) and
    /// over-sharpened with Lanczos (1.13× / 1.05×, error 2.00 / 2.40). At dpr 1
    /// (96 vs 120 DPI) bilinear was 0.78×. The composite Image sets no
    /// BitmapInterpolationMode, so it resamples with Avalonia's default; both
    /// resamplers sit on the far side of 1:1.
    /// </para>
    /// </summary>
    internal static int EffectiveContinuousDpi(int baseDpi, double zoom, int maxDpi, double renderScaling) =>
        ContinuousViewMath.EffectiveContinuousDpi(baseDpi, zoom, maxDpi, renderScaling);

    /// <summary>
    /// What a page is drawn at; <see cref="EffectiveContinuousDpi"/> is its short name in cache keys and traces.
    /// Drawing at the rounded number made a tile a part of a pixel larger or smaller than its place on the
    /// screen (#2751).
    /// </summary>
    internal static double ExactContinuousDpi(int baseDpi, double zoom, int maxDpi, double renderScaling) =>
        ContinuousViewMath.ExactContinuousDpi(baseDpi, zoom, maxDpi, renderScaling);

    /// <summary>
    /// The display's device-pixel-ratio (2.0 on a Retina/HiDPI screen, 1.0 on a
    /// standard one), or 1.0 before the control is attached to a visual root.
    /// </summary>
    private double EffectiveRenderScaling =>
        RenderScalingOverride ?? TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;

    /// <summary>
    /// Test hook: simulate a HiDPI display in the headless test host (which
    /// always reports RenderScaling 1.0). The #682/#683 device-resolution
    /// paths are a functional no-op at dpr=1, so without this override no
    /// automated test can exercise the code Retina users actually run.
    /// </summary>
    internal double? RenderScalingOverride { get; set; }

    private void OnViewModeChanged() => _viewModeSwitch.OnViewModeChanged();
    /// <summary>
    /// The pages whose image samples stay pinned (#1492): <paramref name="pages"/>
    /// plus every page with a band render in flight. An in-flight render's
    /// streams are not recorded until it lands, and the page they belong to
    /// must not lose its samples mid-render.
    /// </summary>
    internal static HashSet<int> ContinuousImageSampleKeepPages(
        IEnumerable<int> pages, IEnumerable<ContinuousTileKey> inFlight) =>
        ContinuousViewMath.ContinuousImageSampleKeepPages(pages, inFlight);
    /// <summary>
    /// #846: snapshot the reader's current intra-page position so the NEXT
    /// <c>RebuildContinuous</c> (triggered by a structural mutation
    /// reloading the document) restores it via the robust extent-settle anchor
    /// loop, instead of the default jump to the top of the current page. Called
    /// from the mutation path BEFORE the document swaps, while the current slots
    /// and offset are still valid. No-op outside the continuous view.
    /// </summary>
    /// <summary>
    /// Rebuild the continuous page layout because the document's STRUCTURE
    /// changed (pages added, removed, moved, rotated) while the document
    /// INSTANCE stayed the same (#917).
    ///
    /// Deliberately narrower than a RenderVersion bump. That path also calls
    /// <see cref="InvalidatePageCache"/>, which disposes the bitmap the
    /// single-page Image is still displaying and re-renders asynchronously —
    /// leaving a window where layout touches a disposed bitmap
    /// (ObjectDisposedException in Image.MeasureOverride, caught by the
    /// click-safety sweep). Page CONTENT has not changed here, only the page
    /// order, so the rendered tiles stay valid.
    /// </summary>
    /// <summary>
    /// Re-lay-out the continuous view after a STRUCTURAL mutation — a page
    /// added, inserted, moved, removed or rotated (#917).
    /// </summary>
    /// <remarks>
    /// ⚠️ #1651: this must drop the tile cache, and for a whole release it did
    /// not. Tiles are keyed by <see cref="ContinuousTileKey"/>, whose first
    /// field is the page NUMBER, so a mutation that changes which page has a
    /// given number makes every tile for those numbers stale. The note left
    /// here said "page CONTENT did not change — only the page order", which is
    /// true of the pages and false of the keys: scrolling back to a number
    /// re-composed the pre-mutation pixels and the reader's edit looked lost.
    /// Measured before the fix — 5.5 MB of tiles survived moving page 4 to the
    /// front of a four-page document.
    ///
    /// Invalidating is what the document-change and render-version paths
    /// already do, and it carries the deferred-dispose handling (#1466/#1467)
    /// that keeps the bitmap currently on screen alive until its binding has
    /// moved.
    /// </remarks>
    public void RefreshContinuousLayout() => ContinuousPart.RefreshContinuousLayout();

    /// <summary>
    /// #1876: <paramref name="reloaded"/> is about to become the Document and is
    /// the document on screen, reopened from the bytes a save just wrote. Keep the
    /// continuous view's pages on screen until it has rendered them.
    /// </summary>
    public void KeepPagesOnScreenUntilRendered(Excise.Core.Document.PdfDocument reloaded) =>
        ContinuousPart.KeepPagesOnScreenUntilRendered(reloaded);

    /// <summary>
    /// #846: snapshot the reader's current intra-page position so the next
    /// continuous rebuild (triggered by a structural mutation reloading the
    /// document) restores it. No-op outside the continuous view.
    /// </summary>
    public void PreserveContinuousReadingPositionOnNextRebuild() =>
        ContinuousPart.PreserveContinuousReadingPositionOnNextRebuild();

    /// <summary>
    /// The page a command that says "current page" must act on (#1650): in
    /// continuous mode the page with the greatest visible area in the viewport,
    /// otherwise the displayed page. Separate from <see cref="CurrentPage"/>, the
    /// scroll anchor.
    /// </summary>
    public int MostVisiblePage => ContinuousPart.MostVisiblePage;

    /// <summary>Clear every page's continuous selection highlight.</summary>
    public void ClearContinuousSelectionHighlight() => ContinuousPart.ClearContinuousSelectionHighlight();

    // ── the continuous view (#1842 step 6) ──────────────────────────────────

    /// <summary>
    /// Wire the continuous view to this viewer: it reads the viewer's state and
    /// reports the scroll-derived anchor page, its viewport, finished selections and
    /// cache invalidations back here. Called once, from <see cref="WireTemplateParts"/>.
    /// </summary>
    private void WireContinuousView() => _viewModeSwitch.WireContinuousView();

    /// <summary>
    /// The reader's page for a scroll offset, which the status bar's page box shows and a
    /// "current page" command acts on, so the two always agree (#2438): the page with the
    /// largest share of ITSELF on screen, ties going to the upper page. A page wholly in view
    /// beats a page partly in view, so a short page reached with Next Page stays the reader's
    /// page while the next one shows below it, and at a small zoom with several whole pages in
    /// view the first of them is the reader's page (pdf.js decides the same way).
    /// </summary>
    /// <remarks>
    /// This used to be the page owning the viewport's top edge, so a sliver of the previous page
    /// at the top made the page box name that page while the reader looked at the next one, and
    /// the page commands, which used the most visible page, acted on a different page from the one
    /// the box named. At the end of a document a short last page wholly in view wins over the
    /// page above it, which only part shows, as in Preview and Acrobat (#2331).
    /// </remarks>
    internal static int FindReadingContinuousPage(IReadOnlyList<PdfPageSlot> slots, double offsetY, double viewportHeight) =>
        ContinuousViewMath.FindReadingContinuousPage(slots, offsetY, viewportHeight);

    internal static int FindTopVisibleContinuousPage(IReadOnlyList<PdfPageSlot> slots, double offsetY) =>
        ContinuousViewMath.FindTopVisibleContinuousPage(slots, offsetY);

    /// <summary>
    /// Map a point in ContinuousItems coordinates (post-zoom dips, scroll
    /// already accounted for because the ItemsControl scrolls as content) to
    /// the page slot under it and the point's page-local dips (#667). Pure —
    /// unit-tested in Excise.Avalonia.Tests without a window. Uses the same
    /// TopDip/DisplayWidth/DisplayHeight layout math the tile renderer uses:
    /// each slot's Border sits at TopDip and is horizontally centered within
    /// the items width. Points in the inter-page gap or in the letterbox
    /// margins beside a centered page map to nothing.
    /// </summary>
    internal static bool TryMapContinuousPointToPage(
        IReadOnlyList<PdfPageSlot> slots,
        double itemsWidthDip,
        Point itemsPointDip,
        out int pageNumber,
        out Point pagePointDip) =>
        ContinuousViewMath.TryMapContinuousPointToPage(slots, itemsWidthDip, itemsPointDip, out pageNumber, out pagePointDip);
    /// <summary>
    /// Lay out a set of grid cells (given each cell's pixel size) into one mosaic:
    /// columns are placed left-to-right by ascending Col, rows top-to-bottom by
    /// ascending Row, each at the cumulative sum of prior column widths / row
    /// heights. Pure — no rendering — so the "cells tile with no gap and no
    /// overlap" invariant is unit-tested (ContinuousTileGridTests). All cells in a
    /// column share a width and in a row share a height (same cell dip size at the
    /// same dpi), so the result is a clean rectangular tiling.
    /// </summary>
    internal static (int TotalW, int TotalH, Dictionary<(int Col, int Row), (int X, int Y)> Offsets)
        ComputeMosaic(IEnumerable<(int Col, int Row, int PxW, int PxH)> cells) =>
        ContinuousViewMath.ComputeMosaic(cells);
    // Copy the top-left copyW x copyH pixels of one cell into the composite buffer
    // at an integer pixel offset (copyW/copyH = the cell's CONTENT size, dropping
    // the empty ceil-overhang edge). Bgra8888, 4 bytes/px, row by row.
    // Bounds-clamped defensively though the mosaic offsets are exact by construction.
    internal static unsafe void BlitCell(global::Avalonia.Platform.ILockedFramebuffer dst,
        WriteableBitmap src, int xPx, int yPx, int copyW, int copyH) =>
        ContinuousViewMath.BlitCell(dst, src, xPx, yPx, copyW, copyH);
    /// <summary>
    /// Resident byte cost of one cached tile: Bgra8888 is always 4 bytes/pixel —
    /// see <see cref="Imaging.SkiaInterop.ToAvaloniaBitmap"/>, which forces that
    /// format for anything Skia hands back. Pure and internal so it can be
    /// exercised directly from tests (#615) without needing a real
    /// <see cref="WriteableBitmap"/>, which requires a platform render backend.
    /// </summary>
    internal static long ContinuousTileByteSize(int pixelWidth, int pixelHeight) =>
        ContinuousViewMath.ContinuousTileByteSize(pixelWidth, pixelHeight);

    /// <summary>
    /// A cell's extent in pixels: from its first edge on the page to its last, each rounded down. Every render
    /// cuts and lays out a cell by these, wherever that render starts, so cells of two renders meet without a
    /// strip of the page missing between them. Rounding the length instead loses up to a pixel a cell, which
    /// adds up down the page.
    /// </summary>
    internal static int ContinuousCellPixelExtent(double startDip, double lengthDip, double pxPerDip) =>
        ContinuousViewMath.ContinuousCellPixelExtent(startDip, lengthDip, pxPerDip);

    /// <summary>
    /// The page's pixel a place on it falls in, counted from the page's own corner. A render starts at one, so
    /// that its first and last rows are not partly paper.
    /// </summary>
    internal static int PagePixelAt(double dip, double pxPerDip) =>
        ContinuousViewMath.PagePixelAt(dip, pxPerDip);

    /// <summary>
    /// Resident bytes of the composite RecomposeSlotCore builds for
    /// <paramref name="cells"/> (#1466): the <see cref="ComputeMosaic"/> of their
    /// content extents, 4 bytes/pixel. RecomposeSlotCore additionally caps each
    /// extent at its cached bitmap's size, so this is an upper bound on what it
    /// allocates. Pure, for ContinuousCacheMemoryTests.
    /// </summary>
    internal static long ContinuousCompositeByteSize(IEnumerable<GridCell> cells, double pxPerDip) =>
        ContinuousViewMath.ContinuousCompositeByteSize(cells, pxPerDip);
    // Stable, content-addressed grid-cell key (#848). Two cells collide iff they
    // show the same content at the same pixel density: same page, same render DPI,
    // same page DIP dimensions (which encode zoom — see CellKey), same grid cell.
    internal readonly record struct ContinuousTileKey(
        int Page, int Dpi, int PageWidthDip, int PageHeightDip, int Col, int Row);

    internal readonly record struct ContinuousTileRequest(
        SKRect ClipRect,
        int XDip,
        int YDip,
        int WidthDip,
        int HeightDip);
}
