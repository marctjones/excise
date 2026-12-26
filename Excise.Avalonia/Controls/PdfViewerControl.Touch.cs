using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.GestureRecognizers;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Reading with fingers (#2680), while no tool is active: one finger scrolls (the ScrollViewer's own
/// gesture), two zoom, a tap follows a link or opens a note, and a long press selects a word whose two
/// ends can then be dragged. A mouse and a pen keep the behaviour in <c>Interaction.cs</c>.
/// </summary>
public partial class PdfViewerControl
{


    /// <summary>
    /// Text was selected with a finger, or the selection moved on screen, or is gone: where to put a menu
    /// for it. While a finger is changing the selection it counts as gone.
    /// </summary>
    public event EventHandler<FingerSelectionChangedEventArgs>? FingerSelectionChanged;

    /// <summary>
    /// While true the pages only scroll and zoom: no link is followed, no form field entered and no text
    /// selected. For a host that has something of its own open over the page.
    /// </summary>
    public bool OnlyScrolls
    {
        get => _touch.OnlyScrolls;
        set => _touch.OnlyScrolls = value;
    }


    internal bool IsFingerReading(PointerEventArgs e) => _touch.IsFingerReading(e);


    internal bool IsSelectionHandleEvent(RoutedEventArgs e) => _touch.IsSelectionHandleEvent(e);


    private void WireTouch() => _touch.WireTouch();


    internal void ForgetFingerSelection() => _touch.ForgetFingerSelection();

    internal void FollowFingers(Point[] before, Point[] after) => _touch.FollowFingers(before, after);

    internal void ExtendSelection(Point point) => _touch.ExtendSelection(point);

    internal void FinishExtendingSelection() => _touch.FinishExtendingSelection();

}

/// <summary>Where on screen the text selected with a finger is.</summary>
public class FingerSelectionChangedEventArgs(Rect? bounds) : EventArgs
{
    /// <summary>
    /// From the selection's first letter to its last, in the viewer's coordinates; the handles hang below
    /// it. Null when there is no menu to show.
    /// </summary>
    public Rect? Bounds { get; } = bounds;
}
