namespace Excise.Core;

/// <summary>
/// Finds the helper programs excise starts (#2708). <c>Process.Start</c> looks for a bare name in the
/// current folder before <c>PATH</c>, so a program planted beside a PDF could run in place of the real one.
/// Every place that starts a program gets its full path here first.
/// </summary>
internal static class ProgramPath
{
    /// <summary>
    /// The full path of <paramref name="program"/>, or null when it is not installed. A full path is
    /// returned as it is. A name is looked for in the Windows system folders and then in <c>PATH</c>,
    /// never in the current folder, so empty and relative <c>PATH</c> entries are skipped.
    /// </summary>
    internal static string? Find(string program)
    {
        if (Path.IsPathFullyQualified(program))
            return program;
        if (program.Length == 0 || Path.GetFileName(program) != program)
            return null;

        var file = OperatingSystem.IsWindows() && !Path.HasExtension(program) ? program + ".exe" : program;
        foreach (var folder in Folders())
        {
            if (!Path.IsPathFullyQualified(folder))
                continue;
            var path = Path.Combine(folder, file);
            if (IsProgram(path))
                return path;
        }
        return null;
    }

    private static IEnumerable<string> Folders()
    {
        if (OperatingSystem.IsWindows())
        {
            yield return Environment.SystemDirectory;
            yield return Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        }
        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            yield return OperatingSystem.IsWindows() ? entry.Trim().Trim('"') : entry;
    }

    private static bool IsProgram(string path)
    {
        const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        try
        {
            return File.Exists(path) && (OperatingSystem.IsWindows() || (File.GetUnixFileMode(path) & execute) != 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
