using AwesomeAssertions;
using Excise.XfaJavaScript;
using Xunit;

namespace Excise.XfaJavaScript.Tests;

public class JsEngineTests
{
    private static JsOutcome Run(string source, IJsHost? host = null, JsLimits? limits = null) =>
        JsEngine.Run(source, host, limits);

    [Theory]
    [InlineData("1 + 2 * 3", 7d)]
    [InlineData("(1 + 2) * 3", 9d)]
    [InlineData("10 / 4", 2.5)]
    [InlineData("10 % 3", 1d)]
    [InlineData("2 < 3", true)]
    [InlineData("2 > 3", false)]
    [InlineData("'a' + 'b'", "ab")]
    [InlineData("1 == '1'", true)]
    [InlineData("1 === '1'", false)]
    [InlineData("true && false", false)]
    [InlineData("0 || 4", 4d)]
    [InlineData("1 ? 2 : 3", 2d)]
    public void Expressions_GiveJavaScriptValues(string source, object expected)
    {
        var outcome = Run(source);
        outcome.Ran.Should().BeTrue(outcome.Reason);
        outcome.Value.Should().Be(expected);
    }

    [Fact]
    public void Var_IfElse_AndAssignment_Run()
    {
        var outcome = Run("""
            var n = 1;
            if (n == 1) n += 2;
            else n = 0;
            n
            """);
        outcome.Ran.Should().BeTrue(outcome.Reason);
        outcome.Value.Should().Be(3d);
    }

    [Fact]
    public void StringMethods_UsedByForms_Run()
    {
        Run("'abC'.toUpperCase()").Value.Should().Be("ABC");
        Run("'  x  '.trim()").Value.Should().Be("x");
        Run("'abcd'.substring(1, 3)").Value.Should().Be("bc");
        Run("'a,b,c'.split(',').length").Value.Should().Be(3d);
        var replaced = Run("new String('8.1.3').replace('.', '')");
        replaced.Ran.Should().BeTrue(replaced.Reason);
        replaced.Value.Should().Be("81.3");
        Run("String.fromCharCode(65, 66)").Value.Should().Be("AB");
        Run("Math.max(1, 4, 2)").Value.Should().Be(4d);
    }

    [Fact]
    public void HostConstructors_AreAskedOfTheHost()
    {
        var host = new ConstructHost();
        var outcome = Run("var help = new Components.HelpIcon('x'); help.kind", host);
        outcome.Ran.Should().BeTrue(outcome.Reason);
        outcome.Value.Should().Be("HelpIcon");
    }

    [Fact]
    public void HostObjects_AreReachedAndNothingElse()
    {
        var box = new Box { ["rawValue"] = "NLLP" };
        var host = new Host(box);
        var outcome = Run("if (this.rawValue == 'NLLP') this.rawValue = 'ELLP'; this.rawValue", host);
        outcome.Ran.Should().BeTrue(outcome.Reason);
        box["rawValue"].Should().Be("ELLP");
    }

    [Theory]
    [InlineData("for (var i = 0; i < 3; i++) {}", "loop")]
    [InlineData("while (true) {}", "loop")]
    [InlineData("do {} while (false);", "loop")]
    [InlineData("function f() {}", "function")]
    [InlineData("var r = /abc/;", "pattern")]
    [InlineData("new Date()", "date")]
    [InlineData("Date.now()", "date")]
    [InlineData("'a'.match('a')", "pattern")]
    public void UnsupportedConstructs_AreRefusedAndNamed(string source, string name)
    {
        var outcome = Run(source);
        outcome.Ran.Should().BeFalse();
        outcome.Reason.Should().Contain(name);
        JsEngine.Check(source).Reason.Should().Contain(name);
    }

    [Fact]
    public void ARefusedScript_DoesNotRun()
    {
        var box = new Box { ["rawValue"] = "keep" };
        var outcome = Run("this.rawValue = 'changed'; for (var i = 0; i < 1; i++) {}", new Host(box));
        outcome.Ran.Should().BeFalse();
        outcome.Reason.Should().Contain("loop");
        box["rawValue"].Should().Be("keep");
    }

    [Fact]
    public void HostCall_EvaluatesTheReceiverBeforeTheArguments()
    {
        var order = new List<string>();
        var host = new OrderHost(order);
        var outcome = Run("getNode().apply(nextValue())", host);
        outcome.Ran.Should().BeTrue(outcome.Reason);
        order.Should().Equal("getNode", "nextValue", "apply");
    }

    [Fact]
    public void ArrayIndex_CannotGrowPastTheObjectLimit()
    {
        var outcome = Run("var a = []; a[1000] = 1;", limits: new JsLimits { MaxObjects = 8 });
        outcome.Ran.Should().BeFalse();
        outcome.Reason.Should().Contain("object");
    }

    [Fact]
    public void StepLimit_StopsALongScript()
    {
        var outcome = Run("var n = 0; n = n + 1; n = n + 1; n = n + 1;", limits: new JsLimits { MaxSteps = 4 });
        outcome.Ran.Should().BeFalse();
        outcome.Reason.Should().Contain("step");
    }

    [Theory]
    [InlineData("this.rawValue = 'half'; null.x;", "TypeError")]
    [InlineData("this.rawValue = 'half'; throw 'no';", "throw: no")]
    [InlineData("this.rawValue = 'half'; Math.random();", "Math.random")]
    public void AScriptThatStopsPartWay_SaysSoAndLeavesWhatItDid(string source, string reason)
    {
        var box = new Box();
        var outcome = Run(source, new Host(box));
        outcome.Status.Should().Be(JsStatus.Stopped);
        outcome.Reason.Should().Contain(reason);
        box["rawValue"].Should().Be("half");
    }

