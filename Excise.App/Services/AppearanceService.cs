using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Excise.App.Models;

namespace Excise.App.Services;

/// <summary>
/// Applies the Appearance preference (#2002) to the application. App-wide, so
/// every window and dialog switches together; <see cref="AppearanceMode.System"/>
/// hands the choice back to the OS (FluentAvaloniaTheme follows it live).
/// </summary>
internal static class AppearanceService
{
    public static ThemeVariant VariantFor(AppearanceMode mode) => mode switch
    {
        AppearanceMode.Light => ThemeVariant.Light,
        AppearanceMode.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };

    /// <summary>macOS blurs what is behind a window, and Windows 11 has Mica (#2545). Nothing else does so dependably.</summary>
    public static bool SupportsTranslucency { get; } =
        OperatingSystem.IsMacOS() || OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    /// <summary>
    /// Ask the system to show what is behind <paramref name="window"/>, or stop asking. The
    /// window's <c>translucent</c> class follows what the system granted, not what was asked, so a
    /// refusal leaves the sidebar opaque instead of black.
    /// </summary>
    public static void RequestTranslucency(Window window, bool enabled)
    {
        if (enabled && SupportsTranslucency)
            window.TransparencyLevelHint = [WindowTransparencyLevel.Mica, WindowTransparencyLevel.AcrylicBlur];
        else
            window.ClearValue(TopLevel.TransparencyLevelHintProperty);
        FollowGrantedTranslucency(window);
    }

    /// <summary>Call when the system changes the level it grants, which can be after the window opens.</summary>
    public static void FollowGrantedTranslucency(Window window)
    {
        var granted = window.ActualTransparencyLevel;
        window.Classes.Set("translucent",
            granted == WindowTransparencyLevel.Mica || granted == WindowTransparencyLevel.AcrylicBlur);
    }

    public static void Apply(Application? application, AppearanceMode mode)
    {
        if (application != null)
            application.RequestedThemeVariant = VariantFor(mode);

        // #2483: the system Save, Open and Print panels follow AppKit's app
        // appearance, not Avalonia's theme variant.
        if (OperatingSystem.IsMacOS())
            MacAppAppearance.Apply(mode, logger: null);
    }
}
