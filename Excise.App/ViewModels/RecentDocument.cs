using System;
using System.IO;

namespace Excise.App.ViewModels;

/// <summary>One recent file on the start screen (#2547): its name, and the folder that holds it.</summary>
internal sealed record RecentDocument(string Path, string Name, string Folder)
{
    /// <summary>What a screen reader says for the row.</summary>
    public string AccessibleName => UiText.Format(Strings.OpenIn, Name, Folder);

    public static RecentDocument FromPath(string path)
    {
        var folder = System.IO.Path.GetDirectoryName(path) ?? string.Empty;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        // The home folder is the long, unchanging part of nearly every path; ~ is how macOS and Linux write it.
        if (!OperatingSystem.IsWindows() && home.Length > 1
            && (folder == home || folder.StartsWith(home + "/", StringComparison.Ordinal)))
        {
            folder = "~" + folder[home.Length..];
        }

        return new RecentDocument(path, System.IO.Path.GetFileName(path), folder);
    }
}