    [Theory]
    [InlineData("try { 'a'.localeCompare('b'); } catch (e) { 1; }", "localeCompare")]
    [InlineData("try { var a = []; a.length = 1e9; } finally { this.rawValue = 'reached'; }", "object count")]
    public void AMissingPartOrALimit_IsNotCaughtByTheScript(string source, string reason)
    {
        var box = new Box();
        var outcome = Run(source, new Host(box));
        outcome.Status.Should().Be(JsStatus.Stopped);
        outcome.Reason.Should().Contain(reason);
        box.Should().BeEmpty();
    }

    [Fact]
    public void TheHost_SeesUndefinedArraysAndPlainValues()
    {
        var box = new Box();
        Run("this.a = undefined; this.b = null; this.c = [1, 'x']; this.d = new String('t'); this.e = {k: 2};", new Host(box))
            .Ran.Should().BeTrue();
        box["a"].Should().BeSameAs(JsUndefined.Value);
        box["b"].Should().BeNull();
        box["c"].Should().BeAssignableTo<IReadOnlyList<object?>>().Which.Should().Equal(1d, "x");
        box["d"].Should().Be("t");
        box["e"].Should().BeAssignableTo<IReadOnlyDictionary<string, object?>>().Which["k"].Should().Be(2d);
    }

    [Fact]
    public void AHostNumberOfAnyType_IsAJavaScriptNumber()
    {
        var box = new Box { ["count"] = 3 };
        Run("this.count === 3 && typeof this.count == 'number'", new Host(box)).Value.Should().Be(true);
    }

    /// <summary>A country list in a real form is one if with hundreds of else-ifs, which is not deep nesting.</summary>
    [Fact]
    public void ALongElseIfChain_Runs()
    {
        var chain = string.Concat(Enumerable.Range(0, 1000).Select(i => $"if (n == {i}) r = {i}; else "));
        Run($"var n = 999, r; {chain} r = -1; r").Value.Should().Be(999d);
    }

    /// <summary>Each of these once took more memory or stack than the limits promise.</summary>
    [Theory]
    [InlineData("a = [a, a];", 60, "a + ''")]
    [InlineData("a = [a];", 12000, "a + ''")]
    [InlineData("s += s;", 60, "s")]
    [InlineData("s += 'xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx';", 600, "s.split('')")]
    public void GrowthWithoutALoop_StopsAtALimit(string statement, int times, string end)
    {
        var source = "var a = [1], s = 'x';" + string.Concat(Enumerable.Repeat(statement, times)) + end;
        JsOutcome? outcome = null;
        // The size of a thread's stack on macOS when nobody asks for more.
        var thread = new Thread(() => outcome = Run(source), 512 * 1024);
        thread.Start();
        thread.Join();
        outcome!.Status.Should().Be(JsStatus.Stopped);
    }

    [Fact]
    public void Cancellation_StopsTheScript()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        JsEngine.Run("1", cancellation: source.Token).Status.Should().Be(JsStatus.Stopped);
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
            value = name is "this" or "$" ? box : null;
            return value != null;
        }
    }

    private sealed class OrderHost(List<string> order) : IJsHost
    {
        public object? This => null;
        public bool TryGetGlobal(string name, out object? value)
        {
            value = name is "getNode" or "nextValue" ? new Fn(name, order) : null;
            return value != null;
        }

        private sealed class Fn(string name, List<string> order) : IJsObject
        {
            public bool TryGet(string name, out object? value)
            {
                value = name == "apply" ? new Fn("apply", order) : null;
                return value != null;
            }
            public bool TrySet(string name, object? value) => false;
            public bool TryCall(string method, IReadOnlyList<object?> arguments, out object? result)
            {
                order.Add(method.Length == 0 ? name : method);
                result = method.Length == 0 && name == "getNode" ? this : 1d;
                return true;
            }
        }
    }

    private sealed class ConstructHost : IJsHost
    {
        private readonly Components _components = new();
        public object? This => null;
        public bool TryGetGlobal(string name, out object? value)
        {
            value = name == "Components" ? _components : null;
            return value != null;
        }

        private sealed class Components : IJsObject
        {
            private readonly Ctor _help = new();
            public bool TryGet(string name, out object? value)
            {
                value = name == "HelpIcon" ? _help : null;
                return value != null;
            }
            public bool TrySet(string name, object? value) => false;
            public bool TryCall(string name, IReadOnlyList<object?> arguments, out object? result)
            {
                result = null;
                return false;
            }
        }

        private sealed class Ctor : IJsObject
        {
            public bool TryGet(string name, out object? value) { value = null; return false; }
            public bool TrySet(string name, object? value) => false;
            public bool TryCall(string name, IReadOnlyList<object?> arguments, out object? result)
            {
                result = null;
                return false;
            }
            public bool TryConstruct(IReadOnlyList<object?> arguments, out object? result)
            {
                result = new Made();
                return true;
            }
        }

        private sealed class Made : IJsObject
        {
            public bool TryGet(string name, out object? value)
            {
                value = name == "kind" ? "HelpIcon" : null;
                return value != null;
            }
            public bool TrySet(string name, object? value) => false;
            public bool TryCall(string name, IReadOnlyList<object?> arguments, out object? result)
            {
                result = null;
                return false;
            }
        }
    }
}
