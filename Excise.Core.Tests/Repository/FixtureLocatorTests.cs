using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.TestSupport;

namespace Excise.Core.Tests.Repository;

/// <summary>
/// Test code finds fixtures and corpora through ONE locator, <see cref="TestRepoLayout"/>, and every theory whose
/// rows come from a gitignored corpus has a collected-row floor in CorpusRowFloorGateTests.
///
/// <para>#1527: three redaction gates ran 2 of 195 assertions in every git-worktree session for a month. Thirteen
/// test files each walked up N directories looking for test-pdfs/, the bound differed per copy, and from a worktree
/// the corpora are 7 levels up. The theory rows enumerate the corpus at discovery, so they were never collected:
/// not failed, not skipped, and the run was green. #1706: a walk anchored on ".git" or "excise.sln" stops at the
/// worktree root, which holds only tracked files. #1768: an unbounded walk to the first ancestor holding a tracked
/// directory, then a gitignored one from there (13 corpus files became 3). #1756: "../../../../test-pdfs/..."
/// literals, relative to the test host's working directory.</para>
/// </summary>
public class FixtureLocatorTests
{
    private const string LayoutPath = "Excise.TestSupport/TestSupport/TestRepoLayout.cs";
    private const string RegistryPath = "Excise.Rendering.Tests/Differential/CorpusRowFloorGateTests.cs";
    // This file holds the planted defects below; it is the checker, not a locator.
    private const string SelfPath = "Excise.Core.Tests/Repository/FixtureLocatorTests.cs";
    // The hand-rolled-walk check (#1768) is enforced here; other projects are not yet clean (#1775).
    private static readonly string[] StrictProjects = { "Excise.App.Tests/" };

    private const string Corpus =
        "(smoke|federal|pdfjs|pdfium|verapdf-corpus|itext|poppler|isartor|altona|ghent|pdfua|samples|local-real-world|redaction-adversarial|redaction-synthetic|baselines)";
    private static readonly Regex Bounded = new(
        @"for *\([^;]*= *0; *[A-Za-z_]+ *< *[0-9]+ *(&&[^;]*(dir|directory|d|folder)[^;]*!= *null)? *;[^)]*\)");
    private static readonly Regex BoundedShape = new(@"up *<|(&&[^;]*(dir|directory|folder)[^;]*!= *null)");
    private static readonly Regex Anchor = new(@"""(\.git|excise\.sln)""");
    private static readonly Regex CommentLine = new(@"^\s*(//|/\*|\*)");
    private static readonly Regex Builder = new(@"CreateDirectory|WriteAll");
    private static readonly Regex Chain = new(@"""\.\.""\s*,\s*""\.\.""|""\.\./\.\.""");
    private static readonly Regex CorpusName = new($@"""{Corpus}""|test-pdfs/{Corpus}");
    private static readonly Regex WalkStep = new(
        @"=\s*[A-Za-z_][A-Za-z0-9_.]*\.Parent[\s;)]|Directory\.GetParent\(|^\s*[A-Za-z_][A-Za-z0-9_]*\s*=\s*Path\.GetDirectoryName\(");
    private static readonly Regex LiteralChain = new(
        @"""(\.\.(/|\\+)){2,}(test-pdfs|tests|tools|docs|scripts|Excise\.[A-Za-z0-9.]+)(/|\\|"")");
    private static readonly Regex GitignoredCorpus = new($"test-pdfs/{Corpus}");

    /// <summary>Every violation in a set of test files, each naming its kind and file.</summary>
    internal static List<string> Scan(IReadOnlyCollection<(string Path, string Text)> files)
    {
        var failures = new List<string>();
        var byPath = files.ToDictionary(f => f.Path, f => f.Text);
        if (!byPath.ContainsKey(LayoutPath))
            failures.Add($"missing shared locator: {LayoutPath} (#1527's fix is ONE locator, not a larger bound)");
        if (!byPath.TryGetValue(RegistryPath, out var registry))
            failures.Add($"missing collected-row floor registry: {RegistryPath}");
        else if (!registry.Contains("TestRepoLayout", StringComparison.Ordinal))
            failures.Add($"{RegistryPath} must resolve corpora through TestRepoLayout, independently of the classes it checks");

        foreach (var (path, text) in files)
        {
            if (path is SelfPath) continue;
            var isLayout = path.EndsWith("TestSupport/TestRepoLayout.cs", StringComparison.Ordinal)
                           || path.EndsWith("TestSupport/TestRepoLayoutTests.cs", StringComparison.Ordinal);
            var strict = StrictProjects.Any(p => path.StartsWith(p, StringComparison.Ordinal));
            var lines = text.Split('\n');
            var walkReported = false;
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var at = $"{path}:{i + 1}";
                if (Bounded.IsMatch(line) && BoundedShape.IsMatch(line))
                    failures.Add($"bounded upward directory walk (#1527): {at}; use TestRepoLayout.FindFile/FindDirectory");
                if (line.Contains("Repeat(\"..\", ", StringComparison.Ordinal))
                    failures.Add($"'..' counted by hand: {at}; use TestRepoLayout");
                if (isLayout || CommentLine.IsMatch(line)) continue;
                if (Anchor.IsMatch(line) && !Builder.IsMatch(line))
                    failures.Add($"walk anchored on .git or excise.sln (#1706): {at}; in a worktree it misses the gitignored corpora");
                if (LiteralChain.IsMatch(line) && !Builder.IsMatch(line))
                    failures.Add($"string-literal '../' chain (#1756): {at}; use TestRepoLayout.FindFile with a repo-relative path");
                if (strict && Chain.IsMatch(line))
                    failures.Add($"hand-rolled corpus locator, chain (#1768): {at}");
                if (strict && !walkReported && WalkStep.IsMatch(line) && !line.Contains(".Parent as ", StringComparison.Ordinal)
                    && !text.Contains("TestRepoLayout", StringComparison.Ordinal) && CorpusName.IsMatch(text))
                {
                    failures.Add($"hand-rolled corpus locator, walk (#1768): {at}");
                    walkReported = true;
                }
            }

            if (path != RegistryPath && text.Contains("TheoryData", StringComparison.Ordinal)
                && (text.Contains("EnumerateFiles", StringComparison.Ordinal) || text.Contains("GetFiles", StringComparison.Ordinal))
                && GitignoredCorpus.IsMatch(text))
            {
                var cls = Path.GetFileNameWithoutExtension(path);
                if (registry == null || !registry.Contains($"\"{cls}\"", StringComparison.Ordinal))
                    failures.Add($"corpus-gated theory class with no collected-row floor (#1527): {cls} ({path}); register it in CorpusRowFloorGateTests.Gates");
            }
        }
        return failures;
    }

