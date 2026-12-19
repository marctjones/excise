using System.Diagnostics;
using System.Text.RegularExpressions;
using AwesomeAssertions;

namespace Excise.Core.Tests.Repository;

/// <summary>
/// No source file may be gitignored, and none may be binary to grep.
///
/// <para>.gitignore once held an unanchored <c>coverage/</c>, which matched Excise.App.Tests/UI/Coverage/ and made
/// three new source files invisible to git: <c>git add -A</c> added nothing, the local build was green because the
/// files were on disk, and the commit looked complete. A pattern meant for build output that also matches something
/// we wrote fails silently and loses work. The fix is usually to anchor the pattern (<c>/coverage/</c>).</para>
///
/// <para>A literal control byte inside a C# string compiles, but text tools then treat the file as binary and skip
/// it. The #1029 audit found a redaction leak test in that state. Use a C# escape (<c>\u0001</c>) instead.</para>
/// </summary>
public class NoIgnoredSourcesTests
{
    // Extensions we author, including the checked-in baselines and manifests (.json, .tsv).
    private static readonly Regex SourceExtension = new(
        @"\.(cs|axaml|xaml|csproj|sln|slnf|props|targets|sh|ps1|bat|py|tsv|json|md|yml|yaml|resx)$", RegexOptions.Compiled);
    // Generated or vendored content, matched from the FRONT of the path: artifacts/ is exempt,
    // Excise.Core/artifacts-doc/ is not.
    private static readonly Regex OutputPrefix = new(
        @"^(artifacts|logs|dist|dist-[^/]*|coverage|coverage-report|coverage-results|publish|" +
        @"output|test-output|screenshots|test-pdfs|packages|\.claude|\.fuzz|\.vs|\.idea|\.wiki|" +
        @"tools/vendor|tools/\.store|node_modules)/", RegexOptions.Compiled);
    // Per-project build output, at any depth.
    private static readonly Regex BuildDirectory = new(@"(^|/)(bin|obj|TestResults|__pycache__)/", RegexOptions.Compiled);
    // Per-test tool sidecars written beside the test file: not authored.
    private static readonly Regex Allowed = new(@"\.cs\.json$", RegexOptions.Compiled);

    /// <summary>True when an ignored path looks like something we wrote and is not in an output location.</summary>
    internal static bool IsLostSource(string path) =>
        SourceExtension.IsMatch(path) && !OutputPrefix.IsMatch(path) && !BuildDirectory.IsMatch(path) && !Allowed.IsMatch(path);

    internal static bool HasControlBytes(ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
            if (b < 9 || b is 11 or 12 || (b > 13 && b < 32)) return true;
        return false;
    }

    private static string[] Git(params string[] args)
    {
        var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = RepoText.Root };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        p.ExitCode.Should().Be(0, $"git {string.Join(' ', args)} failed: {stderr.Result}");
        return stdout.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public void NoSourceFileIsGitignored()
    {
        var lost = Git("ls-files", "--others", "--ignored", "--exclude-standard").Where(IsLostSource).ToList();
        lost.Should().BeEmpty("these would never be committed; find the rule with git check-ignore -v <path> and anchor it");
    }

    [Fact]
    public void NoTrackedSourceFileContainsControlBytes()
    {
        var tracked = Git("ls-files", "*.cs", "*.sh", "*.md", "*.axaml", "*.csproj", "*.props", "*.targets");
        tracked.Should().NotBeEmpty();
        var binary = tracked.Where(p => File.Exists(Path.Combine(RepoText.Root, p))
                                        && HasControlBytes(File.ReadAllBytes(Path.Combine(RepoText.Root, p)))).ToList();
        binary.Should().BeEmpty("text tools skip these files as binary; replace the literal byte with a C# escape");
    }

    [Theory]
    [InlineData("Excise.App.Tests/UI/Coverage/GuiCoverageTests.cs", true)]
    [InlineData("Excise.Core/artifacts-doc/notes.md", true)]
    [InlineData("tests/new-baseline.json", true)]
    [InlineData("artifacts/report.json", false)]
    [InlineData("coverage/coverage.cobertura.json", false)]
    [InlineData("Excise.Core/obj/project.assets.json", false)]
    [InlineData("Excise.Core.Tests/Foo.cs.json", false)]
    [InlineData("Excise.Core/icon.png", false)]
    public void IgnoredPathClassification(string path, bool lost) => IsLostSource(path).Should().Be(lost);

    [Fact]
    public void ControlBytes_AreDetected_ButTabsAndNewlinesAreNot()
    {
        HasControlBytes("a\tb\r\nc"u8).Should().BeFalse();
        HasControlBytes("a\u0001b"u8).Should().BeTrue();
    }
}
