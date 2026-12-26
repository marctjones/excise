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

public partial class PdfViewerControl
{


    /// <summary>
    /// A note's icon drawn over a form field belongs to the note (#2524): the field's input is a
    /// control above the page, so without this the press focused the field and the note never
    /// opened. Runs on the tunnel pass, before the input sees the press, and takes the press from
    /// it; the bubble handler then stages the note's click or drag as for any other note.
    /// </summary>
    private void OnNoteOverFormFieldPressedTunnel(object? sender, PointerPressedEventArgs e) => _pointer.OnNoteOverFormFieldPressedTunnel(sender, e);


    private void OnInteractionLayerPointerPressed(object? sender, PointerPressedEventArgs e) => _pointer.OnInteractionLayerPointerPressed(sender, e);


    /// <summary>
    /// Clear hover feedback when the pointer leaves the viewer. See the
    /// registration site for why this must be registered Direct.
    /// </summary>
    private void OnViewerPointerExited(object? sender, PointerEventArgs e) => _pointer.OnViewerPointerExited(sender, e);


    private void OnInteractionLayerPointerMoved(object? sender, PointerEventArgs e) => _pointer.OnInteractionLayerPointerMoved(sender, e);


    private void OnInteractionLayerPointerReleased(object? sender, PointerReleasedEventArgs e) => _pointer.OnInteractionLayerPointerReleased(sender, e);


    /// <summary>
    /// The funnel for one view's surface (#1842): the surface says which page is under
    /// the pointer and where, tagged with its own DIP space and scale, and this performs
    /// the one conversion to content points.
    /// </summary>
    internal bool TryMapPointerToContent(
        PointerEventArgs e, out int pageNumber, out double pdfX, out double pdfY) => _pointer.TryMapPointerToContent(e, out pageNumber, out pdfX, out pdfY);

    internal bool TryMapPointerToContent(
        IPageHitSurface surface, PointerEventArgs e, out int pageNumber, out double pdfX, out double pdfY) => _pointer.TryMapPointerToContent(surface, e, out pageNumber, out pdfX, out pdfY);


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
    public Rect? GetViewerPositionForPageRect(int pageNumber, PdfRectangle rect) => _pointer.GetViewerPositionForPageRect(pageNumber, rect);


    /// <summary>
    /// The page under a point of this control, and where on it in PDF content points: the inverse of
    /// <see cref="GetViewerPositionForPageRect"/>, for a host that places something on the page itself
    /// (#2586). In single-page view a point beside the page maps to the page shown, beyond its edges.
    /// False when there is no page there.
    /// </summary>
    public bool TryGetPagePoint(Point point, out int pageNumber, out double pdfX, out double pdfY) => _pointer.TryGetPagePoint(point, out pageNumber, out pdfX, out pdfY);


    /// <summary>
    /// One line: author, then the note. Truncated, because /Contents has no
    /// length limit and a status bar does.
    /// </summary>
    internal static string? DescribeAnnotation(PdfAnnotation annot) => ViewerPointerInteraction.DescribeAnnotation(annot);


    /// <summary>
    /// Whether <paramref name="point"/> is on one of a selection's glyph boxes, or in a word gap
    /// between two of them on a line.
    /// </summary>
    internal static bool IsOnHighlight(IEnumerable<Rect> glyphs, Point point) => ViewerPointerInteraction.IsOnHighlight(glyphs, point);


    /// <summary>Select nothing: both views' highlights go, and an empty <see cref="TextSelected"/> tells the host.</summary>
    public void ClearTextSelection() => _pointer.ClearTextSelection();


    /// <summary>
    /// Whether the pointer is on a line of text: inside a glyph, or between glyphs of one line
    /// (a word space), so a drag started between two words still selects (#2320). Never throws:
    /// it runs on every pointer move with no tool active. <paramref name="cachedLettersOnly"/>
    /// is for the hover cursor: it never extracts a page's letters on a pointer move, so a heavy
    /// page the pointer crosses cannot stall input; a press extracts them as the selection tool does.
    /// </summary>
    internal bool IsPointerOverText(PointerEventArgs e, bool cachedLettersOnly = false) => _pointer.IsPointerOverText(e, cachedLettersOnly);



    internal static Rect UnionRects(IReadOnlyList<Rect> rects) => ViewerPointerInteraction.UnionRects(rects);



    internal static Rect CreateRect(Point p1, Point p2) => ViewerPointerInteraction.CreateRect(p1, p2);


    /// <summary>
    /// One captured pointer sample, in PDF content coordinates.
    ///
    /// A point is a zero-size rectangle, so this runs through the SAME
    /// <see cref="PdfCoordinateMapper"/> path the redaction and form-authoring
    /// drags use rather than repeating the DIP→content arithmetic. That
    /// matters most for `/Rotate 90` pages, where a second implementation is
    /// exactly where the two would drift apart. `ToContentPoints` normalizes,
    /// and a zero-size rect normalizes to itself, so Left/Bottom IS the point.
    /// </summary>
    internal (double X, double Y) ToContentPoint(PdfPage page, Point dip, int pageNumber) => _pointer.ToContentPoint(page, dip, pageNumber);


    /// <summary>Abandon the path in progress (Escape), planting nothing.</summary>
    internal void CancelPathInProgress() => _pointer.CancelPathInProgress();


    /// <summary>
    /// Keep what has been clicked so far of a polygon or polyline: raises
    /// <see cref="AnnotationPathDrawn"/> as a double-click would. For a host about to change the
    /// tool or save. With fewer than <paramref name="minimumPoints"/> there is no shape yet, and
    /// the points are dropped.
    /// </summary>
    public void FinishPathInProgress(int minimumPoints = 2) => _pointer.FinishPathInProgress(minimumPoints);


    /// <summary>
    /// Keyboard terminators for the vertex gesture, and for a line waiting for its
    /// second click. Returns true when the key was consumed.
    /// </summary>
    internal bool HandlePathInProgressKey(Key key) => _pointer.HandlePathInProgressKey(key);

}
