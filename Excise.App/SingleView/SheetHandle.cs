using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Excise.App.SingleView;

/// <summary>The strip at the top of a sheet that a finger drags up or down (#2692). The sheet does the moving.</summary>
internal sealed class SheetHandle : Border
{
    private double? _from;
    private double _distance;

    public SheetHandle()
    {
        Height = 24;
        Background = Brushes.Transparent; // so the whole strip takes the finger, not only the grip
        var grip = new Border
        {
            Width = 36,
            Height = 4,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        grip.Classes.Add("sheet-grip");
        Child = grip;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
    }

    /// <summary>How far down the finger is from where it started; negative is up.</summary>
    public event EventHandler<double>? Dragged;

    /// <summary>The finger was lifted, that far from where it started.</summary>
    public event EventHandler<double>? Dropped;

    protected override Type StyleKeyOverride => typeof(Border);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _from = Position(e);
        _distance = 0;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_from is not { } from)
            return;
        _distance = Position(e) - from;
        Dragged?.Invoke(this, _distance);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        Drop();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        Drop();
    }

    private void Drop()
    {
        if (_from == null)
            return;
        _from = null;
        Dropped?.Invoke(this, _distance);
    }

    /// <summary>On the screen, because the strip itself moves with the finger.</summary>
    private double Position(PointerEventArgs e) => e.GetPosition(TopLevel.GetTopLevel(this)).Y;
}
