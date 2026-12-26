using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Avalonia.Controls;

/// <summary>Pointer mapping and hit surfaces for the viewer (#2814).</summary>
internal sealed class ViewerPointerMapping
{
    private readonly PdfViewerControl _viewer;
    internal ViewerPointerMapping(PdfViewerControl viewer, ViewerPointerInteraction pointer)
    {
        _viewer = viewer;
        _ = pointer;
    }



    // ── routing: each view is its own hit surface (#1842) ────────────────────

    /// <summary>The single-page view is its own surface (#1842 step 7).</summary>
    internal IPageHitSurface SinglePageSurface => _viewer.SinglePagePart;



    /// <summary>The continuous view is its own surface (#1842 step 6).</summary>
    internal IPageHitSurface ContinuousSurface => _viewer.ContinuousPart;



    /// <summary>The surface of the view on screen.</summary>
    internal IPageHitSurface ActiveHitSurface =>
        _viewer.ViewMode == PdfViewMode.Continuous ? ContinuousSurface : SinglePageSurface;



    /// <summary>
    /// Whether the event belongs to either view's own overlay. Both are asked, as
    /// the root handlers always did; only the visible view's overlays can raise one.
    /// </summary>
    internal bool IsOwnOverlayEvent(PointerEventArgs e) =>
        SinglePageSurface.IsOwnOverlayEvent(e) || ContinuousSurface.IsOwnOverlayEvent(e) || _viewer.IsLockBadgeEvent(e) ||
        _viewer.IsSelectionHandleEvent(e);



    /// <summary>
    /// Pointer position -> (page, PDF content point), for BOTH view modes.
    ///
    /// <para>This is the one place the coordinate math lives. Link hover
    /// (#625/#667) and annotation hover (#1074) both call it, so adding a
    /// second interactive overlay cannot introduce a second, subtly different
    /// mapping — which is the drift shape #992 spent a rewrite eliminating in
    /// the content-stream parsers. Everything below is the arithmetic that was
    /// already here, moved, not changed.</para>
    /// </summary>
    internal bool TryMapPointerToContent(
        PointerEventArgs e, out int pageNumber, out double pdfX, out double pdfY) =>
        TryMapPointerToContent(ActiveHitSurface, e, out pageNumber, out pdfX, out pdfY);



    /// <summary>
    /// The funnel for one view's surface (#1842): the surface says which page is under
    /// the pointer and where, tagged with its own DIP space and scale, and this performs
    /// the one conversion to content points.
    /// </summary>
    internal bool TryMapPointerToContent(
        IPageHitSurface surface, PointerEventArgs e, out int pageNumber, out double pdfX, out double pdfY)
    {
        pageNumber = 0; pdfX = 0; pdfY = 0;
        var doc = _viewer.Document;
        if (doc == null) return false;
        if (!surface.TryMapPointToPage(e, out pageNumber, out var pagePoint)) return false;

        var point = PdfCoordinateMapper.ToContentPoints(_viewer.ShownPage(doc, pageNumber), pagePoint);
        pdfX = point.X; pdfY = point.Y;
        return true;
    }



    /// <summary>
    /// Where a page-space rect currently lands in this control's own
    /// coordinate space (#1788) — for a host positioning its own overlay UI
    /// (the sticky-note popup, a text box being typed) over a page rect, in either view. Public because the
    /// coordinate conversion belongs to the ONE boundary crossing
    /// (<c>PdfCoordinateMapper</c>), per CLAUDE.md's "convert once at the
    /// boundary" rule — a host re-deriving this from render DPI and zoom
    /// itself is exactly the drift that rule exists to prevent. Null when
    /// there is no document or the page is out of range.
    /// </summary>
    public Rect? GetViewerPositionForPageRect(int pageNumber, PdfRectangle rect) =>
        ViewerPositionOf(pageNumber, rect, exact: false);



    /// <param name="exact">False gives a thin rect the smallest size a text box has, in single-page view.</param>
    internal Rect? ViewerPositionOf(int pageNumber, PdfRectangle rect, bool exact)
    {
        if (_viewer.Document == null || pageNumber < 1 || pageNumber > _viewer.Document.PageCount)
            return null;
        // #2455: in Continuous view the page sits in its scrolled slot, not where the
        // single-page part would draw it.
        if (_viewer.ViewMode == PdfViewMode.Continuous)
            return _viewer.ContinuousPart.PdfRectToViewerDips(rect, pageNumber);

        // The single-page part maps into its typewriter layer, which sits inside the zoom
        // transform: carry both corners out through it, or the rect is off by the zoom
        // (#2455; the note card was mis-sized at any zoom but 100 %).
        var layer = _viewer.SinglePagePart.TypewriterLayer;
        var local = exact
            ? _viewer.SinglePagePart.PdfRectToExactViewerDips(rect, pageNumber)
            : _viewer.SinglePagePart.PdfRectToViewerDips(rect, pageNumber);
        if (layer == null)
            return local;
        var topLeft = layer.TranslatePoint(local.TopLeft, _viewer);
        var bottomRight = layer.TranslatePoint(local.BottomRight, _viewer);
        return topLeft is { } a && bottomRight is { } b ? new Rect(a, b) : null;
    }



    /// <summary>
    /// The page under a point of this control, and where on it in PDF content points: the inverse of
    /// <see cref="GetViewerPositionForPageRect"/>, for a host that places something on the page itself
    /// (#2586). In single-page view a point beside the page maps to the page shown, beyond its edges.
    /// False when there is no page there.
    /// </summary>
    public bool TryGetPagePoint(Point point, out int pageNumber, out double pdfX, out double pdfY)
    {
        pdfX = 0;
        pdfY = 0;
        pageNumber = 0;
        if (_viewer.Document is not { } document || !ActiveHitSurface.TryMapPointToPage(point, out pageNumber, out var pagePoint))
            return false;
        var content = PdfCoordinateMapper.ToContentPoints(_viewer.ShownPage(document, pageNumber), pagePoint);
        pdfX = content.X;
        pdfY = content.Y;
        return true;
    }




    internal static Rect UnionRects(IReadOnlyList<Rect> rects)
    {
        var x1 = double.PositiveInfinity; var y1 = double.PositiveInfinity;
        var x2 = double.NegativeInfinity; var y2 = double.NegativeInfinity;
        foreach (var r in rects)
        {
            if (r.X < x1) x1 = r.X;
            if (r.Y < y1) y1 = r.Y;
            if (r.Right > x2) x2 = r.Right;
            if (r.Bottom > y2) y2 = r.Bottom;
        }
        return new Rect(x1, y1, x2 - x1, y2 - y1);
    }




    internal static Rect CreateRect(Point p1, Point p2)
    {
        var left = Math.Min(p1.X, p2.X);
        var top = Math.Min(p1.Y, p2.Y);
        var right = Math.Max(p1.X, p2.X);
        var bottom = Math.Max(p1.Y, p2.Y);

        return new Rect(left, top, right - left, bottom - top);
    }
}
