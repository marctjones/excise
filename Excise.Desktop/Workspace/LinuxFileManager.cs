using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Excise.Core;
using Excise.Objects;
using Microsoft.Extensions.Logging;
using Tmds.DBus.Protocol;

namespace Excise.App.Workspace;

/// <summary>
/// Selects a file in the desktop's file manager through <c>org.freedesktop.FileManager1</c> (#2716).
/// Where no file manager answers, <c>xdg-open</c> opens the folder without selecting the file.
/// </summary>
internal static class LinuxFileManager
{
    /// <summary>The file manager may have to start first.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    internal static async Task RevealAsync(string path, ILogger? logger)
    {
        try
        {
            if (await TryShowItemAsync(path, logger).ConfigureAwait(false))
                return;
            OpenFolder(path, logger);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            logger?.LogWarning(ex, "Could not reveal {Path} in the file manager", path);
        }
    }

    internal static async Task<bool> TryShowItemAsync(string path, ILogger? logger)
    {
        if (DBusAddress.Session is not { Length: > 0 } address)
            return false;
        try
        {
            using var connection = new DBusConnection(address);
            await connection.ConnectAsync().AsTask().WaitAsync(Timeout).ConfigureAwait(false);
            await connection.CallMethodAsync(ShowItems(connection, new Uri(path).AbsoluteUri)).WaitAsync(Timeout).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException or IOException)
        {
            logger?.LogInformation("No file manager answered over D-Bus: {Reason}", ex.Message);
            return false;
        }
    }

    private static MessageBuffer ShowItems(DBusConnection connection, string uri)
    {
        using var message = connection.GetMessageWriter();
        message.WriteMethodCallHeader(
            destination: "org.freedesktop.FileManager1", path: "/org/freedesktop/FileManager1",
            @interface: "org.freedesktop.FileManager1", member: "ShowItems", signature: "ass");
        message.WriteArray(new[] { uri });
        message.WriteString(string.Empty); // no startup id
        return message.CreateMessage();
    }

    internal static void OpenFolder(string path, ILogger? logger)
    {
        if (Path.GetDirectoryName(path) is not { Length: > 0 } folder)
            return;
        // Never from the current folder (#2708).
        if (ProgramPath.Find("xdg-open") is not { } program)
        {
            logger?.LogWarning("Could not reveal {Path}: no file manager answered and xdg-open is not installed", path);
            return;
        }
        using var _ = Process.Start(new ProcessStartInfo(program) { ArgumentList = { folder } });
    }
}
