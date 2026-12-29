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

/// <summary>Freehand, segment and vertex path capture (#934).</summary>
internal sealed class ViewerPathDrawing
{
    private readonly PdfViewerControl _viewer;
    private readonly ViewerModeDrawing _drawing;
    internal ViewerPathDrawing(PdfViewerControl viewer, ViewerModeDrawing drawing)
    {
        _viewer = viewer;
        _drawing = drawing;
    }


    private readonly List<Point> _freehandDips = new();



    /// <summary>
    /// Minimum pointer travel, in DIPs, before a sample is kept. Without this
    /// a slow drag emits a sample per compositor frame and an `/InkList` runs
    /// to thousands of near-identical points — a real file-size and
    /// render-cost problem, not a tidiness one.
    /// </summary>
    internal const double FreehandMinSampleDistance = 2.0;



    /// <summary>A line's first click is down and its second has not come yet.</summary>
    internal bool SegmentAwaitsEnd => _segmentAwaitsEnd;

    private bool _segmentAwaitsEnd;



    /// <summary>The page a path drawn by clicks was begun on: the user can turn the page before finishing it.</summary>
    private int _pathPage;



    /// <summary>A path is waiting for its next click, on this page; 0 when none is.</summary>
    internal int PageAwaitingClick => _segmentAwaitsEnd || _vertexDips.Count > 0 ? _pathPage : 0;



    /// <summary>How far apart, in DIPs on the screen, two clicks still count as one spot.</summary>
    internal const double SameSpotDistance = 5.0;



    /// <summary>A drag of the draw tool begins, or the second click of a line drawn by two clicks.</summary>
    internal void Press(Point point, int page)
    {
        // The second click of a line drawn by two clicks ends it on release.
        if (_segmentAwaitsEnd) ExtendFreehandStroke(point);
        else BeginFreehandStroke(point, page);
    }



    /// <summary>The pointer moved during a drag of the draw tool.</summary>
    internal void Drag(Point point) => ExtendFreehandStroke(point);



    /// <summary>The drag of the draw tool ended here: the stroke is done, or a click began a line.</summary>
    internal void Release(Point endPoint)
    {
        ExtendFreehandStroke(endPoint);
        if (_viewer.PathCaptureKind == PathCaptureKind.Segment && _freehandDips.Count > 0 &&
            IsSameSpot(_freehandDips[0], endPoint))
        {
            if (_segmentAwaitsEnd) CancelPathInProgress();
            else _segmentAwaitsEnd = true;
        }
        else
        {
            EndFreehandStroke();
        }
    }



    /// <summary>One click of a polygon or polyline.</summary>
    internal void PressVertex(Point point, int page, int clickCount)
    {
        if (clickCount >= 2 || (_vertexDips.Count >= 2 && IsSameSpot(point, _vertexDips[^1])))
            FinishVertexPath();
        else if (_vertexDips.Count >= 3 && IsSameSpot(point, _vertexDips[0]))
        {
            AppendVertex(_vertexDips[0], page);
            FinishVertexPath();
        }
        else
            AppendVertex(point, page);
    }



    /// <summary>
    /// Draw the rubber band from the last planted vertex, or from a line's first click, to the pointer.
    /// False when no path is waiting for its next click. This is the only preview that runs OUTSIDE a
    /// drag, because these gestures are the only ones where the pointer is up between their own samples.
    /// </summary>
    /// <param name="dragging">A drag is running, which draws a line's second point itself.</param>
    internal bool MoveBetweenClicks(PointerEventArgs e, bool dragging)
    {
        if (_viewer.InteractionMode == InteractionMode.PathAnnotation &&
            _viewer.PathCaptureKind == PathCaptureKind.Vertices &&
            _vertexDips.Count > 0)
        {
            DrawTemporaryVertexPath(PointOn(e));
            return true;
        }

        if (_segmentAwaitsEnd && !dragging)
        {
            ExtendFreehandStroke(PointOn(e));
            return true;
        }
        return false;
    }



    private Point PointOn(PointerEventArgs e) => _viewer.Pointer.Mapping.ActiveHitSurface.ToolPointOn(e, _pathPage);



    private bool IsSameSpot(Point a, Point b)
    {
        // Press points are before the zoom; the hand's precision is not.
        var scale = _viewer.ZoomLevel > 0 ? _viewer.ZoomLevel : 1;
        var (dx, dy) = ((a.X - b.X) * scale, (a.Y - b.Y) * scale);
        return (dx * dx) + (dy * dy) <= SameSpotDistance * SameSpotDistance;
    }



    private void BeginFreehandStroke(Point start, int page)
    {
        _freehandDips.Clear();
        _pathPage = page;
        _freehandDips.Add(start);
        _drawing.DrawFreehandPath(_pathPage, _freehandDips);
    }



    private void ExtendFreehandStroke(Point point)
    {
        if (_freehandDips.Count == 0)
        {
            _freehandDips.Add(point);
            return;
        }

        // A segment is defined by where the drag STARTED and where it ENDED;
        // the wander in between is not part of it. Keeping only two points is
        // the whole of the difference between this gesture and freehand.
        if (_viewer.PathCaptureKind == PathCaptureKind.Segment)
        {
            if (_freehandDips.Count == 1) _freehandDips.Add(point);
            else _freehandDips[1] = point;
            _drawing.DrawFreehandPath(_pathPage, _freehandDips);
            return;
        }

        var last = _freehandDips[^1];
        var dx = point.X - last.X;
        var dy = point.Y - last.Y;
        if ((dx * dx) + (dy * dy) < FreehandMinSampleDistance * FreehandMinSampleDistance)
            return;

        _freehandDips.Add(point);
        _drawing.DrawFreehandPath(_pathPage, _freehandDips);
    }



