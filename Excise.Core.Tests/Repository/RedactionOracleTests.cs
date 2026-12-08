using System.Text.RegularExpressions;
using AwesomeAssertions;

namespace Excise.Core.Tests.Repository;

/// <summary>
/// Redaction leak assertions must not be excise refereeing excise (#1029, CLAUDE.md "A tool must not be its own
/// oracle"). Three shipped leaks passed a green suite that way. A test file, and each test method, that asserts a
/// leak through excise's own reading (page text, letters, content-stream bytes) must also carry an independent
/// oracle: an external extractor or renderer, the decompressing saved-bytes scan (SavedPdfLeakScanner), or an ink
/// differential. Exceptions are declared, with a reason, in tests/redaction-self-oracle-allowlist.txt (files) and
/// tests/redaction-self-oracle-method-allowlist.txt (methods). An exception whose oracle has come back must be
/// removed, or the lists become a blanket excuse.
///
/// <para>A small lexical detector, not a C# parser. What it learned: one oracle elsewhere in a file must not bless a
/// self-oracle method (#1077); the extraction assigned to a local and asserted lines later is the same defect
/// (#1786); a workflow-named test that redacts is in scope by content, not name, and an oracle named only in a
/// comment, a string, or inside a loop that may run zero times corroborates nothing (#1778).</para>
/// </summary>
public class RedactionOracleTests
{
    private static readonly Regex Independent = new(
        "Mutool|Qpdf|Ghostscript|Pdftocairo|Pdftoppm|Pdftotext|PdfBox|PdfiumNative|SavedPdfLeakScanner|InkFraction|ReferenceRedactor|VeraPdf");
    // A self-oracle read chained onto the assertion.
    private static readonly Regex Self = new(@"\.Text\.Should|ExtractAllText|\.Letters|GetLetters|GetContentStream");
    // A self-oracle read anywhere (#1786), and a leak-shaped assertion anywhere: together they are the same defect.
    private static readonly Regex SelfRead = new(@"GetPage\([^)]*\)\.Text([^A-Za-z0-9_]|$)|ExtractAllText|\.Letters|GetLetters|GetContentStream");
    private static readonly Regex LeakAssert = new("NotContain|BeFalse|BeEmpty|DoesNotContain");
    private static readonly Regex RedactCall = new(
        @"\.(RedactText|RedactTextAsync|RedactArea|RedactAreaAsync|RedactAreas|RedactAreaWithReport|RedactAreasWithReport)\(|" +
        "ApplyAllRedactions|ApplyRedactionsCommand|ApplyRedactionCommand|RedactTextCommand|RedactSelectionCommand|FlattenOcrRedactCommand");
    // Population by name. RedactCommandTests.cs says "Redact", not "Redaction".
    private static readonly Regex NamedPopulation = new(@"^(.*Redaction.*Tests|.*HiddenText.*Tests|.*Audit.*Tests|RedactCommandTests)\.cs$");

    private static readonly Regex TestAttribute = new(@"^\s*\[(Fact|Theory)(\(|\])");
    private static readonly Regex StringLiteral = new(@"""([^""\\]|\\.)*""");
    private static readonly Regex CharLiteral = new(@"'([^'\\]|\\.)'");
    private static readonly Regex Foreach = new(@"(^|[^A-Za-z0-9_.])foreach\s*\(");
    // A loop over an inline, visibly non-empty literal (`in new[] { A, B }`, `in [A, B]`) runs its body.
    private static readonly Regex LiteralLoop = new(@"\sin\s+(new[^({;]*\{\s*[^\s}]|\[\s*[^\s\]])");
    private static readonly Regex MethodSignature = new(@"^\s*(public|protected|internal|private)\s.*\(");
    private static readonly Regex FromParen = new(@"\s*\(.*");

    internal sealed record Result(List<string> Files, List<string> Methods, int Named, int ContentScoped);

