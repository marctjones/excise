using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Excise.Avalonia.Controls;

public partial class PdfViewerControl
{


    /// <summary>
    /// Ctrl (or Meta/⌘) + wheel zooms around the pointer, in proportion to the delta (#2390):
    /// a mouse notch is one toolbar step, and a trackpad's or precision touchpad's stream of
    /// small deltas (Windows sends its pinch this way) zooms smoothly instead of a step per
    /// event. A plain wheel is left untouched so the ScrollViewer scrolls natively.
    /// Registered on the Tunnel pass at the root so it runs before the inner ScrollViewer's
    /// wheel handler; marking the event Handled for the zoom case suppresses the native scroll.
    /// </summary>
    private void OnViewerPointerWheelChanged(object? sender, PointerWheelEventArgs e) => _wheelPan.OnViewerPointerWheelChanged(sender, e);


    private void OnPanPointerPressed(object? sender, PointerPressedEventArgs e) => _wheelPan.OnPanPointerPressed(sender, e);


    /// <summary>True when the event came from a scrollbar (or a part of one).</summary>
    internal static bool IsFromScrollBar(RoutedEventArgs e) => ViewerWheelPan.IsFromScrollBar(e);

    internal bool IsPanning => _wheelPan.IsPanning;


    private void OnPanPointerMoved(object? sender, PointerEventArgs e) => _wheelPan.OnPanPointerMoved(sender, e);


    private void OnPanPointerReleased(object? sender, PointerReleasedEventArgs e) => _wheelPan.OnPanPointerReleased(sender, e);

}
