using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Excise.App.Automation;

/// <summary>
/// Holds an <c>NSProcessInfo</c> activity assertion so macOS App Nap does not coalesce this
/// process's timers while the UI-stall monitor measures (#2078). A backgrounded scenario run
/// otherwise sees its 50 ms heartbeat arrive every ~250 ms and reports a false 200 ms stall in
/// idle steps. The assertion is user-initiated and latency-critical, and allows idle system
/// sleep. It is held only between construction and <see cref="Dispose"/>; a monitor that is not
/// running never creates one, so users are unaffected. No-op off macOS, and when any Objective-C
/// call cannot be resolved (nothing throws).
/// </summary>
internal sealed unsafe class MacAppNapOptOut : IDisposable
{
    private const string LibObjcPath = "/usr/lib/libobjc.A.dylib";

    // NSActivityUserInitiatedAllowingIdleSystemSleep | NSActivityLatencyCritical
    private const ulong Options = 0x00EFFFFFUL | 0xFF00000000UL;

    private nint _processInfo;
    private nint _token;

    /// <summary>Begin the assertion on macOS; elsewhere returns an inert instance.</summary>
    internal static MacAppNapOptOut Begin(string reason)
    {
        var optOut = new MacAppNapOptOut();
        if (OperatingSystem.IsMacOS())
        {
            try { optOut.BeginCore(reason); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                // Objective-C runtime not callable: the monitor still works, without the opt-out.
            }
        }
        return optOut;
    }

    internal bool IsHeld => _token != 0;

    private void BeginCore(string reason)
    {
        if (!NativeLibrary.TryLoad(LibObjcPath, out var objc) ||
            !NativeLibrary.TryGetExport(objc, "objc_getClass", out var getClass) ||
            !NativeLibrary.TryGetExport(objc, "sel_registerName", out var registerName) ||
            !NativeLibrary.TryGetExport(objc, "objc_msgSend", out var msgSend) ||
            !NativeLibrary.TryGetExport(objc, "objc_autoreleasePoolPush", out var poolPush) ||
            !NativeLibrary.TryGetExport(objc, "objc_autoreleasePoolPop", out var poolPop))
            return;

        var getClassFn = (delegate* unmanaged[Cdecl]<byte*, nint>)getClass;
        var selFn = (delegate* unmanaged[Cdecl]<byte*, nint>)registerName;
        var push = (delegate* unmanaged[Cdecl]<nint>)poolPush;
        var pop = (delegate* unmanaged[Cdecl]<nint, void>)poolPop;

        nint Cls(string n) { var b = Encoding.UTF8.GetBytes(n + "\0"); fixed (byte* p = b) return getClassFn(p); }
        nint Sel(string n) { var b = Encoding.UTF8.GetBytes(n + "\0"); fixed (byte* p = b) return selFn(p); }

        var pool = push();
        try
        {
            var send = (delegate* unmanaged[Cdecl]<nint, nint, nint>)msgSend;
            var sendStr = (delegate* unmanaged[Cdecl]<nint, nint, byte*, nint>)msgSend;
            var sendBegin = (delegate* unmanaged[Cdecl]<nint, nint, ulong, nint, nint>)msgSend;

            var processInfo = send(Cls("NSProcessInfo"), Sel("processInfo"));
            var nsString = Cls("NSString");
            if (processInfo == 0 || nsString == 0) return;

            var utf8 = Encoding.UTF8.GetBytes(reason + "\0");
            nint reasonStr;
            fixed (byte* p = utf8) reasonStr = sendStr(nsString, Sel("stringWithUTF8String:"), p);
            if (reasonStr == 0) return;

            var token = sendBegin(processInfo, Sel("beginActivityWithOptions:reason:"), Options, reasonStr);
            if (token == 0) return;

            // The token is autoreleased; keep it alive until Dispose ends the activity.
            _token = send(token, Sel("retain"));
            _processInfo = send(processInfo, Sel("retain"));
        }
        finally
        {
            pop(pool);
        }
    }

    public void Dispose()
    {
        var token = _token;
        var processInfo = _processInfo;
        _token = 0;
        _processInfo = 0;
        if (token == 0 || processInfo == 0) return;

        if (!NativeLibrary.TryLoad(LibObjcPath, out var objc) ||
            !NativeLibrary.TryGetExport(objc, "sel_registerName", out var registerName) ||
            !NativeLibrary.TryGetExport(objc, "objc_msgSend", out var msgSend))
            return;

        var selFn = (delegate* unmanaged[Cdecl]<byte*, nint>)registerName;
        nint Sel(string n) { var b = Encoding.UTF8.GetBytes(n + "\0"); fixed (byte* p = b) return selFn(p); }
        var sendObj = (delegate* unmanaged[Cdecl]<nint, nint, nint, void>)msgSend;
        var send = (delegate* unmanaged[Cdecl]<nint, nint, void>)msgSend;

        sendObj(processInfo, Sel("endActivity:"), token);
        send(token, Sel("release"));
        send(processInfo, Sel("release"));
    }
}
