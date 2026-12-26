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
    private readonly ViewerPointerInteraction _pointer;
    internal ViewerPathDrawing(PdfViewerControl viewer, ViewerPointerInteraction pointer)
    {
        _viewer = viewer;
        _pointer = pointer;
    }


    internal readonly System.Collections.Generic.List<Point> _freehandDips = new();

    internal Polyline? _tempFreehandPath;



    /// <summary>
    /// Minimum pointer travel, in DIPs, before a sample is kept. Without this
    /// a slow drag emits a sample per compositor frame and an `/InkList` runs
    /// to thousands of near-identical points — a real file-size and
    /// render-cost problem, not a tidiness one.
    /// </summary>
    internal const double FreehandMinSampleDistance = 2.0;



    /// <summary>A line's first click is down and its second has not come yet.</summary>
    internal bool SegmentAwaitsEnd => _segmentAwaitsEnd;

    internal bool _segmentAwaitsEnd;



    /// <summary>The page a path drawn by clicks was begun on: the user can turn the page before finishing it.</summary>
    internal int _pathPage;



    /// <summary>How far apart, in DIPs on the screen, two clicks still count as one spot.</summary>
    internal const double SameSpotDistance = 5.0;



    internal bool IsSameSpot(Point a, Point b)
    {
        // Press points are before the zoom; the hand's precision is not.
        var scale = _viewer.ZoomLevel > 0 ? _viewer.ZoomLevel : 1;
        var (dx, dy) = ((a.X - b.X) * scale, (a.Y - b.Y) * scale);
        return (dx * dx) + (dy * dy) <= SameSpotDistance * SameSpotDistance;
    }



    internal void BeginFreehandStroke(Point start)
    {
        _freehandDips.Clear();
        _pathPage = _viewer.CurrentPage;
        _freehandDips.Add(start);
        DrawTemporaryFreehandPath();
    }



    internal void ExtendFreehandStroke(Point point)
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
            DrawTemporaryFreehandPath();
            return;
        }

        var last = _freehandDips[^1];
        var dx = point.X - last.X;
        var dy = point.Y - last.Y;
        if ((dx * dx) + (dy * dy) < FreehandMinSampleDistance * FreehandMinSampleDistance)
            return;

        _freehandDips.Add(point);
        DrawTemporaryFreehandPath();
    }



    internal void EndFreehandStroke()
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
            .ToContentPoints(page, _viewer.ViewerDipsRect(new Rect(dip.X, dip.Y, 0, 0), pageNumber))
            .ToPdfRectangle();
        return (r.Left, r.Bottom);
    }

    internal void DrawTemporaryFreehandPath()
    {
        if (_viewer.SinglePagePart.InteractionLayer == null) return;

        if (_tempFreehandPath == null)
        {
            _tempFreehandPath = new Polyline
            {
                Stroke = Brushes.Red,
                StrokeThickness = 2,
                StrokeJoin = PenLineJoin.Round,
                StrokeLineCap = PenLineCap.Round,
                IsHitTestVisible = false,
            };
            _viewer.SinglePagePart.InteractionLayer.Children.Add(_tempFreehandPath);
        }

        _tempFreehandPath.Points = new Points(_freehandDips);
        _tempFreehandPath.IsVisible = true;
    }


    internal readonly System.Collections.Generic.List<Point> _vertexDips = new();

    internal Polyline? _tempVertexPath;



    internal void AppendVertex(Point point)
    {
        if (_vertexDips.Count == 0) _pathPage = _viewer.CurrentPage;
        _vertexDips.Add(point);
        DrawTemporaryVertexPath(point);
    }



    /// <summary>Drop the most recent vertex (Backspace) — an undo for a misclick.</summary>
    internal void RemoveLastVertex()
    {
        if (_vertexDips.Count == 0) return;
        _vertexDips.RemoveAt(_vertexDips.Count - 1);
        if (_vertexDips.Count == 0) _pointer.ClearTemporaryDrawings();
        else DrawTemporaryVertexPath(_vertexDips[^1]);
    }



    /// <summary>Abandon the path in progress (Escape), planting nothing.</summary>
    internal void CancelPathInProgress()
    {
        _vertexDips.Clear();
        _freehandDips.Clear();
        _segmentAwaitsEnd = false;
        _viewer._isDragging = false;
        _pointer.ClearTemporaryDrawings();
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
    internal void FinishVertexPath()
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
    internal void DrawTemporaryVertexPath(Point cursor)
    {
        if (_viewer.SinglePagePart.InteractionLayer == null) return;

        if (_tempVertexPath == null)
        {
            _tempVertexPath = new Polyline
            {
                Stroke = Brushes.Red,
                StrokeThickness = 2,
                StrokeJoin = PenLineJoin.Round,
                StrokeLineCap = PenLineCap.Round,
                IsHitTestVisible = false,
            };
            _viewer.SinglePagePart.InteractionLayer.Children.Add(_tempVertexPath);
        }

        var points = new List<Point>(_vertexDips) { cursor };
        _tempVertexPath.Points = new Points(points);
        _tempVertexPath.IsVisible = true;
    }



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
