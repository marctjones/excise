using AwesomeAssertions;
using Excise.XfaJavaScript;
using Xunit;

namespace Excise.XfaJavaScript.Tests;

/// <summary>#2878: a script written to never end is stopped for the right reason, and one that only takes long is not.</summary>
public class JsLimitTests
{
    private static readonly JsLimits Patient = new() { TimeLimit = TimeSpan.FromSeconds(60), MaxSteps = 50_000_000 };
    private static readonly JsLimits Unbounded = new() { TimeLimit = TimeSpan.FromSeconds(60), MaxSteps = 50_000_000, MaxRounds = int.MaxValue, MaxCalls = int.MaxValue };

    [Theory]
    [InlineData("while (true) {}")]
    [InlineData("for (;;);")]
    [InlineData("do { var a = 1; } while (a);")]
    [InlineData("var i = 0; while (true) i = (i + 1) % 7;")]
    [InlineData("var i = 0; for (;;) { i++; if (i > 700) i = 0; }")]
    [InlineData("var o = {n: 0}; while (o.n < 10) { o = {n: (o.n + 1) % 5}; }")]
    [InlineData("var a = [1, 2, 3]; while (a.length) { a.push(a.shift()); }")]
    [InlineData("function f() { var n = 5; while (n > 0) { n = n; } } f();")]
    [InlineData("function make() { var n = 0; return function () { n = 1 - n; return n; }; } var f = make(); while (true) f();")]
    [InlineData("while (true) { try { throw 1; } catch (e) { continue; } finally { } }")]
    [InlineData("var i = 0; while (i < 10) { i = 0; for (var j = 0; j < 20; j++) i += j; i = 1; }")]
    [InlineData("function f() { return function () { return f; }; } while (true) f();")]
    public void ALoopInTheSameStateAgain_IsStoppedAsRepeating(string source)
    {
        var outcome = JsEngine.Run(source, limits: Patient);
        outcome.Status.Should().Be(JsStatus.Stopped);
        outcome.Reason.Should().Contain("line 1").And.Contain("repeats itself");
        outcome.Limit.Should().Be(JsLimit.Repeats);
    }

    [Theory]
    [InlineData("var i = 0; while (true) i++;")]
    [InlineData("var x = 1; while (x != 0) x = -x * 1.0000001;")]
    [InlineData("var n = 0; for (var i = 0; i < 10; i += 0.00000001) n = 1 - n;")]
    public void ALoopThatKeepsChanging_IsStoppedByItsRounds(string source)
    {
        var outcome = JsEngine.Run("\n\n" + source, limits: Patient);
        outcome.Status.Should().Be(JsStatus.Stopped);
        outcome.Reason.Should().Contain("the loop on line 3 went round more than");
        outcome.Limit.Should().Be(JsLimit.Rounds);
    }

    [Theory]
    [InlineData("function f() { f(); } f();", "'f'", "deep")]
    [InlineData("function a() { b(); } function b() { a(); } a();", "on line 1", "deep")]
    [InlineData("var o = {}; o.go = function () { return o.go(); }; o.go();", "on line 1", "deep")]
    [InlineData("function f() {} for (var i = 0; i < 1000; i++) for (var j = 0; j < 1000; j++) f();", "'f'", "called more than")]
    public void CallsWithoutEnd_AreStoppedAndTheFunctionNamed(string source, string function, string reason)
    {
        var outcome = JsEngine.Run(source, limits: Patient);
        outcome.Status.Should().Be(JsStatus.Stopped);
        outcome.Reason.Should().Contain(function).And.Contain(reason);
        outcome.Limit.Should().Be(JsLimit.Rounds);
    }

    [Theory]
    [InlineData("var s = 'x'; while (true) s += s;")]
    [InlineData("var s = 'xxxxxxxxxxxxxxxxxxxx'; while (true) s = s + 'y';")]
    [InlineData("var a = []; while (true) a.push([1, 2, 3]);")]
    [InlineData("var a = [1]; while (true) a = a.concat(a);")]
    [InlineData("var o = {}; for (var i = 0; ; i++) o['k' + i] = {};")]
    public void GrowingTextAndLists_AreStoppedAsTooMuchMemory(string source)
    {
        var outcome = JsEngine.Run(source, limits: Unbounded);
        outcome.Status.Should().Be(JsStatus.Stopped);
        outcome.Limit.Should().Be(JsLimit.Memory, outcome.Reason);
    }

