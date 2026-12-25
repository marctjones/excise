using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>An annotation and the page it is on.</summary>
/// <param name="PageNumber">1-based.</param>
public sealed record PageAnnotation(int PageNumber, PdfAnnotation Annotation);

/// <summary>Payload for <see cref="PdfViewerControl.AnnotationMoved"/>: how far it was dragged, in PDF points.</summary>
public class AnnotationMovedEventArgs : EventArgs
{
    public AnnotationMovedEventArgs(int pageNumber, PdfAnnotation annotation, double dx, double dy)
    {
        PageNumber = pageNumber;
        Annotation = annotation;
        Dx = dx;
        Dy = dy;
    }

    public int PageNumber { get; }
    public PdfAnnotation Annotation { get; }
    public double Dx { get; }
    public double Dy { get; }
}

/// <summary>
/// Picking up what was placed on a page (#2643, #2752): with no tool active, a press on a stamp, a text
/// box or a drawing selects it and a drag moves it. A note is selected too; its card is opened and
/// moved by its own events. The host makes the change, as it does for notes.
/// </summary>
public partial class PdfViewerControl
{
    public static readonly StyledProperty<bool> IsAnnotationSelectionEnabledProperty =
        AvaloniaProperty.Register<PdfViewerControl, bool>(nameof(IsAnnotationSelectionEnabled));

    /// <summary>Let the mouse select and move annotations. Off by default; the app turns it on.</summary>
    public bool IsAnnotationSelectionEnabled
    {
        get => GetValue(IsAnnotationSelectionEnabledProperty);
        set => SetValue(IsAnnotationSelectionEnabledProperty, value);
    }

    public static readonly StyledProperty<PageAnnotation?> SelectedAnnotationProperty =
        AvaloniaProperty.Register<PdfViewerControl, PageAnnotation?>(
            nameof(SelectedAnnotation), defaultBindingMode: BindingMode.TwoWay);

    /// <summary>The selected annotation, outlined on its page, or null.</summary>
    public PageAnnotation? SelectedAnnotation
    {
        get => GetValue(SelectedAnnotationProperty);
        set => SetValue(SelectedAnnotationProperty, value);
    }

    public static readonly StyledProperty<Point?> ContextMenuPagePointProperty =
        AvaloniaProperty.Register<PdfViewerControl, Point?>(nameof(ContextMenuPagePoint));

    /// <summary>
    /// Where on <see cref="ContextMenuPageNumber"/> the menu was opened, in PDF points from the page's
    /// lower left. Null when no menu is open.
    /// </summary>
    public Point? ContextMenuPagePoint
    {
        get => GetValue(ContextMenuPagePointProperty);
        set => SetValue(ContextMenuPagePointProperty, value);
    }

