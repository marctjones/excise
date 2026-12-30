using Excise.App.Models;
using Microsoft.Extensions.Logging;
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Excise.App.Services;

/// <summary>
/// Hands the Appearance preference to AppKit as <c>NSApp.appearance</c> (#2483), so the
/// system Save, Open and Print panels match Excise when it is set to Light or Dark while
/// macOS is the other way. Avalonia's theme variant restyles Excise's own windows only;
/// the system panels follow the application's appearance. Match system clears it
/// (<c>setAppearance:nil</c>), which hands the choice back to macOS.
/// </summary>
/// <remarks>
/// OS integration, so platform code (Marc's UI rule, 2026-12-21). Bound the same way as
/// <see cref="MacFilePanelAccessoryCleanup"/>: <see cref="NativeLibrary"/> and function
/// pointers, main thread only, <c>respondsToSelector:</c> before every send, NSApp read
/// from its exported global (never created), every failure caught and logged once.
/// </remarks>
internal static unsafe class MacAppAppearance
{
    private const string LibObjcPath = "/usr/lib/libobjc.A.dylib";
    private const string LibSystemPath = "/usr/lib/libSystem.B.dylib";
    private const string AppKitPath = "/System/Library/Frameworks/AppKit.framework/AppKit";

    private static readonly object ApiGate = new();
    private static bool s_apiResolved;
    private static bool s_apiAvailable;
    private static int s_failureLogged;

    private static delegate* unmanaged[Cdecl]<byte*, nint> s_getClass;
    private static delegate* unmanaged[Cdecl]<byte*, nint> s_registerName;
    private static delegate* unmanaged[Cdecl]<nint> s_poolPush;
    private static delegate* unmanaged[Cdecl]<nint, void> s_poolPop;
    private static delegate* unmanaged[Cdecl]<int> s_pthreadMainNp;
    private static nint s_msgSend;

    /// <summary>The AppKit appearance name for <paramref name="mode"/>; null hands the choice to macOS.</summary>
    internal static string? AppearanceNameFor(AppearanceMode mode) => mode switch
    {
        AppearanceMode.Light => "NSAppearanceNameAqua",
        AppearanceMode.Dark => "NSAppearanceNameDarkAqua",
        _ => null,
    };

    /// <summary>Set <c>NSApp.appearance</c> for <paramref name="mode"/>. False when it could not.</summary>
    internal static bool Apply(AppearanceMode mode, ILogger? logger)
    {
        if (!OperatingSystem.IsMacOS())
            return false;
        try
        {
            if (!TryResolveApi() || s_pthreadMainNp() == 0)
                return false;

            var pool = s_poolPush();
            try
            {
                var app = ReadNSApp();
                var setAppearance = Selector("setAppearance:");
                if (app == 0 || !RespondsTo(app, setAppearance))
                    return false;

                nint appearance = 0;
                if (AppearanceNameFor(mode) is { } name)
                {
                    var cls = Class("NSAppearance");
                    var named = Selector("appearanceNamed:");
                    var nsName = NSString(name);
                    if (cls == 0 || nsName == 0 || !RespondsTo(cls, named))
                        return false;
                    appearance = ((delegate* unmanaged[Cdecl]<nint, nint, nint, nint>)s_msgSend)(cls, named, nsName);
                    if (appearance == 0)
                        return false;
                }

                ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)s_msgSend)(app, setAppearance, appearance);
                return true;
            }
            finally
            {
                s_poolPop(pool);
            }
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            if (Interlocked.Exchange(ref s_failureLogged, 1) == 0)
                logger?.LogWarning(ex, "Setting the macOS app appearance failed (#2483); later failures are not logged");
            return false;
        }
    }

    private static bool TryResolveApi()
    {
        lock (ApiGate)
        {
            if (s_apiResolved)
                return s_apiAvailable;
            s_apiResolved = true;

            if (!NativeLibrary.TryLoad(LibObjcPath, out var objc) ||
                !NativeLibrary.TryLoad(LibSystemPath, out var system))
                return false;

            if (!Export(objc, "objc_getClass", out var getClass) ||
                !Export(objc, "sel_registerName", out var registerName) ||
                !Export(objc, "objc_msgSend", out var msgSend) ||
                !Export(objc, "objc_autoreleasePoolPush", out var poolPush) ||
                !Export(objc, "objc_autoreleasePoolPop", out var poolPop) ||
                !Export(system, "pthread_main_np", out var pthreadMainNp))
                return false;

            s_getClass = (delegate* unmanaged[Cdecl]<byte*, nint>)getClass;
            s_registerName = (delegate* unmanaged[Cdecl]<byte*, nint>)registerName;
            s_msgSend = msgSend;
            s_poolPush = (delegate* unmanaged[Cdecl]<nint>)poolPush;
            s_poolPop = (delegate* unmanaged[Cdecl]<nint, void>)poolPop;
            s_pthreadMainNp = (delegate* unmanaged[Cdecl]<int>)pthreadMainNp;
            s_apiAvailable = true;
            return true;
        }

        static bool Export(nint lib, string name, out nint address) =>
            NativeLibrary.TryGetExport(lib, name, out address) && address != 0;
    }

    private static nint ReadNSApp()
    {
        if (!NativeLibrary.TryLoad(AppKitPath, out var appKit) ||
            !NativeLibrary.TryGetExport(appKit, "NSApp", out var slot) ||
            slot == 0)
            return 0;
        return *(nint*)slot;
    }

    private static nint Class(string name) => CallWithUtf8(name, s_getClass);

    private static nint Selector(string name) => CallWithUtf8(name, s_registerName);

    private static nint NSString(string value)
    {
        var cls = Class("NSString");
        var sel = Selector("stringWithUTF8String:");
        if (cls == 0 || !RespondsTo(cls, sel))
            return 0;

        int length = Encoding.UTF8.GetByteCount(value);
        Span<byte> buffer = length < 128 ? stackalloc byte[length + 1] : new byte[length + 1];
        Encoding.UTF8.GetBytes(value, buffer);
        buffer[length] = 0;
        fixed (byte* p = buffer)
            return ((delegate* unmanaged[Cdecl]<nint, nint, byte*, nint>)s_msgSend)(cls, sel, p);
    }

    private static bool RespondsTo(nint receiver, nint selector)
    {
        var selRespondsTo = Selector("respondsToSelector:");
        return ((delegate* unmanaged[Cdecl]<nint, nint, nint, byte>)s_msgSend)(receiver, selRespondsTo, selector) != 0;
    }

    private static nint CallWithUtf8(string value, delegate* unmanaged[Cdecl]<byte*, nint> fn)
    {
        int length = Encoding.UTF8.GetByteCount(value);
        Span<byte> buffer = length < 128 ? stackalloc byte[length + 1] : new byte[length + 1];
        Encoding.UTF8.GetBytes(value, buffer);
        buffer[length] = 0;
        fixed (byte* p = buffer)
            return fn(p);
    }
}
