using System;
using System.Collections.Generic;
using System.IO;

namespace Excise.App.Services;

/// <summary>
/// A file the app makes for its own use, alone in a new folder that only this user can read: the
/// PDF copy of an opened image (#2380), pages being dragged out (#2462), the version of a file that
/// was signed (#2558). Deleted when disposed, or
/// when the app exits.
/// </summary>
internal sealed class PrivateTempFile : IDisposable
{
    private static readonly HashSet<string> Folders = [];
    private readonly string _folder;

    static PrivateTempFile() => AppDomain.CurrentDomain.ProcessExit += (_, _) =>
    {
        lock (Folders)
        {
            foreach (var folder in Folders)
                Delete(folder);
        }
    };

    /// <param name="folderPrefix">Start of the folder's name in the system's temporary folder.</param>
    /// <param name="fileName">The file's name. The file is not created here.</param>
    public PrivateTempFile(string folderPrefix, string fileName)
    {
        // Readable by this user only, on every platform: the document may be private.
        _folder = Directory.CreateTempSubdirectory(folderPrefix).FullName;
        Path = System.IO.Path.Combine(_folder, fileName);
        lock (Folders)
            Folders.Add(_folder);
    }

    /// <summary>The path for a new file that another document window goes on using, so only the app's exit deletes it.</summary>
    internal static string CreateUntilExit(string folderPrefix, string fileName)
    {
#pragma warning disable CA2000 // Deleted on exit: disposing it here would delete the file while it is open.
        return new PrivateTempFile(folderPrefix, fileName).Path;
#pragma warning restore CA2000
    }

    public string Path { get; }

    /// <summary>Whether <paramref name="path"/> is one of these files, which will not outlive the app.</summary>
    internal static bool Owns(string path)
    {
        lock (Folders)
            return System.IO.Path.GetDirectoryName(path) is { } folder && Folders.Contains(folder);
    }

    public void Dispose()
    {
        lock (Folders)
        {
            if (Delete(_folder))
                Folders.Remove(_folder);
        }
    }

    private static bool Delete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // still being read; tried again when the app exits
        }
    }
}
