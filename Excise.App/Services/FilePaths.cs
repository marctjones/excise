namespace Excise.App.Services;

internal static class FilePaths
{
    /// <summary>Whether both name one file, by the rules of the system for upper and lower case.</summary>
    internal static bool AreSame(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            return false;
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), comparison);
    }
}
