using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Excise.App.Services;
using System.Collections.Generic;
using System.Windows.Input;

namespace Excise.App.Controls;

/// <summary>
/// The area to sign in with a mouse, trackpad, pen or finger (#2587). It shows <see cref="Strokes"/> and the
/// one being drawn, and hands each finished stroke to <see cref="StrokeCommand"/>. White in both
/// themes: the ink is for paper.
/// </summary>
internal sealed class SignaturePad : Control
{
    public static readonly StyledProperty<IReadOnlyList<IReadOnlyList<Point>>?> StrokesProperty =
        AvaloniaProperty.Register<SignaturePad, IReadOnlyList<IReadOnlyList<Point>>?>(nameof(Strokes));

    public static readonly StyledProperty<Color> InkProperty =
        AvaloniaProperty.Register<SignaturePad, Color>(nameof(Ink), Colors.Black);

    public static readonly StyledProperty<ICommand?> StrokeCommandProperty =
        AvaloniaProperty.Register<SignaturePad, ICommand?>(nameof(StrokeCommand));

    private List<Point>? _current;

    static SignaturePad() => AffectsRender<SignaturePad>(StrokesProperty, InkProperty);

    public SignaturePad() => Cursor = new Cursor(StandardCursorType.Cross);

    public IReadOnlyList<IReadOnlyList<Point>>? Strokes
    {
        get => GetValue(StrokesProperty);
        set => SetValue(StrokesProperty, value);
    }

    public Color Ink
    {
        get => GetValue(InkProperty);
        set => SetValue(InkProperty, value);
    }

    public ICommand? StrokeCommand
    {
        get => GetValue(StrokeCommandProperty);
        set => SetValue(StrokeCommandProperty, value);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        _current = [e.GetPosition(this)];
        e.Pointer.Capture(this);
        e.PreventGestureRecognition(); // or a panel that scrolls would take the finger
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_current == null)
            return;
        foreach (var point in e.GetIntermediatePoints(this))
            _current.Add(Inside(point.Position));
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        FinishStroke();
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        FinishStroke();
    }

    private void FinishStroke()
    {
        if (_current is not { } stroke)
            return;
        _current = null;
        StrokeCommand?.Execute(stroke);
        InvalidateVisual();
    }

    private Point Inside(Point point) => new(
        System.Math.Clamp(point.X, 0, Bounds.Width), System.Math.Clamp(point.Y, 0, Bounds.Height));

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.White, new Rect(Bounds.Size));
        var line = Bounds.Height * 0.75;
        context.DrawLine(new Pen(Brushes.Silver), new Point(16, line), new Point(Bounds.Width - 16, line));

        var pen = new Pen(new SolidColorBrush(Ink), SignaturePictures.PenWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        foreach (var stroke in Strokes ?? [])
            DrawStroke(context, pen, stroke);
        if (_current != null)
            DrawStroke(context, pen, _current);
    }

    private static void DrawStroke(DrawingContext context, Pen pen, IReadOnlyList<Point> stroke)
    {
        if (stroke.Count == 1)
        {
            context.DrawEllipse(pen.Brush, null, stroke[0], pen.Thickness / 2, pen.Thickness / 2);
            return;
        }
        context.DrawGeometry(null, pen, new PolylineGeometry(stroke, isFilled: false));
    }
}
