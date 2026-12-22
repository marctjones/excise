using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Excise.App.ViewModels;
using System;

namespace Excise.App.Views;

/// <summary>
/// Code-behind for the click-to-place frame (#2586): takes the focus when it opens and passes keys
/// on. The pointer is the window's, because only it can map a point to a page.
/// </summary>
internal partial class PagePlacementView : UserControl
{
    /// <summary>How far the corners reach outside the frame; the view is this much larger on every side.</summary>
    internal const double CornerOverhang = 6;

    /// <summary>One arrow press, in points; with Shift, <see cref="LargeStep"/>.</summary>
    private const double SmallStep = 1;
    private const double LargeStep = 10;
    private const double ScaleStep = 1.1;

    public PagePlacementView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            // Deferred: the control must be laid out under its new DataContext first.
            if (DataContext != null)
                Dispatcher.UIThread.Post(() => Focus());
        };
    }

    /// <summary>Enter on the frame.</summary>
    internal event EventHandler? FinishRequested;

    /// <summary>Escape on the frame.</summary>
    internal event EventHandler? EscapeRequested;

    /// <summary>Delete or Backspace on the frame.</summary>
    internal event EventHandler? DeleteRequested;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || DataContext is not PagePlacementViewModel placement)
            return;
        if ((e.KeyModifiers & ~KeyModifiers.Shift) != 0)
            return;

        var step = e.KeyModifiers == KeyModifiers.Shift ? LargeStep : SmallStep;
        switch (e.Key)
        {
            case Key.Left: placement.Nudge(-step, 0); break;
            case Key.Right: placement.Nudge(step, 0); break;
            case Key.Up: placement.Nudge(0, -step); break;
            case Key.Down: placement.Nudge(0, step); break;
            case Key.OemPlus or Key.Add: placement.ScaleBy(ScaleStep); break;
            case Key.OemMinus or Key.Subtract: placement.ScaleBy(1 / ScaleStep); break;
            case Key.Enter:
                placement.PutDown();
                FinishRequested?.Invoke(this, EventArgs.Empty);
                break;
            case Key.Escape: EscapeRequested?.Invoke(this, EventArgs.Empty); break;
            case Key.Delete or Key.Back: DeleteRequested?.Invoke(this, EventArgs.Empty); break;
            default: return;
        }
        e.Handled = true;
    }
}
