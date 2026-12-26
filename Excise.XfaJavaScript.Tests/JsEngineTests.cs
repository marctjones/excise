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
        outcome.Ran.Should().BeTrue(outcome.Refusal);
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
        outcome.Ran.Should().BeTrue(outcome.Refusal);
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
        replaced.Ran.Should().BeTrue(replaced.Refusal);
        replaced.Value.Should().Be("81.3");
        Run("String.fromCharCode(65, 66)").Value.Should().Be("AB");
        Run("Math.max(1, 4, 2)").Value.Should().Be(4d);
    }

    [Fact]
    public void HostConstructors_AreAskedOfTheHost()
    {
        var host = new ConstructHost();
        var outcome = Run("var help = new Components.HelpIcon('x'); help.kind", host);
        outcome.Ran.Should().BeTrue(outcome.Refusal);
        outcome.Value.Should().Be("HelpIcon");
    }

    [Fact]
    public void HostObjects_AreReachedAndNothingElse()
    {
        var box = new Box { ["rawValue"] = "NLLP" };
        var host = new Host(box);
        var outcome = Run("if (this.rawValue == 'NLLP') this.rawValue = 'ELLP'; this.rawValue", host);
        outcome.Ran.Should().BeTrue(outcome.Refusal);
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
        outcome.Refusal.Should().Contain(name);
        JsEngine.Check(source).Refusal.Should().Contain(name);
    }

    [Fact]
    public void ARefusedScript_DoesNotRun()
    {
        var box = new Box { ["rawValue"] = "keep" };
        var outcome = Run("this.rawValue = 'changed'; for (var i = 0; i < 1; i++) {}", new Host(box));
        outcome.Ran.Should().BeFalse();
        outcome.Refusal.Should().Contain("loop");
        box["rawValue"].Should().Be("keep");
    }

    [Fact]
    public void HostCall_EvaluatesTheReceiverBeforeTheArguments()
    {
        var order = new List<string>();
        var host = new OrderHost(order);
        var outcome = Run("getNode().apply(nextValue())", host);
        outcome.Ran.Should().BeTrue(outcome.Refusal);
        order.Should().Equal("getNode", "nextValue", "apply");
    }

    [Fact]
    public void ArrayIndex_CannotGrowPastTheObjectLimit()
    {
        var outcome = Run("var a = []; a[1000] = 1;", limits: new JsLimits { MaxObjects = 8 });
        outcome.Ran.Should().BeFalse();
        outcome.Refusal.Should().Contain("object");
    }

    [Fact]
    public void StepLimit_StopsALongScript()
    {
        var outcome = Run("var n = 0; n = n + 1; n = n + 1; n = n + 1;", limits: new JsLimits { MaxSteps = 4 });
        outcome.Ran.Should().BeFalse();
        outcome.Refusal.Should().Contain("step");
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