    /// <summary>Self-oracle-only files and methods in a set of test files (repo-relative paths).</summary>
    internal static Result Scan(IReadOnlyList<(string Path, string Text)> testFiles)
    {
        var named = testFiles.Where(f => NamedPopulation.IsMatch(Path.GetFileName(f.Path))).ToList();
        var namedPaths = named.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        var content = testFiles.Where(f => !namedPaths.Contains(f.Path) && RedactCall.IsMatch(f.Text)).ToList();

        var files = named.Where(f => Self.IsMatch(f.Text) && !Independent.IsMatch(f.Text)).Select(f => f.Path).ToList();
        var methods = named.SelectMany(f => Methods(f.Path, f.Text, needRedact: false))
            .Concat(content.SelectMany(f => Methods(f.Path, f.Text, needRedact: true)))
            .ToList();
        return new Result(files, methods, named.Count, content.Count);
    }

    /// <summary>
    /// Every [Fact]/[Theory] in a file that asserts a leak through excise alone. A method runs from its attribute to
    /// the next one. A content-scoped method (needRedact) is in scope only if it redacts AND asserts absence.
    /// </summary>
    private static IEnumerable<string> Methods(string path, string text, bool needRedact)
    {
        var found = new List<string>();
        bool inTest = false, hasSelf = false, hasRead = false, hasAssert = false, hasIndependent = false, hasRedact = false;
        bool lookingForMethod = false, loopBraced = false;
        int loopState = 0, loopDepth = 0, depth = 0;
        var method = "";

        void Flush()
        {
            if (!inTest) return;
            var offends = hasSelf || (hasRead && hasAssert);
            if (needRedact && !(hasRedact && hasAssert)) offends = false;
            if (!offends || hasIndependent) return;
            found.Add($"{path}::{(method.Length == 0 ? "<unresolved-method>" : method)}");
        }

        foreach (var line in text.Split('\n'))
        {
            if (TestAttribute.IsMatch(line))
            {
                Flush();
                inTest = true;
                hasSelf = hasRead = hasAssert = hasIndependent = hasRedact = false;
                loopState = 0;
                method = "";
                lookingForMethod = true;
            }
            if (!inTest) continue;
            if (Self.IsMatch(line)) hasSelf = true;
            if (SelfRead.IsMatch(line)) hasRead = true;
            if (LeakAssert.IsMatch(line)) hasAssert = true;

            // Token presence is not use: oracles are matched against code, not strings or comments.
            var code = StringLiteral.Replace(line, "\"\"");
            code = CharLiteral.Replace(code, "''");
            var comment = code.IndexOf("//", StringComparison.Ordinal);
            if (comment >= 0) code = code[..comment];
            if (RedactCall.IsMatch(code)) hasRedact = true;

            if (loopState == 0 && Foreach.IsMatch(code) && !LiteralLoop.IsMatch(code))
            {
                loopState = 1;
                loopDepth = depth;
                loopBraced = false;
            }
            var lineInLoop = loopState != 0;
            depth += code.Count(c => c == '{') - code.Count(c => c == '}');
            if (Independent.IsMatch(code) && !lineInLoop) hasIndependent = true;
            if (loopState != 0)
            {
                if (depth > loopDepth) loopBraced = true;
                if (loopBraced && depth <= loopDepth) loopState = 0;
                else if (!loopBraced && code.Contains(';')) loopState = 0;
            }
            if (lookingForMethod && MethodSignature.IsMatch(line))
            {
                var signature = FromParen.Replace(line, "", 1);
                method = Regex.Split(signature, @"\s+")[^1];
                lookingForMethod = false;
            }
        }
        Flush();
        return found;
    }

