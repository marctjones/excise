using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;

namespace Excise.App.Services.Host;

/// <summary>
/// The top level that owns the clipboard and opens links: the desktop's main window, or the one
/// view the app shows where there are no windows (#2678).
/// </summary>
internal static class MainTopLevel
{
    /// <summary>The app's one view, set while it is on screen. Null on the desktop.</summary>
    internal static Control? View { get; set; }

    internal static TopLevel? Current =>
        Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : TopLevel.GetTopLevel(View);
}