    private void EndFreehandStroke()
    {
        var dips = _freehandDips.ToList();
        CancelPathInProgress();

        // A click is not a stroke. Core rejects a stroke of fewer than two
        // points outright, so filtering here is what keeps a stray click from
        // surfacing as an exception dialog.
        if (dips.Count < 2 || _viewer.Document == null)
            return;

        var pageNumber = _pathPage;
        if (pageNumber < 1 || pageNumber > _viewer.Document.PageCount)
            return;

        var page = _viewer.ShownPage(_viewer.Document, pageNumber);
        var stroke = dips.Select(d => ToContentPoint(page, d, pageNumber)).ToList();

        _viewer.RaiseAnnotationPathDrawn( new AnnotationPathDrawnEventArgs(
            new List<IReadOnlyList<(double X, double Y)>> { stroke }, pageNumber));
    }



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
    internal (double X, double Y) ToContentPoint(PdfPage page, Point dip, int pageNumber)
    {
        var r = PdfCoordinateMapper
            .ToContentPoints(page, _viewer.ToolRect(new Rect(dip.X, dip.Y, 0, 0), pageNumber))
            .ToPdfRectangle();
        return (r.Left, r.Bottom);
    }

    private readonly List<Point> _vertexDips = new();



    private void AppendVertex(Point point, int page)
    {
        if (_vertexDips.Count == 0) _pathPage = page;
        _vertexDips.Add(point);
        DrawTemporaryVertexPath(point);
    }



    /// <summary>Drop the most recent vertex (Backspace) — an undo for a misclick.</summary>
    private void RemoveLastVertex()
    {
        if (_vertexDips.Count == 0) return;
        _vertexDips.RemoveAt(_vertexDips.Count - 1);
        if (_vertexDips.Count == 0) _drawing.ClearTemporaryDrawings();
        else DrawTemporaryVertexPath(_vertexDips[^1]);
    }



    /// <summary>
    /// Abandon the path in progress, planting nothing. A drag that is drawing it is the caller's to
    /// stop: <see cref="ViewerToolDrag.Cancel"/>.
    /// </summary>
    internal void CancelPathInProgress()
    {
        _vertexDips.Clear();
        _freehandDips.Clear();
        _segmentAwaitsEnd = false;
        _drawing.ClearTemporaryDrawings();
    }



    /// <summary>
    /// Keep what has been clicked so far of a polygon or polyline: raises
    /// <see cref="AnnotationPathDrawn"/> as a double-click would. For a host about to change the
    /// tool or save. With fewer than <paramref name="minimumPoints"/> there is no shape yet, and
    /// the points are dropped.
    /// </summary>
    public void FinishPathInProgress(int minimumPoints = 2)
    {
        if (_vertexDips.Count == 0)
            return;
        if (_vertexDips.Count < minimumPoints) CancelPathInProgress();
        else FinishVertexPath();
    }



    /// <summary>
    /// End the path and emit it (double-click or Enter).
    ///
    /// A Polygon needs three vertices and a PolyLine two; below that there is
    /// no shape, so the path is dropped rather than sent to Core to be rejected
    /// as an exception the user sees.
    /// </summary>
    private void FinishVertexPath()
    {
        var dips = _vertexDips.ToList();
        CancelPathInProgress();

        if (dips.Count < 2 || _viewer.Document == null)
            return;

        var pageNumber = _pathPage;
        if (pageNumber < 1 || pageNumber > _viewer.Document.PageCount)
            return;

        var page = _viewer.ShownPage(_viewer.Document, pageNumber);
        var vertices = dips.Select(d => ToContentPoint(page, d, pageNumber)).ToList();

        _viewer.RaiseAnnotationPathDrawn( new AnnotationPathDrawnEventArgs(
            new List<IReadOnlyList<(double X, double Y)>> { vertices }, pageNumber));
    }



    /// <summary>
    /// The planted vertices plus a rubber band to <paramref name="cursor"/>, so
    /// the user can see the edge they are about to commit before clicking.
    /// </summary>
    private void DrawTemporaryVertexPath(Point cursor) => _drawing.DrawVertexPath(_pathPage, [.. _vertexDips, cursor]);



    /// <summary>
    /// Keyboard terminators for the vertex gesture, and for a line waiting for its
    /// second click. Returns true when the key was consumed.
    /// </summary>
    internal bool HandlePathInProgressKey(Key key)
    {
        if (_segmentAwaitsEnd && key is (Key.Escape or Key.Back))
        {
            CancelPathInProgress();
            return true;
        }

        if (_viewer.InteractionMode != InteractionMode.PathAnnotation ||
            _viewer.PathCaptureKind != PathCaptureKind.Vertices ||
            _vertexDips.Count == 0)
        {
            return false;
        }

        switch (key)
        {
            case Key.Enter:
                FinishVertexPath();
                return true;
            case Key.Escape:
                CancelPathInProgress();
                return true;
            case Key.Back:
                RemoveLastVertex();
                return true;
            default:
                return false;
        }
    }
}
