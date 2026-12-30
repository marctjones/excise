using System;
using System.IO;
using Excise.Objects;
using Microsoft.Extensions.Logging;

namespace Excise.App.Workspace;

/// <summary>
/// "Reveal in Finder" / "Show in Explorer" for a document tab (#1554, #2716): the system's file manager
/// opens the folder with the file selected. macOS and Windows are asked through their own calls, Linux
/// over D-Bus, so a file name is never part of a command.
/// </summary>
internal sealed class DesktopFileManager(ILogger logger) : IFileManager
{
    public void Reveal(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return;

        path = Path.GetFullPath(path);
        try
        {
            if (OperatingSystem.IsMacOS())
                MacFileManager.Reveal(path);
            else if (OperatingSystem.IsWindows())
                WindowsFileManager.Reveal(path);
            else if (OperatingSystem.IsLinux())
                _ = LinuxFileManager.RevealAsync(path, logger);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            logger.LogWarning(ex, "Could not reveal {Path} in the file manager", path);
        }
    }
}
