using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Excise.App.Services;

/// <summary>
/// Stops AppKit adding its own "Enter Full Screen" to the View menu, which already has Excise's
/// Full Screen (#2316). AppKit decides once, from the user default
/// <c>NSFullScreenMenuItemEverywhere</c>, so this runs before Avalonia starts the application.
/// The window's green button is not affected.
/// </summary>
internal static unsafe class MacFullScreenMenuItem
{
    /// <summary>Write the default. No-op off macOS, and when a call cannot be resolved.</summary>
    internal static void Suppress()
    {
        if (!OperatingSystem.IsMacOS() ||
            !NativeLibrary.TryLoad("/System/Library/Frameworks/Foundation.framework/Foundation", out _) ||
            !NativeLibrary.TryLoad("/usr/lib/libobjc.A.dylib", out var objc) ||
            !NativeLibrary.TryGetExport(objc, "objc_getClass", out var getClass) ||
            !NativeLibrary.TryGetExport(objc, "sel_registerName", out var registerName) ||
            !NativeLibrary.TryGetExport(objc, "objc_msgSend", out var msgSend) ||
            !NativeLibrary.TryGetExport(objc, "objc_autoreleasePoolPush", out var poolPush) ||
            !NativeLibrary.TryGetExport(objc, "objc_autoreleasePoolPop", out var poolPop))
            return;

        var pool = ((delegate* unmanaged[Cdecl]<nint>)poolPush)();
        try
        {
            var defaults = ((delegate* unmanaged[Cdecl]<nint, nint, nint>)msgSend)(
                Named(getClass, "NSUserDefaults"), Named(registerName, "standardUserDefaults"));
            nint key;
            fixed (byte* name = Encoding.UTF8.GetBytes("NSFullScreenMenuItemEverywhere\0"))
                key = ((delegate* unmanaged[Cdecl]<nint, nint, byte*, nint>)msgSend)(
                    Named(getClass, "NSString"), Named(registerName, "stringWithUTF8String:"), name);
            if (defaults != 0 && key != 0)
                ((delegate* unmanaged[Cdecl]<nint, nint, byte, nint, void>)msgSend)(
                    defaults, Named(registerName, "setBool:forKey:"), 0, key);
        }
        finally
        {
            ((delegate* unmanaged[Cdecl]<nint, void>)poolPop)(pool);
        }
    }

    private static nint Named(nint function, string name)
    {
        fixed (byte* p = Encoding.UTF8.GetBytes(name + "\0"))
            return ((delegate* unmanaged[Cdecl]<byte*, nint>)function)(p);
    }
}
