using System;
using System.Collections.Generic;
using System.Linq;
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
        double width = settings.Width > 0 ? settings.Width : window.Width;
        double height = settings.Height > 0 ? settings.Height : window.Height;

        // #2471: the saved rectangle is checked against the screens connected now, so a laptop
        // last used with an external monitor does not reopen the window where no screen is.
        var screens = window.Screens?.All
            .Select(s => new ScreenArea(s.WorkingArea, s.Scaling, s.IsPrimary))
            .ToList() ?? [];
        var restored = Fit(settings.X, settings.Y, width, height, screens);

        if (settings.Width > 0 && settings.Height > 0)
        {
            window.Width = restored.Width;
            window.Height = restored.Height;
        }
        window.Position = restored.Position;

        // Set maximized state after position/size, so it maximizes on the screen it opened on.
        if (settings.IsMaximized)
        {
            window.WindowState = WindowState.Maximized;
        }
    }

    /// <summary>Capture the window's current state.</summary>
    public static void CaptureFrom(this WindowSettings settings, Window window)
    {
        // #2316: a full-screen window's size is the screen's; keep what was saved before.
        if (window.WindowState == WindowState.FullScreen)
            return;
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

    /// <summary>A connected screen's usable area, in physical pixels, and its scale factor.</summary>
    internal readonly record struct ScreenArea(PixelRect WorkingArea, double Scaling, bool IsPrimary);

    /// <summary>Where the window opens: position in physical pixels, size in DIPs.</summary>
    internal readonly record struct RestoredGeometry(PixelPoint Position, double Width, double Height);

    // The top strip of the window that must land on a screen for the user to grab and move it.
    private const double TitleStripDip = 32;
    private const double MinVisibleWidthDip = 120;

    /// <summary>
    /// Fits the saved window rectangle to the connected screens (#2471). If enough of its title
    /// strip lies on a screen's working area, it opens where it was, shrunk to fit that screen;
    /// otherwise it opens centred on the primary screen, shrunk to fit. With no screen
    /// information it opens where it was. Pure, so it is tested with a fake screen list.
    /// </summary>
    internal static RestoredGeometry Fit(
        double x, double y, double width, double height, IReadOnlyList<ScreenArea> screens)
    {
        var saved = new PixelPoint(SafeInt(x), SafeInt(y));
        if (screens.Count == 0)
            return new RestoredGeometry(saved, width, height);

        foreach (var screen in screens)
        {
            var scaling = screen.Scaling > 0 ? screen.Scaling : 1;
            var strip = new PixelRect(saved.X, saved.Y,
                Math.Max(1, SafeInt(width * scaling)), Math.Max(1, SafeInt(TitleStripDip * scaling)));
            var visible = strip.Intersect(screen.WorkingArea);
            if (visible.Width >= Math.Min(strip.Width, MinVisibleWidthDip * scaling)
                && visible.Height >= strip.Height / 2)
            {
                var (w, h) = FitSize(width, height, screen.WorkingArea, scaling);
                return new RestoredGeometry(saved, w, h);
            }
        }

        var home = screens.FirstOrDefault(s => s.IsPrimary);
        if (home.WorkingArea.Width <= 0)
            home = screens[0];
        var homeScaling = home.Scaling > 0 ? home.Scaling : 1;
        var (fitWidth, fitHeight) = FitSize(width, height, home.WorkingArea, homeScaling);
        var area = home.WorkingArea;
        var centred = new PixelPoint(
            area.X + (area.Width - SafeInt(fitWidth * homeScaling)) / 2,
            area.Y + (area.Height - SafeInt(fitHeight * homeScaling)) / 2);
        return new RestoredGeometry(centred, fitWidth, fitHeight);
    }

    private static (double Width, double Height) FitSize(double width, double height, PixelRect area, double scaling) =>
        (Math.Min(width, area.Width / scaling), Math.Min(height, area.Height / scaling));

    private static int SafeInt(double value) =>
        double.IsFinite(value) ? (int)Math.Clamp(value, int.MinValue / 2, int.MaxValue / 2) : 0;
}
