using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Excise.App.Services;

/// <summary>
/// macOS: present each frame as soon as it is rendered instead of waiting for the
/// next display refresh (#2517, #2526).
/// </summary>
/// <remarks>
/// <para>
/// Avalonia.Native renders on CVDisplayLink ticks into a <c>CAMetalLayer</c> with
/// <c>displaySyncEnabled = YES</c>, so a rendered frame waits for the following
/// refresh before WindowServer composites it: one 60 Hz frame more than AppKit apps.
/// Measured on the Mac runner (2026-12-21, NativeAOT, real keys, screen probe,
/// 2 runs per arm, Preview as control in the same session): page-turn first
/// change p50 IRS 63/65 -> 45/44 ms, scan 61/60 -> 45/47 ms; Preview 40 and 37.
/// <c>maximumDrawableCount = 2</c> changed nothing. In-app timings were unchanged,
/// so the saving is all in the present.
/// </para>
/// <para>
/// Frames are still paced by the display link, so the frame rate and the GPU work
/// do not change. A windowed layer is composited by WindowServer, which shows whole
/// frames; tearing is only possible where a layer is scanned out directly
/// (full screen). There is no Avalonia option for this: the layers are found through
/// the Objective-C runtime and the property set on each, on open and whenever the
/// window's size or state changes (a layer Avalonia replaces gets it again).
/// Preferences > Faster page turns (macOS) turns it off at run time
/// (<see cref="FasterPageTurns"/>); <c>EXCISE_METAL_VSYNC=1</c> keeps Avalonia's default
/// for the whole process, for measurement.
/// </para>
/// </remarks>
internal static class MacMetalPresent
{
    internal static bool Enabled { get; } =
        OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("EXCISE_METAL_VSYNC") != "1";

    private static bool _fasterPageTurns = true;

