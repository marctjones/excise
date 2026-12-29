using System;
using Avalonia;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The size of a page in viewer DIPs, the space the tools and overlays work in at every zoom (#1489, #2814).
/// It is not what a page is drawn at. <see cref="PdfViewerControl"/> keeps the static names tests call.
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
    /// A page's size in viewer DIPs (pure; #1489).
    /// </summary>
    internal static Size SinglePageLayoutSize(double widthPt, double heightPt, int logicalDpi) =>
        new(widthPt * logicalDpi / PdfPageRect.PdfPointsPerInch,
            heightPt * logicalDpi / PdfPageRect.PdfPointsPerInch);
}
