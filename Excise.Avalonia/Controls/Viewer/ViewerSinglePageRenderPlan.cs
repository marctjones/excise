using System;
using Avalonia;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Single-page render DPI and layout size (#682, #1487, #1489, #2814).
/// <see cref="PdfViewerControl"/> keeps the public static names tests already call.
/// </summary>
internal static class ViewerSinglePageRenderPlan
{
    internal static int EffectiveSinglePageRenderDpi(PdfPage page)
    {
        var widthPt = page.VisualWidth;
        var heightPt = page.VisualHeight;
        if (widthPt <= 0 || heightPt <= 0)
            return PdfViewerControl.DefaultRenderDpi;

        var defaultPixels = (widthPt * PdfViewerControl.DefaultRenderDpi / PdfPageRect.PdfPointsPerInch) *
                            (heightPt * PdfViewerControl.DefaultRenderDpi / PdfPageRect.PdfPointsPerInch);
        if (defaultPixels <= PdfViewerControl.MaxSinglePagePreviewPixels)
            return PdfViewerControl.DefaultRenderDpi;

        var dpi = (int)Math.Floor(Math.Sqrt(PdfViewerControl.MaxSinglePagePreviewPixels / (widthPt * heightPt)) *
                                  PdfPageRect.PdfPointsPerInch);
        return Math.Clamp(dpi, PdfViewerControl.MinSinglePageRenderDpi, PdfViewerControl.DefaultRenderDpi);
    }

    /// <summary>
    /// Device-resolution render plan for a single page (pure; unit-tested).
    /// <paramref name="scale"/> is the on-screen magnification the raster must
    /// resolve — the display device-pixel-ratio times the zoom level — so text
    /// stays crisp both on HiDPI displays (#682) and when zoomed in (#683). It
    /// returns the DPI to rasterize at and the equivalent
    /// BitmapDpi, <c>deviceDpi × 96 / logicalDpi</c>, so that
    /// <c>deviceDpi / (bitmapDpi / 96) == logicalDpi</c> holds exactly. The
    /// Image is NOT sized from the raster through it:
    /// <see cref="SinglePageLayoutSize"/> sizes it from the page geometry
    /// (#1489), which is what keeps the layout size, the ScaleTransform and
    /// every coordinate mapping unchanged; only pixel density changes. Until
    /// #1489 BitmapDpi was <c>96 × scale</c>, a rounding away from the integer
    /// device DPI, and it sized the Image. BitmapDpi is NOT stamped on the
    /// bitmap: Avalonia's Image mispaints non-96-stamped bitmaps as a magnified
    /// top-left pixel crop (#697; DpiStampedBitmapPaintProbeTests) — the bitmap
    /// stays 96-stamped and the Image's Width/Height carry the layout size
    /// instead.
    /// <para>
    /// The DPI is <c>96 × scale</c> — one raster pixel per device pixel —
    /// whatever the logical DPI (#1487). The ZoomHost displays every page at
    /// <c>pt × 96/72 × zoom</c> DIPs and an Avalonia DIP is 1/96 inch, so the
    /// display's device resolution is <c>96 × zoom × dpr</c>. Until #1487 this
    /// was <c>logicalDpi × scale</c>: the 120-dpi LAYOUT scale used as a render
    /// DPI, 1.25× the display's linear resolution and 1.56× its pixels. The
    /// continuous view made the same change in #1480, where a 1:1 render matched
    /// mutool's edge sharpness and the 1.25× render downscaled was softer. Only
    /// pixel density changed; the layout is still sized at the logical DPI.
    /// <c>scale</c> is still floored at 1, so zoomed out below 100% on a 1×
    /// display the page renders at 96 DPI; removing that floor as #1472 did for
    /// the continuous view is a separate change.
    /// </para>
    /// <para>
    /// <paramref name="maxScale"/> is a multiple of the logical DPI and caps the
    /// raster at the single-page memory budget: beyond it the ScaleTransform
    /// upscales (soft at extreme zoom) rather than allocating an unbounded
    /// bitmap. The cap applies to the DPI itself, not to the scale, because a
    /// huge page's logical DPI is already clamped to fit the budget at scale 1
    /// and must not be pushed back over it by the 96-DPI base. It is floored:
    /// rounding up past it can put the ceiled raster over MaxPixelCount, where
    /// the renderer throws instead of rendering.
    /// </para>
    /// </summary>
    internal static (int DeviceDpi, double BitmapDpi) SinglePageRenderPlan(int logicalDpi, double scale, double maxScale)
    {
        double s = Math.Max(1.0, scale <= 0 ? 1.0 : scale);
        int budgetDpi = (int)Math.Floor(logicalDpi * Math.Max(1.0, maxScale) + 1e-9);
        int deviceDpi = Math.Min((int)Math.Round(PdfViewerControl.SinglePageDeviceBaseDpi * s), budgetDpi);
        deviceDpi = Math.Max(PdfViewerControl.MinSinglePageRenderDpi, deviceDpi);
        double bitmapDpi = deviceDpi * 96.0 / logicalDpi;
        return (deviceDpi, bitmapDpi);
    }

    /// <summary>
    /// The single page's layout size in logical DIPs (pure; #1489): the page
    /// geometry at the logical DPI, which is the space the overlay, hit-testing
    /// and every redaction, typewriter and form rect map through. The
    /// placeholder and the published render both size the Image with this,
    /// never with the raster's pixel count.
    /// </summary>
    internal static Size SinglePageLayoutSize(double widthPt, double heightPt, int logicalDpi) =>
        new(widthPt * logicalDpi / PdfPageRect.PdfPointsPerInch,
            heightPt * logicalDpi / PdfPageRect.PdfPointsPerInch);

    /// <summary>
    /// The largest render scale that keeps a single page's raster within the
    /// device-pixel (memory) budget (pure; unit-tested). Always ≥ 1.
    /// </summary>
    internal static double MaxSinglePageRenderScale(double widthPt, double heightPt, int logicalDpi)
    {
        double logicalPixels = (widthPt * logicalDpi / PdfPageRect.PdfPointsPerInch) *
                               (heightPt * logicalDpi / PdfPageRect.PdfPointsPerInch);
        if (logicalPixels <= 0) return 1.0;
        return Math.Max(1.0, Math.Sqrt(PdfViewerControl.MaxSinglePagePreviewPixels / logicalPixels));
    }
}
