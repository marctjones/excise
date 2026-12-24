using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Excise.App.Workspace;

/// <summary>Selects a file in Finder with <c>-[NSWorkspace activateFileViewerSelectingURLs:]</c> (#2716).</summary>
[SupportedOSPlatform("macos")]
internal static partial class MacFileManager
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    internal static void Reveal(string path)
    {
        var pool = Send(Send(objc_getClass("NSAutoreleasePool"), sel_registerName("alloc")), sel_registerName("init"));
        try
        {
            var name = SendText(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), path);
            var url = Send(objc_getClass("NSURL"), sel_registerName("fileURLWithPath:"), name);
            var urls = Send(objc_getClass("NSArray"), sel_registerName("arrayWithObject:"), url);
            var workspace = Send(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
            if (url == 0 || urls == 0 || workspace == 0)
                throw new InvalidOperationException("Finder could not be asked to show the file.");
            Send(workspace, sel_registerName("activateFileViewerSelectingURLs:"), urls);
        }
        finally
        {
            Send(pool, sel_registerName("drain"));
        }
    }

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector, nint argument);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint SendText(nint receiver, nint selector, string argument);
}