    private static HashSet<string> Declared(string allowlist) =>
        File.ReadLines(Path.Combine(RepoText.Root, "tests", allowlist))
            .Where(l => !l.StartsWith('#'))
            .Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault())
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

    internal static List<string> Compare(IEnumerable<string> current, HashSet<string> declared, string allowlist)
    {
        var now = current.ToHashSet(StringComparer.Ordinal);
        return now.Except(declared).Order(StringComparer.Ordinal)
            .Select(e => $"{e}: no independent oracle and not declared in tests/{allowlist}; add a non-excise oracle, or declare it with a reason")
            .Concat(declared.Except(now).Order(StringComparer.Ordinal)
                .Select(e => $"{e}: declared in tests/{allowlist} but now corroborated (or gone); remove the line"))
            .ToList();
    }

    [Fact]
    public void EveryRedactionLeakAssertion_HasAnIndependentOracle_OrADeclaredReason()
    {
        var files = Directory.EnumerateDirectories(RepoText.Root, "Excise.*.Tests")
            .SelectMany(d => RepoText.Files(Path.GetFileName(d), "*.cs"))
            // This folder holds the checkers and their planted defects, not redaction tests.
            .Where(f => !f.Path.StartsWith("Excise.Core.Tests/Repository/", StringComparison.Ordinal))
            .ToList();
        var result = Scan(files);

        result.Named.Should().BeGreaterThan(0, "zero name-matched files is a broken pattern or layout, not a clean run");
        result.ContentScoped.Should().BeGreaterThan(0, "zero content-scoped files is a broken pattern, not a suite that stopped redacting");
        Compare(result.Files, Declared("redaction-self-oracle-allowlist.txt"), "redaction-self-oracle-allowlist.txt")
            .Concat(Compare(result.Methods, Declared("redaction-self-oracle-method-allowlist.txt"), "redaction-self-oracle-method-allowlist.txt"))
            .Should().BeEmpty();
    }

    // The planted cases of the shell check's selftest.
    private static List<string> MethodsOf(string path, string body) =>
        Scan(new[] { (path, body) }).Methods;

    private static string Workflow(string body) =>
        "using Xunit;\n\npublic sealed class OpenEditSaveWorkflowTests\n{\n    [Fact]\n    public void Workflow_Redacts()\n    {\n" +
        body + "\n    }\n}\n";

    private const string WorkflowPath = "Excise.App.Tests/UI/OpenEditSaveWorkflowTests.cs";

    [Fact]
    public void OneMethodLosingItsOracle_Fails_EvenWhileASiblingKeepsOne() // #1077
    {
        const string path = "Excise.Core.Tests/MethodOracleRedactionTests.cs";
        const string twoOracles = """
            public sealed class MethodOracleRedactionTests
            {
                [Fact]
                public void FirstLeakAssertion_HasItsOwnIndependentOracle()
                {
                    page.Text.Should().NotContain("SECRET");
                    MutoolTextExtractor.ExtractPage("output.pdf", 1).Should().NotContain("SECRET");
                }

                [Fact]
                public void SecondLeakAssertion_StillHasAnIndependentOracle()
                {
                    page.Text.Should().NotContain("SECRET");
                    MutoolTextExtractor.ExtractPage("output.pdf", 1).Should().NotContain("SECRET");
                }
            }
            """;
        Scan(new[] { (path, twoOracles) }).Methods.Should().BeEmpty();

        var first = twoOracles.IndexOf("MutoolTextExtractor", StringComparison.Ordinal);
        var mutated = twoOracles[..first] + "InternalTextExtractor" + twoOracles[(first + "MutoolTextExtractor".Length)..];
        var result = Scan(new[] { (path, mutated) });
        result.Methods.Should().Equal($"{path}::FirstLeakAssertion_HasItsOwnIndependentOracle");
        result.Files.Should().BeEmpty("the file still mentions mutool, so only the method gate can see this");
    }

    [Theory] // #1786: through a local variable, the old chained shape, and the local shape corroborated.
    [InlineData("var remaining = reopened.GetPage(1).Text;\nvar stillContainsTarget = remaining.Contains(\"SECRET\");\nstillContainsTarget.Should().BeFalse(\"leaked\");", true)]
    [InlineData("reopened.GetPage(1).Text.Should().NotContain(\"SECRET\");", true)]
    [InlineData("var remaining = reopened.GetPage(1).Text;\nvar stillContainsTarget = remaining.Contains(\"SECRET\");\nstillContainsTarget.Should().BeFalse(\"leaked\");\nMutoolTextExtractor.ExtractPage(\"output.pdf\", 1).Should().NotContain(\"SECRET\");", false)]
    public void ALocalVariableSelfOracle_IsCaught(string body, bool offends)
    {
        const string path = "Excise.Core.Tests/LocalVariableOracleRedactionTests.cs";
        var source = "public sealed class LocalVariableOracleRedactionTests\n{\n    [Fact]\n    public void LeakAssertion_ThroughALocalVariable()\n    {\n" + body + "\n    }\n}\n";
        MethodsOf(path, source).Should().Equal(offends ? new[] { $"{path}::LeakAssertion_ThroughALocalVariable" } : Array.Empty<string>());
    }

    [Theory] // #1778: content scope, and token presence is not use.
    [InlineData("doc.RedactText(\"SECRET\", RedactionOptions.Default);\nreopened.GetPage(1).Text.Should().NotContain(\"SECRET\");", true)]
    [InlineData("doc.RedactText(\"SECRET\", RedactionOptions.Default);\nreopened.GetPage(1).Text.Should().NotContain(\"SECRET\");\nforeach (var term in scenario.SavedBytesMustNotContain)\n{\n    SavedPdfLeakScanner.FindTerm(savedBytes, term).Should().BeEmpty();\n}", true)]
    [InlineData("doc.RedactText(\"SECRET\", RedactionOptions.Default);\nreopened.GetPage(1).Text.Should().NotContain(\"SECRET\");\nforeach (var term in scenario.SavedBytesMustNotContain)\n    SavedPdfLeakScanner.FindTerm(savedBytes, term).Should().BeEmpty();", true)]
    [InlineData("doc.RedactText(\"SECRET\", RedactionOptions.Default);\nreopened.GetPage(1).Text.Should().NotContain(\"SECRET\");\nforeach (var term in scenario.SavedBytesMustNotContain)\n{\n    Log(term);\n}\nSavedPdfLeakScanner.FindTerm(savedBytes, \"SECRET\").Should().BeEmpty();", false)]
    [InlineData("doc.RedactText(\"SECRET\", RedactionOptions.Default);\n// MutoolTextExtractor would catch a leak here\nreopened.GetPage(1).Text.Should().NotContain(\"SECRET\");", true)]
    [InlineData("doc.RedactText(\"SECRET\", RedactionOptions.Default);\nreopened.GetPage(1).Text.Should().NotContain(\"SECRET\", \"MutoolTextExtractor agrees\");", true)]
    [InlineData("foreach (var options in new[] { RedactionOptions.Default, RedactionOptions.Maximum })\n{\n    doc.RedactText(\"SECRET\", options);\n    reopened.GetPage(1).Text.Should().NotContain(\"SECRET\");\n    SavedPdfLeakScanner.FindTerm(savedBytes, \"SECRET\").Should().BeEmpty();\n}", false)]
    [InlineData("doc.GetPage(1).Text.Should().Be(\"Name SECRET\");\ndoc.RedactText(\"SECRET\", RedactionOptions.Default).VerifiedRemovals.Should().BeGreaterThan(0);", false)]
    [InlineData("await viewModel.RedactTextCommand(\"SECRET\");\nreopened.GetPage(1).Text.Should().NotContain(\"SECRET\");", true)]
    public void AWorkflowNamedFile_IsScannedByContent(string body, bool offends)
    {
        var result = Scan(new[] { (WorkflowPath, Workflow(body)) });
        result.ContentScoped.Should().Be(1);
        result.Methods.Should().Equal(offends ? new[] { $"{WorkflowPath}::Workflow_Redacts" } : Array.Empty<string>());
    }

    [Fact]
    public void ADeclaredExceptionThatIsNowCorroborated_MustBeRemoved()
    {
        var declared = new HashSet<string>(StringComparer.Ordinal) { "A.cs::Old", "A.cs::StillSelf" };
        Compare(new[] { "A.cs::StillSelf", "A.cs::New" }, declared, "x.txt").Should().HaveCount(2)
            .And.Contain(m => m.StartsWith("A.cs::New: no independent oracle", StringComparison.Ordinal))
            .And.Contain(m => m.StartsWith("A.cs::Old: declared in tests/x.txt but now corroborated", StringComparison.Ordinal));
    }
}
