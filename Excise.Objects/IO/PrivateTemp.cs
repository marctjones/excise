using System;
using System.IO;

namespace Excise.Objects.IO;

/// <summary>
/// A temporary directory only the current user can enter (#2096, SEC-004..007).
/// <para>
/// Excise stages document-derived data on disk for helper tools: the document
/// being redacted, rendered pages, decoded images. In the shared system temp
/// directory those files get the default mode (usually 0644 on Linux), so another
/// local user could list the directory and read them. Here every file lives under
/// one directory made by <see cref="Directory.CreateTempSubdirectory(string?)"/>:
/// a random name, created with mode 0700 on Unix, so nothing in it is reachable
/// by anyone else even though the files themselves keep default modes. On
/// Windows and macOS the system temp path is already per user.
/// </para>
/// <para>
/// The root is made on first use and removed when the process exits, so a normal
/// exit leaves nothing behind. After a crash it stays, unreadable by others, and
/// its random name keeps it from being predicted or pre-created by an attacker.
/// </para>
/// </summary>
public static class PrivateTemp
{
    private static readonly Lazy<string> s_root = new(CreateRoot);

    /// <summary>The private directory. Use it where code used <c>Path.GetTempPath()</c>.</summary>
    public static string Root => s_root.Value;

    private static string CreateRoot()
    {
        var directory = Directory.CreateTempSubdirectory("excise-");
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { directory.Delete(recursive: true); }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { /* best effort at exit; the directory is private either way */ }
        };
        return directory.FullName;
    }
}
