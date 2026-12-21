using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Excise.App.Services;

/// <summary>
/// Workarounds for two open Avalonia bugs on Windows with display scaling
/// (#2402). Both are no-ops unless the bug shows: they only put back a size
/// that the platform lost. Cross-platform code; the bugs are Windows-only, so
/// elsewhere the guarded condition does not arise.
/// </summary>
internal static class WindowScalingWorkarounds
{
    /// <summary>Sizes closer than this (DIPs) count as equal.</summary>
    private const double Tolerance = 1.0;

    /// <summary>
    /// Show <paramref name="dialog"/> modally over <paramref name="owner"/>,
    /// keeping the size it asked for when it opens on a monitor whose scaling
    /// differs from the owner's (AvaloniaUI/Avalonia#17834: a 300x300 window
    /// comes out about 735x713 until dragged). Every owned window goes through
    /// here rather than through <see cref="Window.ShowDialog(Window)"/>.
    /// </summary>
    public static Task ShowOwnedDialog(this Window dialog, Window owner)
    {
        KeepRequestedSize(dialog, owner);
        return dialog.ShowDialog(owner);
    }

    /// <inheritdoc cref="ShowOwnedDialog(Window, Window)"/>
    public static Task<TResult> ShowOwnedDialog<TResult>(this Window dialog, Window owner)
    {
        KeepRequestedSize(dialog, owner);
        return dialog.ShowDialog<TResult>(owner);
    }

    /// <summary>
    /// Record the size <paramref name="window"/> asks for now, before it is
    /// shown, and re-apply it once it has opened if it landed on a monitor
    /// with a different scaling from <paramref name="owner"/>'s. The record has
    /// to come first: the platform's resize overwrites Width and Height.
    /// </summary>
    internal static void KeepRequestedSize(Window window, Window owner)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(owner);
        var requestedWidth = window.Width;
        var requestedHeight = window.Height;

        void OnOpened(object? sender, EventArgs e)
        {
            window.Opened -= OnOpened;
            if (!ScalingDiffers(window.RenderScaling, owner.RenderScaling))
                return;

            // NaN (size to content) is put back too: a stray explicit size would
            // otherwise pin a SizeToContent dimension at the wrong value.
            if (!SameLength(window.Width, requestedWidth))
                window.Width = requestedWidth;
            if (!SameLength(window.Height, requestedHeight))
                window.Height = requestedHeight;
        }

        window.Opened += OnOpened;
    }

    /// <summary>
    /// Make Restore work on <paramref name="window"/> at 175 % scaling
    /// (AvaloniaUI/Avalonia#21544: the restore button leaves the window at its
    /// maximized size). Remembers the last settled size in each state; when the
    /// window leaves Maximized and is still at its maximized size, puts the
    /// Normal size back.
    /// </summary>
    /// <remarks>
    /// Sizes are recorded once the dispatcher is idle, because the platforms
    /// disagree on order: Windows reports the new size before the new state,
    /// so a size seen "while Normal" can already be the maximized one.
    /// </remarks>
    public static void KeepRestoreSize(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var normal = new Size(window.Width, window.Height);
        var maximized = new Size(double.NaN, double.NaN);
        var restoring = false;
        var recordPosted = false;

        void Record()
        {
            recordPosted = false;
            if (restoring)
                return;
            var size = new Size(window.Width, window.Height);
            if (window.WindowState == WindowState.Normal)
                normal = size;
            else if (window.WindowState == WindowState.Maximized)
                maximized = size;
        }

        void CheckRestore(Size wasMaximized, Size target)
        {
            restoring = false;
            if (window.WindowState == WindowState.Normal &&
                RestoreFailed(wasMaximized, new Size(window.Width, window.Height), target))
            {
                window.Width = target.Width;
                window.Height = target.Height;
            }

            Record();
        }

        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty &&
                e.GetOldValue<WindowState>() == WindowState.Maximized &&
                e.GetNewValue<WindowState>() == WindowState.Normal)
            {
                restoring = true;
                var wasMaximized = maximized;
                var target = normal;
                // After the platform has applied the restore's own resize.
                Dispatcher.UIThread.Post(() => CheckRestore(wasMaximized, target), DispatcherPriority.Background);
            }
            else if ((e.Property == Window.WindowStateProperty ||
                      e.Property == Layoutable.WidthProperty ||
                      e.Property == Layoutable.HeightProperty) && !recordPosted)
            {
                recordPosted = true;
                Dispatcher.UIThread.Post(Record, DispatcherPriority.Background);
            }
        };
    }

    /// <summary>Whether two render scalings are different monitors' scalings.</summary>
    internal static bool ScalingDiffers(double a, double b) => Math.Abs(a - b) > 0.01;

    /// <summary>
    /// Whether a restore from <paramref name="maximized"/> left the window at
    /// <paramref name="afterRestore"/> without reaching the smaller
    /// <paramref name="normal"/> size it should have.
    /// </summary>
    internal static bool RestoreFailed(Size maximized, Size afterRestore, Size normal)
    {
        if (!IsUsable(normal) || !IsUsable(maximized))
            return false;
        var restoredSmaller = normal.Width < maximized.Width - Tolerance || normal.Height < maximized.Height - Tolerance;
        return restoredSmaller &&
               SameLength(afterRestore.Width, maximized.Width) &&
               SameLength(afterRestore.Height, maximized.Height);
    }

    private static bool IsUsable(Size size) =>
        double.IsFinite(size.Width) && double.IsFinite(size.Height) && size.Width > 0 && size.Height > 0;

    private static bool SameLength(double a, double b) =>
        (double.IsNaN(a) && double.IsNaN(b)) || Math.Abs(a - b) <= Tolerance;
}