    [Fact]
    public void TestCode_UsesTheSharedLocator_AndEveryCorpusGatedTheoryHasAFloor()
    {
        // Excise.TestSupport holds the shared locator itself (#2163), so it is scanned too.
        var files = Directory.EnumerateDirectories(RepoText.Root, "Excise.*.Tests")
            .Append(Path.Combine(RepoText.Root, "Excise.TestSupport"))
            .SelectMany(d => RepoText.Files(Path.GetFileName(d), "*.cs"))
            .ToList();
        files.Should().Contain(f => f.Path == RegistryPath);
        Scan(files).Should().BeEmpty();
    }

    // The planted cases of the shell check's selftest: a clean synthetic repo, then one defect at a time.
    private const string Layout = "namespace Excise.TestSupport;\ninternal static class TestRepoLayout { }";
    private const string Registry = "using Excise.TestSupport;\npublic class CorpusRowFloorGateTests\n{\n    // registry: \"RegisteredGateTests\", resolved through TestRepoLayout\n}";
    private const string RegisteredGate = """
        using Excise.TestSupport;
        public class RegisteredGateTests
        {
            public static TheoryData<string> Fixtures()
            {
                var data = new TheoryData<string>();
                var dir = TestRepoLayout.FindDirectory("test-pdfs/smoke");
                if (dir != null)
                    foreach (var f in Directory.EnumerateFiles(dir, "*.pdf")) data.Add(f);
                return data;
            }
        }
        """;

    private static List<(string, string)> CleanRepo() => new()
    {
        (LayoutPath, Layout),
        (RegistryPath, Registry),
        ("Excise.Rendering.Tests/Differential/RegisteredGateTests.cs", RegisteredGate),
    };

    [Fact]
    public void ACleanRepo_Passes() => Scan(CleanRepo()).Should().BeEmpty();