    /// <summary>
    /// The user's preference (on by default). Off presents every frame synced, as Avalonia
    /// does; the change applies to every open window at once.
    /// </summary>
    internal static bool FasterPageTurns
    {
        get => _fasterPageTurns;
        set
        {
            if (_fasterPageTurns == value)
                return;
            _fasterPageTurns = value;
            if (Enabled && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                foreach (var window in desktop.Windows)
                    Apply(window);
        }
    }

    /// <summary>Hook every window this process opens. Call once at start-up.</summary>
    internal static void Install()
    {
        if (!Enabled)
            return;
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => Attach(window), RoutingStrategies.Direct);
        // Continuous motion goes back to Avalonia's synced present (see remarks).
        InputElement.PointerWheelChangedEvent.AddClassHandler<Window>((window, _) => OnMotion(window),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.PointerTouchPadGestureMagnifyEvent.AddClassHandler<Window>((window, _) => OnMotion(window),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.PointerMovedEvent.AddClassHandler<Window>((window, e) =>
        {
            if (e.GetCurrentPoint(window).Properties.IsLeftButtonPressed)
                OnMotion(window);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    // A scroll, pinch or drag is in progress: present synced until it has been
    // quiet for GestureQuiet. Unsynced presents during continuous motion cost about
    // 25% more CPU and showed fewer distinct frames (Mac runner tear check,
    // 2026-12-21); the gain is for discrete steps such as page turns.
    private static readonly TimeSpan GestureQuiet = TimeSpan.FromMilliseconds(250);
    private static bool _gestureActive;
    private static DispatcherTimer? _gestureTimer;
    private static Window? _gestureWindow;

    private static void OnMotion(Window window)
    {
        _gestureWindow = window;
        if (_gestureTimer == null)
        {
            _gestureTimer = new DispatcherTimer { Interval = GestureQuiet };
            _gestureTimer.Tick += (_, _) =>
            {
                _gestureTimer.Stop();
                _gestureActive = false;
                if (_gestureWindow is { } w)
                    Apply(w);
            };
        }
        _gestureTimer.Stop();
        _gestureTimer.Start();
        if (_gestureActive)
            return;
        _gestureActive = true;
        Apply(window);
    }

    private static void Attach(Window window)
    {
        Apply(window);
        // The layer can be created with the first frame, after Opened.
        window.RequestAnimationFrame(_ => Dispatcher.UIThread.Post(() => Apply(window), DispatcherPriority.Background));
        window.Resized += (_, _) => Apply(window);
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty)
                Dispatcher.UIThread.Post(() => Apply(window), DispatcherPriority.Background);
        };
    }

    /// <summary>Layers set by the last <see cref="Apply"/> pass over all windows (diagnostics).</summary>
    internal static int LayersSet { get; private set; }

    private static void Apply(Window window) => Apply(window, sync: _gestureActive || !_fasterPageTurns);

    private static void Apply(Window window, bool sync)
    {
        var handle = window.TryGetPlatformHandle();
        if (handle == null || handle.Handle == IntPtr.Zero)
            return;
        IntPtr view = handle.HandleDescriptor == "NSWindow"
            ? Send(handle.Handle, Sel.ContentView)
            : handle.Handle;
        int set = 0;
        VisitView(view, sync, ref set, 0);
        LayersSet = set;
    }

    private static void VisitView(IntPtr view, bool sync, ref int set, int depth)
    {
        if (view == IntPtr.Zero || depth > 16)
            return;
        VisitLayer(Send(view, Sel.Layer), sync, ref set, 0);
        var subviews = Send(view, Sel.Subviews);
        ulong n = subviews == IntPtr.Zero ? 0 : SendU(subviews, Sel.Count);
        for (ulong i = 0; i < n; i++)
            VisitView(SendIndex(subviews, Sel.ObjectAtIndex, i), sync, ref set, depth + 1);
    }

    private static void VisitLayer(IntPtr layer, bool sync, ref int set, int depth)
    {
        if (layer == IntPtr.Zero || depth > 16)
            return;
        if (SendClass(layer, Sel.IsKindOfClass, Sel.MetalLayerClass) != 0)
        {
            byte wanted = sync ? (byte)1 : (byte)0;
            if (SendGetBool(layer, Sel.DisplaySyncEnabled) != wanted)
                SendSetBool(layer, Sel.SetDisplaySyncEnabled, wanted);
            set++;
        }
        var sublayers = Send(layer, Sel.Sublayers);
        ulong n = sublayers == IntPtr.Zero ? 0 : SendU(sublayers, Sel.Count);
        for (ulong i = 0; i < n; i++)
            VisitLayer(SendIndex(sublayers, Sel.ObjectAtIndex, i), sync, ref set, depth + 1);
    }

    private static class Sel
    {
        internal static readonly IntPtr ContentView = sel_registerName("contentView");
        internal static readonly IntPtr Layer = sel_registerName("layer");
        internal static readonly IntPtr Subviews = sel_registerName("subviews");
        internal static readonly IntPtr Sublayers = sel_registerName("sublayers");
        internal static readonly IntPtr Count = sel_registerName("count");
        internal static readonly IntPtr ObjectAtIndex = sel_registerName("objectAtIndex:");
        internal static readonly IntPtr IsKindOfClass = sel_registerName("isKindOfClass:");
        internal static readonly IntPtr DisplaySyncEnabled = sel_registerName("displaySyncEnabled");
        internal static readonly IntPtr SetDisplaySyncEnabled = sel_registerName("setDisplaySyncEnabled:");
        internal static readonly IntPtr MetalLayerClass = objc_getClass("CAMetalLayer");
    }

    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern ulong SendU(IntPtr receiver, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendIndex(IntPtr receiver, IntPtr selector, ulong index);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte SendClass(IntPtr receiver, IntPtr selector, IntPtr cls);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte SendGetBool(IntPtr receiver, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendSetBool(IntPtr receiver, IntPtr selector, byte value);
}
