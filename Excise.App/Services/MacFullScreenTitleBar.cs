using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Excise.App.Services;

/// <summary>
/// Keeps the toolbar clear of the title bar macOS slides down in full screen (#2554). The toolbar
/// is Excise's title bar (#2544), but in full screen AppKit still shows its own one, over the
/// window, whenever the menu bar appears. The toolbar moves down by the height that is covered,
/// over the page, and goes back up with the bar.
/// </summary>
/// <remarks>
/// AppKit moves the title bar's container view step by step inside a window of its own. On a
/// display without a notch it also moves that window, to make room for the menu bar, and either
/// one can take the last step. Both post a notification for each step, so nothing polls. The view
/// is reached from the close button.
/// </remarks>
internal sealed unsafe class MacFullScreenTitleBar
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NSPoint { public double X, Y; }

    private readonly Window _window;
    private readonly Control _toolbar;
    private readonly TranslateTransform _offset = new();
    private GCHandle _self;
    private nint _nsWindow;
    private nint _titleBar; // retained while observed
    private double _covered;

    private MacFullScreenTitleBar(Window window, Control toolbar)
    {
        _window = window;
        _toolbar = toolbar;
        toolbar.RenderTransform = _offset;
        window.PropertyChanged += OnWindowPropertyChanged;
        window.Closed += (_, _) => StopObserving();
        toolbar.PropertyChanged += (_, e) =>
        {
            if (e.Property == InputElement.IsPointerOverProperty)
                MoveToolbar();
        };
    }

    /// <summary>Follow the system title bar over <paramref name="window"/> with <paramref name="toolbar"/>. No-op off macOS.</summary>
    internal static void Attach(Window window, Control toolbar)
    {
        if (OperatingSystem.IsMacOS())
            _ = new MacFullScreenTitleBar(window, toolbar);
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Window.WindowStateProperty && e.Property != TopLevel.ClientSizeProperty)
            return;
        try
        {
            if (_window.WindowState == WindowState.FullScreen)
            {
                StartObserving();
                Measure();
            }
            else
            {
                StopObserving();
            }
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            // The toolbar stays where it is, as it did before #2554.
        }
    }

    private void StartObserving()
    {
        if (_titleBar != 0 || _window.TryGetPlatformHandle() is not IMacOSTopLevelPlatformHandle handle)
            return;
        _nsWindow = handle.NSWindow;
        var button = Native.SendWithInteger(_nsWindow, "standardWindowButton:", 0); // NSWindowCloseButton
        var titleBar = button == 0 ? 0 : Native.Send(Native.Send(button, "superview"), "superview");
        if (titleBar == 0)
            return;

        _titleBar = Native.Send(titleBar, "retain");
        _self = GCHandle.Alloc(this);
        Native.SendWithInteger(_titleBar, "setPostsFrameChangedNotifications:", 1);
        Native.CFNotificationCenterAddObserver(Native.CFNotificationCenterGetLocalCenter(),
            GCHandle.ToIntPtr(_self), &OnMoved, Native.FrameDidChange, _titleBar, Native.DeliverImmediately);
        // Any window: the title bar may not be in its own one yet.
        Native.CFNotificationCenterAddObserver(Native.CFNotificationCenterGetLocalCenter(),
            GCHandle.ToIntPtr(_self), &OnMoved, Native.WindowDidMove, 0, Native.DeliverImmediately);
    }

    private void StopObserving()
    {
        if (_titleBar != 0)
        {
            Native.CFNotificationCenterRemoveObserver(Native.CFNotificationCenterGetLocalCenter(),
                GCHandle.ToIntPtr(_self), Native.FrameDidChange, _titleBar);
            Native.CFNotificationCenterRemoveObserver(Native.CFNotificationCenterGetLocalCenter(),
                GCHandle.ToIntPtr(_self), Native.WindowDidMove, 0);
            _self.Free();
            Native.Send(_titleBar, "release");
            _titleBar = 0;
        }
        _covered = 0;
        _offset.Y = 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnMoved(nint center, nint observer, nint name, nint obj, nint userInfo)
    {
        // An exception must not reach AppKit's animation code.
        try
        {
            (GCHandle.FromIntPtr(observer).Target as MacFullScreenTitleBar)?.Measure();
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
        }
    }

    /// <summary>How far the title bar reaches down over the window. Screen points count up from the bottom.</summary>
    private void Measure()
    {
        if (_titleBar == 0)
            return;
        var host = Native.Send(_titleBar, "window");
        if (host == 0 || host == _nsWindow)
        {
            _covered = 0; // still, or again, the window's own title bar
        }
        else
        {
            var barBottom = Native.PointToScreen(host, Native.PointToWindow(_titleBar, default));
            var windowTop = Native.PointToScreen(_nsWindow, new NSPoint { Y = _window.ClientSize.Height });
            _covered = Math.Max(0, windowTop.Y - barBottom.Y);
        }
        MoveToolbar();
    }

    /// <summary>The toolbar does not slide up from under the pointer: the bar leaves as soon as the pointer is below it.</summary>
    private void MoveToolbar()
    {
        if (_covered >= _offset.Y || !_toolbar.IsPointerOver)
            _offset.Y = _covered;
    }

    private static class Native
    {
        private const string LibObjc = "/usr/lib/libobjc.A.dylib";
        private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        internal const nint DeliverImmediately = 4;

        internal static readonly nint FrameDidChange =
            CFStringCreateWithCString(0, Encoding.UTF8.GetBytes("NSViewFrameDidChangeNotification\0"), 0x08000100);
        internal static readonly nint WindowDidMove =
            CFStringCreateWithCString(0, Encoding.UTF8.GetBytes("NSWindowDidMoveNotification\0"), 0x08000100);

        internal static nint Send(nint receiver, string selector) => objc_msgSend(receiver, Selector(selector));

        internal static nint SendWithInteger(nint receiver, string selector, nint value) =>
            objc_msgSend_integer(receiver, Selector(selector), value);

        internal static NSPoint PointToWindow(nint view, NSPoint point) =>
            objc_msgSend_convert(view, Selector("convertPoint:toView:"), point, 0);

        internal static NSPoint PointToScreen(nint window, NSPoint point) =>
            objc_msgSend_point(window, Selector("convertPointToScreen:"), point);

        private static nint Selector(string name) => sel_registerName(Encoding.UTF8.GetBytes(name + "\0"));

        [DllImport(LibObjc)] private static extern nint sel_registerName(byte[] name);
        [DllImport(LibObjc)] private static extern nint objc_msgSend(nint receiver, nint selector);
        [DllImport(LibObjc, EntryPoint = "objc_msgSend")]
        private static extern nint objc_msgSend_integer(nint receiver, nint selector, nint value);
        [DllImport(LibObjc, EntryPoint = "objc_msgSend")]
        private static extern NSPoint objc_msgSend_point(nint receiver, nint selector, NSPoint point);
        [DllImport(LibObjc, EntryPoint = "objc_msgSend")]
        private static extern NSPoint objc_msgSend_convert(nint receiver, nint selector, NSPoint point, nint view);

        [DllImport(CoreFoundation)] private static extern nint CFStringCreateWithCString(nint allocator, byte[] text, uint encoding);
        [DllImport(CoreFoundation)] internal static extern nint CFNotificationCenterGetLocalCenter();
        [DllImport(CoreFoundation)]
        internal static extern void CFNotificationCenterAddObserver(nint center, nint observer,
            delegate* unmanaged[Cdecl]<nint, nint, nint, nint, nint, void> callback, nint name, nint obj, nint behavior);
        [DllImport(CoreFoundation)]
        internal static extern void CFNotificationCenterRemoveObserver(nint center, nint observer, nint name, nint obj);
    }
}
