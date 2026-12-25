using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Excise.App.Workspace;

/// <summary>
/// Selects a file in Explorer with <c>SHOpenFolderAndSelectItems</c> (#2716). Call it on the UI thread,
/// where COM is initialised.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsFileManager
{
    internal static void Reveal(string path)
    {
        Marshal.ThrowExceptionForHR(SHParseDisplayName(path, 0, out var item, 0, 0));
        try
        {
            // With no children listed, the item itself is selected in its folder.
            Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(item, 0, 0, 0));
        }
        finally
        {
            ILFree(item);
        }
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHParseDisplayName(string name, nint bindContext, out nint item, uint wanted, nint found);

    [LibraryImport("shell32.dll")]
    private static partial int SHOpenFolderAndSelectItems(nint folder, uint count, nint children, uint flags);

    [LibraryImport("shell32.dll")]
    private static partial void ILFree(nint item);
}
