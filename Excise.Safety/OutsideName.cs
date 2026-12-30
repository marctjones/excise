using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Safety;

/// <summary>Reads the names of files and addresses that a PDF points at.</summary>
internal static class OutsideName
{
    /// <summary>Endings that Windows, macOS or Linux run, or mount as a disk, when the file is opened.</summary>
    private static readonly HashSet<string> ProgramEndings = new(StringComparer.OrdinalIgnoreCase)
    {
        "exe", "com", "scr", "pif", "bat", "cmd", "ps1", "vbs", "vbe", "js", "jse", "wsf", "wsh", "hta", "msi", "msp",
        "msix", "appx", "jar", "jnlp", "lnk", "cpl", "dll", "reg", "scf", "chm", "gadget", "application", "library-ms",
        "settingcontent-ms", "iso", "img", "vhd", "vhdx", "app", "command", "dmg", "pkg", "deb", "rpm", "appimage", "desktop", "apk",
    };

    private static readonly HashSet<string> ProgramNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "pwsh", "mshta", "wscript", "cscript", "rundll32", "regsvr32", "certutil", "bitsadmin",
        "msiexec", "bash", "sh", "osascript", "python", "perl",
    };

    /// <summary>The file or address of a file specification (ISO 32000-2, 7.11), as written; null when there is none.</summary>
    public static string? OfFile(PdfDocument document, PdfObject? specification)
    {
        switch (document.Resolve(specification ?? PdfNull.Instance))
        {
            case PdfString text:
                return NullIfEmpty(text.Value);
            case PdfDictionary dictionary:
                foreach (var key in new[] { "UF", "F", "DOS", "Unix", "Mac" })
                    if (dictionary.ResolveString(document, key) is { Length: > 0 } name)
                        return name;
                return null;
            default:
                return null;
        }
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    /// <summary>The name is that of a program, script, installer or disk image.</summary>
    public static bool IsProgram(string name)
    {
        // Windows ignores spaces and dots at the end.
        name = name.TrimEnd(' ', '.', '\0');
        var file = name[(name.LastIndexOfAny(['/', '\\', ':']) + 1)..];
        var dot = file.LastIndexOf('.');
        if (dot < 0)
            return ProgramNames.Contains(file);
        // "www.example.com" is a web address, and people leave the http out.
        return ProgramEndings.Contains(file[(dot + 1)..]) && !file.StartsWith("www.", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A file on another computer. Windows signs in to it when it looks at the file, which gives away the user's
    /// name and a hash of the password (#2707).
    /// </summary>
    public static bool IsNetworkFile(string name)
    {
        var path = name.Trim().Replace('\\', '/');
        if (path.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            path = path["file:".Length..];
            // file:///C:/a names this computer, file://server/a and file://///server/a another.
            if (path.StartsWith("//localhost/", StringComparison.OrdinalIgnoreCase)
                || (path.StartsWith("///", StringComparison.Ordinal) && !path.StartsWith("////", StringComparison.Ordinal)))
                return false;
        }
        if (path.StartsWith("//?/", StringComparison.Ordinal) || path.StartsWith("//./", StringComparison.Ordinal))
            return path[4..].StartsWith("UNC/", StringComparison.OrdinalIgnoreCase);
        return path.StartsWith("//", StringComparison.Ordinal) || path.StartsWith("smb:", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>An address with a scheme, such as <c>https:</c> or <c>mailto:</c>, that is not a file's.</summary>
    public static bool IsAddress(string name)
    {
        name = name.Trim();
        var colon = name.IndexOf(':');
        // "C:" is a drive.
        return colon > 1 && char.IsAsciiLetter(name[0])
            && name.Take(colon).All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.')
            && !name.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            && !name.StartsWith("smb:", StringComparison.OrdinalIgnoreCase);
    }
}
