using Avalonia;
using Avalonia.Controls;
using Excise.App.Models;

namespace Excise.App.Views;

/// <summary>
/// Moves the saved window geometry between <see cref="WindowSettings"/> and a
/// <see cref="Window"/>. It lives with the views so the settings model stays free of
/// Avalonia controls (#2430).
/// </summary>
internal static class WindowSettingsGeometry
{
    /// <summary>Apply saved size, position and maximized state to a window.</summary>
    public static void ApplyTo(this WindowSettings settings, Window window)
    {
        // Set size first
        if (settings.Width > 0 && settings.Height > 0)
        {
            window.Width = settings.Width;
            window.Height = settings.Height;
        }

        // Set position if valid (not off-screen)
        if (IsPositionValid(settings))
        {
            window.Position = new PixelPoint((int)settings.X, (int)settings.Y);
        }

        // Set maximized state after position/size
        if (settings.IsMaximized)
        {
            window.WindowState = WindowState.Maximized;
        }
    }

    /// <summary>Capture the window's current state.</summary>
    public static void CaptureFrom(this WindowSettings settings, Window window)
    {
        settings.IsMaximized = window.WindowState == WindowState.Maximized;

        // Only save position/size if not maximized
        if (!settings.IsMaximized)
        {
            settings.X = window.Position.X;
            settings.Y = window.Position.Y;
            settings.Width = window.Width;
            settings.Height = window.Height;
        }
    }

    /// <summary>Whether the saved position would place the window on a visible screen.</summary>
    private static bool IsPositionValid(WindowSettings settings)
    {
        // Basic sanity check - position should be reasonable
        // A more complete implementation would check against actual screen bounds
        return settings.X >= -100 && settings.Y >= -100 && settings.X < 10000 && settings.Y < 10000;
    }
}
