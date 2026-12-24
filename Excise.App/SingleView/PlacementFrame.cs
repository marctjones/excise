using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Excise.App.ViewModels;

namespace Excise.App.SingleView;

/// <summary>
/// The click-to-place frame for a finger (#2693): the item with an outline and four corners around it. A
/// check mark is smaller than a fingertip, so the outline is never smaller than a finger can take, and a
/// touch some way outside it counts as well. Lies in a Canvas over the page.
/// </summary>
internal sealed class PlacementFrame : Canvas
{
    /// <summary>How far outside the outline a touch still counts.</summary>
    private const double Reach = 32;

    private const double DotSize = 16;
    private static readonly Size SmallestOutline = new(56, 48);

    private readonly Image _picture = new() { Stretch = Stretch.Fill };
    private readonly Rectangle _outline = new() { StrokeThickness = 1.5 };
    private readonly Ellipse[] _dots = new Ellipse[4];
    private Rect _item; // in the parent's coordinates
    private PlacementCorner? _corner;
    private Vector _toItem;
    private bool _dragging;

    public PlacementFrame()
    {
        Background = Brushes.Transparent; // takes the touches between its parts
        RenderOptions.SetBitmapInterpolationMode(_picture, global::Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        Children.Add(_picture);
        _outline[!Shape.StrokeProperty] = this[!AccentProperty];
        Children.Add(_outline);
        for (var i = 0; i < _dots.Length; i++)
        {
            _dots[i] = new Ellipse { Width = DotSize, Height = DotSize, Fill = Brushes.White, StrokeThickness = 2 };
            _dots[i][!Shape.StrokeProperty] = this[!AccentProperty];
            Children.Add(_dots[i]);
        }
    }

    public static readonly StyledProperty<IBrush?> AccentProperty =
        AvaloniaProperty.Register<PlacementFrame, IBrush?>(nameof(Accent));

    /// <summary>The colour of the outline and the corners.</summary>
    public IBrush? Accent
    {
        get => GetValue(AccentProperty);
        set => SetValue(AccentProperty, value);
    }

    /// <summary>
    /// A finger went down on the frame: the corner it took, or null for the frame itself, and where in the
    /// parent that corner or the middle of the item is.
    /// </summary>
    internal event EventHandler<(PlacementCorner? Corner, Point At)>? DragStarted;

    /// <summary>Where the finger has taken the corner or the middle of the item.</summary>
    internal event EventHandler<Point>? Dragged;

    internal event EventHandler? DragEnded;

    /// <summary>The outline, in the parent's coordinates.</summary>
    internal Rect Outline { get; private set; }

    internal void Show(IImage? picture, string name, Rect item)
    {
        if (!ReferenceEquals(_picture.Source, picture))
        {
            _picture.Source = picture;
            AutomationProperties.SetName(this, name);
        }
        if (_item == item)
            return;
        _item = item;
        Outline = item.Inflate(new Thickness(
            Math.Max(0, SmallestOutline.Width - item.Width) / 2, Math.Max(0, SmallestOutline.Height - item.Height) / 2));

        var all = Outline.Inflate(Reach);
        SetLeft(this, all.X);
        SetTop(this, all.Y);
        (Width, Height) = (all.Width, all.Height);
        Put(_picture, item);
        Put(_outline, Outline);
        Put(_dots[(int)PlacementCorner.TopLeft], Around(Outline.TopLeft));
        Put(_dots[(int)PlacementCorner.TopRight], Around(Outline.TopRight));
        Put(_dots[(int)PlacementCorner.BottomLeft], Around(Outline.BottomLeft));
        Put(_dots[(int)PlacementCorner.BottomRight], Around(Outline.BottomRight));

        static Rect Around(Point corner) => new Rect(corner, corner).Inflate(DotSize / 2);

        void Put(Control part, Rect where)
        {
            SetLeft(part, where.X - all.X);
            SetTop(part, where.Y - all.Y);
            (part.Width, part.Height) = (where.Width, where.Height);
        }
    }

    /// <summary>The corner a touch takes: near one on the inside too, but the middle half of each side moves the item.</summary>
    private PlacementCorner? CornerAt(Point at)
    {
        var x = Math.Min(16, Outline.Width / 4);
        var y = Math.Min(16, Outline.Height / 4);
        var left = at.X < Outline.Left + x;
        var top = at.Y < Outline.Top + y;
        if ((!left && at.X <= Outline.Right - x) || (!top && at.Y <= Outline.Bottom - y))
            return null;
        return (left, top) switch
        {
            (true, true) => PlacementCorner.TopLeft,
            (false, true) => PlacementCorner.TopRight,
            (true, false) => PlacementCorner.BottomLeft,
            _ => PlacementCorner.BottomRight,
        };
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_dragging || Parent is not Visual parent || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        var at = e.GetPosition(parent);
        _corner = CornerAt(at);
        var held = _corner switch
        {
            PlacementCorner.TopLeft => _item.TopLeft,
            PlacementCorner.TopRight => _item.TopRight,
            PlacementCorner.BottomLeft => _item.BottomLeft,
            PlacementCorner.BottomRight => _item.BottomRight,
            _ => _item.Center,
        };
        _toItem = held - at;
        _dragging = true;
        e.Pointer.Capture(this);
        e.PreventGestureRecognition();
        e.Handled = true;
        DragStarted?.Invoke(this, (_corner, held));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_dragging || !ReferenceEquals(e.Pointer.Captured, this) || Parent is not Visual parent)
            return;
        e.Handled = true;
        Dragged?.Invoke(this, e.GetPosition(parent) + _toItem);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Handled = true;
        Stop();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        Stop();
    }

    private void Stop()
    {
        if (!_dragging)
            return;
        _dragging = false;
        DragEnded?.Invoke(this, EventArgs.Empty);
    }
}
