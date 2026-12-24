using System;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Controls;
using Microsoft.Win32.SafeHandles;

// This library's calls into system libraries load them from the system's own folder, never the app's.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Excise.App.Workspace;

/// <summary>
/// Lets the running excise come to the front when a second launch hands it a
/// document (#2401). Neither Windows nor GNOME lets a background process raise
/// its own window: the permission has to come from the process the user just
/// started, which is the forwarder in <see cref="SingleInstanceChannel"/>.
/// </summary>
/// <remarks>
/// <para>
/// Windows: the forwarder was started by the user's double-click, so it may
/// take the foreground, and <c>AllowSetForegroundWindow</c> passes that right
/// to the pipe's server process. The receiver's <c>Window.Activate()</c> is
/// Avalonia's <c>SetForegroundWindow</c>, which then succeeds. This is what
/// Office, Chrome and VS Code do.
/// </para>
/// <para>
/// Linux (X11 and XWayland): the file manager gives the launched process a
/// startup-notification ID in <c>DESKTOP_STARTUP_ID</c> (and, on Wayland,
/// the same kind of token in <c>XDG_ACTIVATION_TOKEN</c>). Avalonia activates
/// a window with the time of this process's own last input, which Mutter's
/// focus-stealing prevention refuses. Setting the forwarded ID as the window's
/// <c>_NET_STARTUP_ID</c> is how GTK hands it over: the window manager reads
/// it on a mapped window and activates it with the ID's own timestamp.
/// Avalonia's X11 backend does not expose that property (AvaloniaUI/Avalonia#8099),
/// so it is set over a second, short-lived Xlib connection.
/// </para>
/// </remarks>
internal static partial class ForegroundHandoff
{
    internal const int MaxTokenLength = 256;

    /// <summary>
    /// The startup-notification ID this process was launched with, or null.
    /// Windows and macOS have none.
    /// </summary>
    internal static string? ActivationTokenFromEnvironment()
    {
        if (!OperatingSystem.IsLinux())
            return null;

        foreach (var name in (ReadOnlySpan<string>)["DESKTOP_STARTUP_ID", "XDG_ACTIVATION_TOKEN"])
        {
            var token = Environment.GetEnvironmentVariable(name);
            if (IsValidToken(token))
                return token;
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="token"/> can travel as one protocol line and be
    /// written as an X property: bounded, printable ASCII, no whitespace.
    /// The receiver checks again; this comes from another process.
    /// </summary>
    internal static bool IsValidToken(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > MaxTokenLength)
            return false;

        foreach (var c in token)
        {
            if (c is < '!' or > '~')
                return false;
        }

        return true;
    }

    /// <summary>
    /// Forwarder side, Windows: allow the process at the other end of
    /// <paramref name="client"/> to take the foreground. Must run while this
    /// process still holds the right, so before the request is sent.
    /// No-op elsewhere and when the server process cannot be identified.
    /// </summary>
    internal static void AllowPipeServerToTakeForeground(NamedPipeClientStream client)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!OperatingSystem.IsWindows())
            return;

        if (GetNamedPipeServerProcessId(client.SafePipeHandle, out var serverProcessId) && serverProcessId != 0)
            _ = AllowSetForegroundWindow(serverProcessId);
    }

    /// <summary>
    /// Receiver side, X11: hand <paramref name="token"/> to the window manager
    /// for <paramref name="window"/>. False when this is not an X11 window or
    /// the display cannot be opened; the plain <c>Activate()</c> already ran.
    /// </summary>
    internal static bool TryApplyStartupId(Window window, string token)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (!OperatingSystem.IsLinux() || !IsValidToken(token))
            return false;

        return window.TryGetPlatformHandle() is { HandleDescriptor: "XID" } handle &&
               TrySetX11StartupId(handle.Handle, token);
    }

    private static bool TrySetX11StartupId(nint xid, string token)
    {
        try
        {
            var display = XOpenDisplay(0);
            if (display == 0)
                return false;

            try
            {
                var property = XInternAtom(display, "_NET_STARTUP_ID", false);
                var type = XInternAtom(display, "UTF8_STRING", false);
                var bytes = Encoding.ASCII.GetBytes(token);
                _ = XChangeProperty(display, xid, property, type, 8, PropModeReplace, bytes, bytes.Length);
                _ = XFlush(display);
                return true;
            }
            finally
            {
                _ = XCloseDisplay(display);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    // ---------------------------------------------------------------- Win32

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);

    // ----------------------------------------------------------------- Xlib

    private const string LibX11 = "libX11.so.6";
    private const int PropModeReplace = 0;

    [LibraryImport(LibX11)]
    private static partial nint XOpenDisplay(nint displayName);

    [LibraryImport(LibX11, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint XInternAtom(nint display, string atomName,
        [MarshalAs(UnmanagedType.Bool)] bool onlyIfExists);

    [LibraryImport(LibX11)]
    private static partial int XChangeProperty(nint display, nint window, nint property, nint type,
        int format, int mode, byte[] data, int elementCount);

    [LibraryImport(LibX11)]
    private static partial int XFlush(nint display);

    [LibraryImport(LibX11)]
    private static partial int XCloseDisplay(nint display);
}
