using Excise.TestSupport;

namespace Excise.Core.Tests.Repository;

/// <summary>Reads the checkout's own source files for the tests in this folder.</summary>
internal static class RepoText
{
    public static string Root => TestRepoLayout.LocalCheckoutRoot
        ?? throw new InvalidOperationException($"no repository checkout above {AppContext.BaseDirectory}");

    public static string RelativePath(string absolute) =>
        Path.GetRelativePath(Root, absolute).Replace('\\', '/');

    /// <summary>Files under a repo-relative directory, skipping bin/ and obj/, as (repo-relative path, text).</summary>
    public static List<(string Path, string Text)> Files(string directory, string pattern, bool recursive = true)
    {
        var dir = Path.Combine(Root, directory);
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException(dir);
        var sep = Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(dir, pattern, recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
            .Where(p => !p.Contains($"{sep}bin{sep}") && !p.Contains($"{sep}obj{sep}"))
            .OrderBy(p => p, StringComparer.Ordinal)
            .Select(p => (RelativePath(p), File.ReadAllText(p)))
            .ToList();
    }

    /// <summary>Replace XML comments with spaces, keeping newlines so line numbers still match.</summary>
    public static string BlankXmlComments(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, "<!--.*?-->",
            m => new string(m.Value.Select(c => c == '\n' ? '\n' : ' ').ToArray()),
            System.Text.RegularExpressions.RegexOptions.Singleline);

    public static int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;
}