    [Theory]
    [InlineData("Excise.Rendering.Tests/Differential/HandRolledTests.cs",
        "var dir = AppContext.BaseDirectory;\nfor (var i = 0; i < 8 && dir != null; i++)\n{ dir = Path.GetDirectoryName(dir); }",
        "bounded upward directory walk")]
    [InlineData("Excise.Rendering.Tests/Differential/HandRolledTests.cs",
        "for (var up = 0; up < 6; up++) { }", "bounded upward directory walk")]
    [InlineData("Excise.Rendering.Tests/Differential/DotDotTests.cs",
        "var p = Path.Combine(Enumerable.Repeat(\"..\", 4).Aggregate(Path.Combine), rel);", "'..' counted by hand")]
    [InlineData("Excise.Rendering.Tests/Differential/AnchorTests.cs",
        "while (!Directory.Exists(Path.Combine(dir, \".git\"))) dir = Path.GetDirectoryName(dir);", "anchored on .git")]
    [InlineData("Excise.Rendering.Tests/Differential/ForgottenGateTests.cs", """
        public static TheoryData<string> Cases()
        {
            var data = new TheoryData<string>();
            var dir = TestRepoLayout.FindDirectory("test-pdfs/federal");
            foreach (var f in Directory.EnumerateFiles(dir, "*.pdf")) data.Add(f);
            return data;
        }
        """, "no collected-row floor (#1527): ForgottenGateTests")]
    [InlineData("Excise.App.Tests/Unit/HandRolledParityTests.cs", """
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "test-pdfs", "sample-pdfs")))
                return Path.Combine(dir.FullName, "test-pdfs", "smoke");
            dir = dir.Parent;
        }
        """, "hand-rolled corpus locator, walk")]
    [InlineData("Excise.App.Tests/Unit/HandRolledParityTests.cs", """
        string dir = AppContext.BaseDirectory;
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir, "test-pdfs", "smoke"))) return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }
        """, "hand-rolled corpus locator, walk")]
    [InlineData("Excise.App.Tests/UI/ChainTests.cs",
        "Path.GetFullPath(Path.Combine(testBin, \"..\", \"..\", \"..\", \"..\", \"test-pdfs\"));", "hand-rolled corpus locator, chain")]
    [InlineData("Excise.Core.Tests/Parsing/LiteralChainTests.cs",
        "private const string Bug = \"../../../../test-pdfs/pdfjs/bug1978317.pdf\";", "string-literal '../' chain")]
    [InlineData("Excise.Core.Tests/Parsing/LiteralChainTests.cs",
        "[InlineData(\"../../../../test-pdfs/smoke/irs-w9.pdf\")]", "string-literal '../' chain")]
    [InlineData("Excise.Core.Tests/Parsing/LiteralChainTests.cs",
        "private const string Res = \"../../../../Excise.App.Tests/Resources/x.pdf\";", "string-literal '../' chain")]
    [InlineData("Excise.Core.Tests/Parsing/LiteralChainTests.cs",
        "private const string Win = \"..\\\\..\\\\..\\\\..\\\\test-pdfs\\\\pdfjs\\\\x.pdf\";", "string-literal '../' chain")]
    public void APlantedDefect_FailsAndIsNamed(string path, string body, string expected)
    {
        var files = CleanRepo();
        files.Add((path, body));
        var failures = Scan(files);
        failures.Should().ContainSingle().Which.Should().Contain(expected).And.Contain(Path.GetFileNameWithoutExtension(path));
    }

    [Theory]
    // A theory over a TRACKED fixture directory needs no floor: its rows cannot vanish with a corpus.
    [InlineData("Excise.Rendering.Tests/Differential/TrackedFixtureTests.cs", """
        public static TheoryData<string> Cases()
        {
            var data = new TheoryData<string>();
            var dir = TestRepoLayout.FindDirectory("test-pdfs/sample-pdfs");
            foreach (var f in Directory.EnumerateFiles(dir, "*.pdf")) data.Add(f);
            return data;
        }
        """)]
    // A walk in a file that asks TestRepoLayout is a local-root walk, not a corpus locator.
    [InlineData("Excise.App.Tests/UI/LocalRootWalkTests.cs", """
        private static string? Smoke() => TestRepoLayout.FindDirectory("test-pdfs", "smoke");
        private static string? OwnCsproj()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Excise.App.Tests.csproj")))
                dir = dir.Parent;
            return dir?.FullName;
        }
        """)]
    // A visual-tree walk is not a directory walk, and a single ".." is not a chain.
    [InlineData("Excise.App.Tests/UI/VisualTreeTests.cs", """
        private const string Corpus = "smoke";
        private static object? Up(Control walk) { while (walk != null) { walk = walk.Parent as Control; } return null; }
        private static string One(string a) => Path.Combine(a, "nested", "..", "x.pdf");
        """)]
    // The hand-rolled-walk check is not yet enforced outside Excise.App.Tests (#1775).
    [InlineData("Excise.Rendering.Tests/Differential/NotYetEnforcedTests.cs", """
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "test-pdfs", "smoke"))) return dir.FullName;
            dir = dir.Parent;
        }
        """)]
    // Comments, path-traversal inputs, a single '../', a directory builder and a repo-relative path are not chains.
    [InlineData("Excise.Core.Tests/Parsing/LiteralChainOkTests.cs", """
        // was "../../../../test-pdfs/pdfjs/bug1978317.pdf" before #1756
        [InlineData("../../.zshrc", "zshrc")]
        [InlineData("..\\..\\Windows\\evil.dll", "evil.dll")]
        private const string Once = "../test-pdfs/x.pdf";
        private static void Build(string root) => Directory.CreateDirectory(Path.Combine(root, "../../../../test-pdfs/smoke"));
        private static string? Find() => TestRepoLayout.FindFile("test-pdfs/pdfjs/bug1978317.pdf");
        """)]
    public void ACorrectlyWrittenFile_Passes(string path, string body)
    {
        var files = CleanRepo();
        files.Add((path, body));
        Scan(files).Should().BeEmpty();
    }

    [Fact]
    public void AMissingLocator_OrARegistryThatResolvesCorporaItself_Fails()
    {
        Scan(CleanRepo().Where(f => f.Item1 != LayoutPath).ToList()).Should().ContainSingle().Which.Should().Contain("missing shared locator");

        var badRegistry = CleanRepo().Where(f => f.Item1 != RegistryPath).ToList();
        badRegistry.Add((RegistryPath, "public class CorpusRowFloorGateTests { // \"RegisteredGateTests\" }"));
        Scan(badRegistry).Should().ContainSingle().Which.Should().Contain("must resolve corpora through TestRepoLayout");
    }
}
