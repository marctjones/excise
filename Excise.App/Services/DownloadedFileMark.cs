using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Excise.App.Services;

/// <summary>
/// Marks a file saved out of a PDF as downloaded (#2683), as a browser or mail program does, so the
/// system can warn before it runs a program that came attached to a document.
/// </summary>
/// <remarks>
/// Every attachment is marked, not only those of a PDF that carries the mark itself: the mark is
/// easily lost on the way, for example in a zip file. Linux has no common equivalent.
/// </remarks>
internal static partial class DownloadedFileMark
{
    /// <summary>The extended attribute macOS reads.</summary>
    internal const string MacAttribute = "com.apple.quarantine";

    /// <summary>The alternate data stream Windows reads.</summary>
    internal const string WindowsStream = ":Zone.Identifier";

    /// <summary>Best effort: the file is saved whether or not its disk can hold the mark.</summary>
    public static void Apply(string path, ILogger logger)
    {
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                // Flags (downloaded, not yet approved by the user), time, program, no event id.
                var value = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture,
                    $"0081;{DateTimeOffset.UtcNow.ToUnixTimeSeconds():x8};Excise;"));
                if (SetExtendedAttribute(path, MacAttribute, value, (nuint)value.Length, position: 0, options: 0) != 0)
                    logger.LogWarning("Could not mark {Path} as downloaded: error {Error}", path, Marshal.GetLastPInvokeError());
            }
            else if (OperatingSystem.IsWindows())
            {
                // Zone 3 is the internet.
                File.WriteAllText(path + WindowsStream, "[ZoneTransfer]\r\nZoneId=3\r\n");
            }
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            logger.LogWarning(ex, "Could not mark {Path} as downloaded", path);
        }
    }

    [LibraryImport("libc", EntryPoint = "setxattr", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetExtendedAttribute(
        string path, string name, byte[] value, nuint size, uint position, int options);
}