    [Theory]
    [InlineData("for (var i = 0; ; i++) for (var j = 0; j < 90000; j++);")]
    [InlineData("var s = 'x'; for (var i = 0; i < 18; i++) s += s; for (;; i++) s.indexOf('y');")]
    public void WorkWithoutEnd_IsStoppedByTheStepsOrTheTime(string source)
    {
        var outcome = JsEngine.Run(source);
        outcome.Status.Should().Be(JsStatus.Stopped);
        outcome.Limit.Should().Be(JsLimit.Time, outcome.Reason);
    }

    [Theory]
    [InlineData("while (true) {}")]
    [InlineData("var f = function () { f(); }; f();")]
    [InlineData("var s = 'x'; while (true) s += s;")]
    public void ALimit_CannotBeCaughtByTheScript(string source)
    {
        var outcome = JsEngine.Run($"while (true) {{ try {{ {source} }} catch (e) {{ }} finally {{ continue; }} }}", limits: Patient);
        outcome.Status.Should().Be(JsStatus.Stopped);
        outcome.Limit.Should().NotBe(JsLimit.None);
    }

    [Theory]
    [InlineData("var n = 0; for (var i = 0; i < 90000; i++) n = 1 - n; n", 0d)]
    [InlineData("var a = []; for (var i = 0; i < 5000; i++) a.push(i % 3); var n = 0; for (i = 0; i < a.length; i++) n += a[i]; n", 4999d)]
    [InlineData("var x = 0, z = 0; for (var i = 0; i < 3000; i++) { x = -x; z = 1 / x; } z > 0", true)]
    [InlineData("function find(a, v) { for (var i = 0; i < a.length; i++) if (a[i] == v) return i; return -1; } var a = 'x,y,z'.split(','); var n = 0; for (var k = 0; k < 4000; k++) n += find(a, 'z'); n", 8000d)]
    public void ALongLoopThatEnds_IsNotStopped(string source, object expected)
    {
        var outcome = JsEngine.Run(source);
        outcome.Ran.Should().BeTrue(outcome.Reason);
        outcome.Value.Should().Be(expected);
    }

    [Fact]
    public void AHostThatChangesItself_KeepsALoopFromCountingAsRepeating()
    {
        var host = new Countdown(3000);
        var outcome = JsEngine.Run("while (this.left > 0) {} 'done'", host);
        outcome.Ran.Should().BeTrue(outcome.Reason);
    }

    [Fact]
    public void AHostThatCanTellItsState_LetsALoopOverItCountAsRepeating()
    {
        var outcome = JsEngine.Run("while (this.left != 1) this.left = 5;", new Settable(), Patient);
        outcome.Limit.Should().Be(JsLimit.Repeats, outcome.Reason);
    }

    [Fact]
    public void ALeftOutPartInAFunction_StopsTheScriptOnlyWhenReached()
    {
        const string left = "function left() { return eval('1'); } ";
        JsEngine.Run(left + "1 + 1").Value.Should().Be(2d);
        var outcome = JsEngine.Run(left + "left()");
        outcome.Status.Should().Be(JsStatus.Stopped);
        outcome.Reason.Should().Contain("function from text");
        outcome.Limit.Should().Be(JsLimit.None);
        JsEngine.Run("function send() { var x = <a><b c='1'/>text</a>; return x; } 1 < 2").Value.Should().Be(true);
        JsEngine.Run("var x = <a>text</a>;").Status.Should().Be(JsStatus.Refused);
        JsEngine.Run("function f() { return JSON.parse('1'); } f()").Reason.Should().Contain("JSON");
    }

    [Fact]
    public void ThisInAPlainCall_IsNotGuessed() =>
        JsEngine.Run("function f() { return this.other; } f()", new Settable()).Reason.Should().Contain("'this'");

    private sealed class Countdown(int left) : IJsHost, IJsObject
    {
        private int _left = left;
        public object? This => this;
        public bool TryGetGlobal(string name, out object? value) { value = null; return false; }
        public bool TryGet(string name, out object? value) { value = (double)_left--; return name == "left"; }
        public bool TrySet(string name, object? value) => false;
        public bool TryCall(string name, IReadOnlyList<object?> args, out object? value) { value = null; return false; }
    }

    private sealed class Settable : IJsHost, IJsObject
    {
        private object? _left = 9d;
        public object? This => this;
        public object CaptureState() => _left!;
        public bool IsInState(object state) => Equals(state, _left);
        public bool TryGetGlobal(string name, out object? value) { value = null; return false; }
        public bool TryGet(string name, out object? value) { value = _left; return name == "left"; }
        public bool TrySet(string name, object? value) { _left = value; return true; }
        public bool TryCall(string name, IReadOnlyList<object?> args, out object? value) { value = null; return false; }
    }
}
