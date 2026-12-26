using AwesomeAssertions;
using Excise.XfaJavaScript;
using Excise.TestSupport;
using Xunit;

namespace Excise.XfaJavaScript.Tests;

/// <summary>
/// Check suite for #2754: the parts stage 1 must not implement stay unimplemented.
/// A script that starts running a loop, a function, a pattern, a date, or a
/// reach outside the process fails here.
/// </summary>
public class JsCheckSuiteTests
{
    public static TheoryData<string, string> NotImplementedRows()
    {
        var data = new TheoryData<string, string>();
        foreach (var row in JsSuite.NotImplemented)
            data.Add(row.Source, row.Name);
        return data;
    }

    public static TheoryData<string> OutsideReachRows()
    {
        var data = new TheoryData<string>();
        foreach (var source in JsSuite.OutsideReach)
            data.Add(source);
        return data;
    }

    [Theory]
    [MemberData(nameof(NotImplementedRows))]
    public void UnwantedConstruct_IsNotImplemented(string source, string name)
    {
        var check = JsEngine.Check(source);
        check.Ran.Should().BeFalse($"Check must refuse unimplemented `{source}`");
        check.Reason.Should().Contain(name);

        var box = new Box { ["rawValue"] = "keep" };
        var outcome = JsEngine.Run(source, new Host(box));
        outcome.Status.Should().Be(JsStatus.Refused, $"Run must not implement `{source}`");
        outcome.Reason.Should().Contain(name);
        outcome.Value.Should().BeNull();
        box["rawValue"].Should().Be("keep");
    }

    [Theory]
    [MemberData(nameof(NotImplementedRows))]
    public void UnwantedConstruct_IsNotHalfRun(string source, string name)
    {
        var box = new Box { ["rawValue"] = "keep" };
        var script = "this.rawValue = 'changed'; " + source;
        var check = JsEngine.Check(script);
        check.Ran.Should().BeFalse();
        check.Reason.Should().Contain(name);

        var outcome = JsEngine.Run(script, new Host(box));
        outcome.Status.Should().Be(JsStatus.Refused);
        outcome.Reason.Should().Contain(name);
        box["rawValue"].Should().Be("keep", "a refused script is not half run");
    }

    [Theory]
    [MemberData(nameof(OutsideReachRows))]
    public void OutsideReach_IsNotProvidedByTheLibrary(string source)
    {
        var check = JsEngine.Check(source);
        var outcome = JsEngine.Run(source);
        outcome.Ran.Should().BeFalse($"the library must not provide `{source}`");
        outcome.Value.Should().BeNull();
        if (check.Ran)
            outcome.Reason.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ForbiddenWordsInCommentsAndStrings_StillRun()
    {
        JsEngine.Run("// function for while Date /abc/\n1+1").Value.Should().Be(2d);
        JsEngine.Run("'function for Date /abc/'").Value.Should().Be("function for Date /abc/");
        JsEngine.Run("var Datex = 1; Datex").Value.Should().Be(1d);
    }

    [Fact]
    public void TheCheckSuite_CoversTheUnwantedParts()
    {
        JsSuite.NotImplemented.Should().NotBeEmpty();
        JsSuite.NotImplemented.Select(r => r.Name).Should().Contain(["loop", "function", "pattern", "date"]);
        JsSuite.OutsideReach.Should().NotBeEmpty();
        JsSuite.NotImplemented.Select(r => r.Source).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void NodeStillRunsALoop_AndTheLibraryDoesNot()
    {
        JsNodeOracle.Require();
        const string loop = "var n = 0; for (var i = 0; i < 3; i++) n += i; n";
        JsNodeOracle.EvalJson(loop).Should().Be("3", "the control is a real loop in another engine");
        var outcome = JsEngine.Run(loop);
        outcome.Ran.Should().BeFalse();
        outcome.Reason.Should().Contain("loop");
    }

    [Fact]
    public void TheLibrarySource_DoesNotReachOutside()
    {
        var root = TestRepoLayout.FindDirectory("Excise.XfaJavaScript");
        Assert.SkipWhen(root == null, TestRepoLayout.AbsenceReason("source tree", "Excise.XfaJavaScript"));
        var banned = new[]
        {
            "System.IO.File", "System.IO.Directory", "HttpClient", "WebRequest", "TcpClient",
            "Process.Start", "System.Net", "System.Text.RegularExpressions", "Regex.",
        };
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root!, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                continue;
            var text = File.ReadAllText(file);
            foreach (var token in banned)
            {
                if (text.Contains(token, StringComparison.Ordinal))
                    offenders.Add($"{Path.GetFileName(file)}: {token}");
            }
        }
        offenders.Should().BeEmpty();
    }

    [Fact]
    public void ThePublicSurface_IsOnlyTheStage1Entry()
    {
        typeof(JsEngine).Assembly.GetExportedTypes().Select(t => t.Name).Should().BeEquivalentTo(
            "JsEngine", "JsOutcome", "JsStatus", "JsLimits", "JsUndefined", "IJsHost", "IJsObject");
    }

    private sealed class Box : Dictionary<string, object?>, IJsObject
    {
        public Box() : base(StringComparer.Ordinal) { }
        public bool TryGet(string name, out object? value) => TryGetValue(name, out value);
        bool IJsObject.TrySet(string name, object? value) { this[name] = value; return true; }
        public bool TryCall(string name, IReadOnlyList<object?> arguments, out object? result)
        {
            result = null;
            return false;
        }
    }

    private sealed class Host(Box box) : IJsHost
    {
        public object? This => box;
        public bool TryGetGlobal(string name, out object? value)
        {
            value = name is "this" ? box : null;
            return value != null;
        }
    }
}