    public static readonly StyledProperty<ICommand?> AnnotationMovedCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(AnnotationMovedCommand));

    /// <summary>Runs when an annotation other than a note is dragged, with <see cref="AnnotationMovedEventArgs"/> as its parameter.</summary>
    public ICommand? AnnotationMovedCommand
    {
        get => GetValue(AnnotationMovedCommandProperty);
        set => SetValue(AnnotationMovedCommandProperty, value);
    }

    /// <summary>An annotation other than a note was dragged. A locked one too, so the host can say why it stays.</summary>
    public event EventHandler<AnnotationMovedEventArgs>? AnnotationMoved;

    /// <summary>A press on a movable annotation: where it was, and how far the pointer has come, in PDF points.</summary>
    private sealed record AnnotationDrag(PageAnnotation Target, Point Press, double PressX, double PressY)
    {
        public bool Started { get; init; }
        public Vector Moved { get; init; }
    }

    private AnnotationDrag? _annotationDrag;

    private Cursor? _moveCursor;
    private Cursor MoveCursor => _moveCursor ??= new Cursor(StandardCursorType.SizeAll);

    /// <summary>The outline's place in this control, or null when it is hidden. For tests.</summary>
    internal Rect? SelectionOutline => AnnotationOutline.IsVisible
        ? new Rect(Canvas.GetLeft(AnnotationOutline), Canvas.GetTop(AnnotationOutline), AnnotationOutline.Width, AnnotationOutline.Height)
        : null;

    // ── the gesture ─────────────────────────────────────────────────────────

    /// <summary>A left press with no tool: select what it is on, or nothing. True when a drag may follow.</summary>
    private bool BeginAnnotationDrag(PointerPressedEventArgs e)
    {
        _annotationDrag = null;
        if (!IsAnnotationSelectionEnabled || InteractionMode != InteractionMode.None ||
            !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return false;
        if (MovableAnnotationAt(e, out var pageNumber, out var x, out var y) is not { } annotation)
        {
            SelectedAnnotation = null;
            return false;
        }
        SelectAnnotation(pageNumber, annotation);
        _annotationDrag = new AnnotationDrag(SelectedAnnotation!, e.GetPosition(this), x, y);
        return true;
    }

    /// <summary>One thing is selected at a time, so Copy is never in doubt: the text goes.</summary>
    private void SelectAnnotation(int pageNumber, PdfAnnotation annotation)
    {
        if (!IsAnnotationSelectionEnabled)
            return;
        ClearTextSelection();
        SelectedAnnotation = new PageAnnotation(pageNumber, annotation);
    }

    /// <summary>A right-click selects what its menu acts on, but leaves selected text under it alone.</summary>
    private void SelectForContextMenu(PointerEventArgs e)
    {
        if (ContextMenuAnnotation is { } annotation && InteractionMode == InteractionMode.None &&
            PdfAnnotationTransfer.CanCopy(annotation) && !IsPointerOverSelection(e))
            SelectAnnotation(ContextMenuPageNumber, annotation);
    }

    /// <summary>True while an annotation is pressed or dragged, so nothing else takes the move.</summary>
    private bool ContinueAnnotationDrag(PointerEventArgs e)
    {
        if (_annotationDrag is not { } drag)
            return false;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            CancelAnnotationDrag(); // the release went elsewhere
            return false;
        }
        var way = e.GetPosition(this) - drag.Press;
        if (!drag.Started && Math.Abs(way.X) <= StickyNoteDragThreshold && Math.Abs(way.Y) <= StickyNoteDragThreshold)
            return true;
        Cursor = MoveCursor;
        // Off the page it stays where the pointer left it; a release there puts it back.
        _annotationDrag = drag with { Started = true, Moved = WayOnPage(drag, e) ?? drag.Moved };
        PlaceAnnotationOutline();
        return true;
    }

    private bool EndAnnotationDrag(PointerEventArgs e)
    {
        if (_annotationDrag is not { } drag)
            return false;
        CancelAnnotationDrag();
        if (drag.Started && WayOnPage(drag, e) is { } moved && moved != default)
            AnnotationMoved?.Invoke(this, new AnnotationMovedEventArgs(drag.Target.PageNumber, drag.Target.Annotation, moved.X, moved.Y));
        return true;
    }

    private void CancelAnnotationDrag()
    {
        _annotationDrag = null;
        PlaceAnnotationOutline();
    }

    /// <summary>
    /// How far the annotation goes with the pointer here: no further than the page's edge. Null when the
    /// pointer is on another page or none.
    /// </summary>
    private Vector? WayOnPage(AnnotationDrag drag, PointerEventArgs e)
    {
        if (Document is not { } document || !TryMapPointerToContent(e, out var pageNumber, out var x, out var y) ||
            pageNumber != drag.Target.PageNumber)
            return null;
        var rect = drag.Target.Annotation.Rect.Normalize();
        var box = document.GetPage(pageNumber).EffectiveCropBox.Normalize();
        return new Vector(
            Within(x - drag.PressX, box.Left - rect.Left, box.Right - rect.Right),
            Within(y - drag.PressY, box.Bottom - rect.Bottom, box.Top - rect.Top));

        // One that already reaches past an edge may stay there, or come back.
        static double Within(double way, double least, double most) =>
            Math.Clamp(way, Math.Min(least, 0), Math.Max(most, 0));
    }

    /// <summary>Escape puts a dragged annotation back, or else selects nothing.</summary>
    private bool HandleAnnotationEscape(Key key)
    {
        if (key != Key.Escape || SelectedAnnotation == null)
            return false;
        if (_annotationDrag != null)
            CancelAnnotationDrag();
        else
            SelectedAnnotation = null;
        return true;
    }

    // ── what a press is on ──────────────────────────────────────────────────

    private PdfAnnotation? MovableAnnotationAt(PointerEventArgs e, out int pageNumber, out double x, out double y)
    {
        if (!TryMapPointerToContent(e, out pageNumber, out x, out y))
            return null;
        var annotations = _pageCaches.Annotations(pageNumber);
        for (var i = annotations.Count - 1; i >= 0; i--)
        {
            var a = annotations[i];
            if (!PdfAnnotationTransfer.CanMove(a) || a.IsReadOnly || !IsCategoryShown(a)
                || a.Flags.HasFlag(PdfAnnotationFlags.Hidden) || a.Flags.HasFlag(PdfAnnotationFlags.NoView))
                continue;
            if (IsOnDrawing(a, pageNumber, x, y))
                return a;
        }
        return null;
    }

    private bool IsOverMovableAnnotation(PointerEventArgs e) =>
        IsAnnotationSelectionEnabled && InteractionMode == InteractionMode.None &&
        MovableAnnotationAt(e, out _, out _, out _) != null;

    /// <summary>
    /// Whether a point is on what the annotation draws: its line, or its inside when that is filled. Text
    /// inside an empty box, and the page behind it, still answer to the mouse as before.
    /// </summary>
    private bool IsOnDrawing(PdfAnnotation a, int pageNumber, double x, double y)
    {
        const double slackDips = 4;
        var slack = slackDips / (PointsToDip * Math.Max(ZoomLevel, GestureMinimumZoom)) + (a.BorderWidth ?? 1) / 2;
        var r = a.Rect.Normalize();
        var filled = a.InteriorColor != null;
        switch (a.Subtype)
        {
            case PdfAnnotationSubtype.Stamp or PdfAnnotationSubtype.FreeText:
                // One as large as the page is a background, not something laid on it.
                var page = Document!.GetPage(pageNumber).EffectiveCropBox.Normalize();
                return !(r.Width >= page.Width * 0.95 && r.Height >= page.Height * 0.95) && ContainsPoint(a, pageNumber, x, y);
            case PdfAnnotationSubtype.Line when a.LineEndpoints is { } line:
                return IsNear([(line.X1, line.Y1), (line.X2, line.Y2)], closed: false);
            case PdfAnnotationSubtype.Ink when a.InkStrokes is { } strokes:
                return strokes.Any(s => IsNear(s, closed: false));
            case PdfAnnotationSubtype.PolyLine when a.Vertices is { } path:
                return IsNear(path, closed: false);
            case PdfAnnotationSubtype.Polygon when a.Vertices is { } corners:
                return IsNear(corners, closed: true) || (filled && IsInside(corners));
            case PdfAnnotationSubtype.Circle:
                var round = Enumerable.Range(0, 72).Select(i => i * Math.PI / 36)
                    .Select(t => ((r.Left + r.Right + r.Width * Math.Cos(t)) / 2, (r.Bottom + r.Top + r.Height * Math.Sin(t)) / 2))
                    .ToList();
                return IsNear(round, closed: true) || (filled && IsInside(round));
            case PdfAnnotationSubtype.Square:
                List<(double, double)> box = [(r.Left, r.Bottom), (r.Right, r.Bottom), (r.Right, r.Top), (r.Left, r.Top)];
                return IsNear(box, closed: true) || (filled && IsInside(box));
            default: // without its points, all there is to go by
                return ContainsPoint(a, pageNumber, x, y);
        }

        bool IsNear(IReadOnlyList<(double X, double Y)> points, bool closed)
        {
            for (var i = closed || points.Count == 1 ? 0 : 1; i < points.Count; i++)
            {
                var (from, to) = (points[i == 0 ? points.Count - 1 : i - 1], points[i]);
                var (dx, dy) = (to.X - from.X, to.Y - from.Y);
                var length = dx * dx + dy * dy;
                var t = length == 0 ? 0 : Math.Clamp(((x - from.X) * dx + (y - from.Y) * dy) / length, 0, 1);
                var (offX, offY) = (x - from.X - t * dx, y - from.Y - t * dy);
                if (offX * offX + offY * offY <= slack * slack)
                    return true;
            }
            return false;
        }

        bool IsInside(IReadOnlyList<(double X, double Y)> points)
        {
            var inside = false;
            for (int i = 0, j = points.Count - 1; i < points.Count; j = i++)
            {
                var (p, q) = (points[i], points[j]);
                if (p.Y > y != q.Y > y && x < (q.X - p.X) * (y - p.Y) / (q.Y - p.Y) + p.X)
                    inside = !inside;
            }
            return inside;
        }
    }

    // ── the outline ─────────────────────────────────────────────────────────

    private void OnSelectedAnnotationChanged(PageAnnotation? before, PageAnnotation? now)
    {
        // Scrolling, zooming and turning the view all move the page, and all end in a layout pass.
        if (before == null && now != null)
            LayoutUpdated += OnLayoutWithSelectedAnnotation;
        else if (before != null && now == null)
            LayoutUpdated -= OnLayoutWithSelectedAnnotation;
        if (_annotationDrag is { } drag && !ReferenceEquals(drag.Target, now))
            _annotationDrag = null;
        PlaceAnnotationOutline();
    }

    private void OnLayoutWithSelectedAnnotation(object? sender, EventArgs e) => PlaceAnnotationOutline();

    private void PlaceAnnotationOutline()
    {
        if (Document is not { } document || SelectedAnnotation is not { } selected
            || selected.PageNumber < 1 || selected.PageNumber > document.PageCount
            || !IsCategoryShown(selected.Annotation)
            || (ViewMode != PdfViewMode.Continuous && selected.PageNumber != CurrentPage))
        {
            AnnotationOutline.IsVisible = false;
            return;
        }

        var box = selected.Annotation.DisplayBox(ShownPage(document, selected.PageNumber).Rotation, ZoomLevel).Normalize();
        // A locked one shows that it stays.
        if (_annotationDrag is { Started: true } drag && !selected.Annotation.IsLocked)
            box = Translate(box, drag.Moved.X, drag.Moved.Y);
        if (ViewerPositionOf(selected.PageNumber, box, exact: true) is not { } place)
        {
            AnnotationOutline.IsVisible = false;
            return;
        }

        const double around = 4;
        place = place.Inflate(around);
        // Only when it changed: this runs in every layout pass, and a change asks for another.
        if (SelectionOutline is { } shown && Math.Abs(shown.X - place.X) < 0.1 && Math.Abs(shown.Y - place.Y) < 0.1
            && Math.Abs(shown.Width - place.Width) < 0.1 && Math.Abs(shown.Height - place.Height) < 0.1)
            return;
        Canvas.SetLeft(AnnotationOutline, place.X);
        Canvas.SetTop(AnnotationOutline, place.Y);
        AnnotationOutline.Width = place.Width;
        AnnotationOutline.Height = place.Height;
        AnnotationOutline.IsVisible = true;
    }

    /// <summary>
    /// After an edit the page's annotations are read anew: take the selected one's new reading, or
    /// select nothing when it has gone. Its dictionary is what stays the same.
    /// </summary>
    private void RefreshSelectedAnnotation()
    {
        if (SelectedAnnotation is not { } selected)
            return;
        var now = Document is { } document && selected.PageNumber <= document.PageCount
            ? _pageCaches.Annotations(selected.PageNumber)
                .FirstOrDefault(a => ReferenceEquals(a.RawDictionary, selected.Annotation.RawDictionary))
            : null;
        SelectedAnnotation = now == null ? null : selected with { Annotation = now };
    }
}
