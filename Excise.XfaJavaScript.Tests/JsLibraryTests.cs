using AwesomeAssertions;
using Excise.XfaJavaScript;
using Xunit;

namespace Excise.XfaJavaScript.Tests;

/// <summary>#2878: scripts that others use by name, and what stays in them from one script to the next.</summary>
public class JsLibraryTests
{
    private static Host With(params JsLibrary[] libraries) => new(libraries);

    [Fact]
    public void ItsFunctionsAndVariables_AreUsedByName()
    {
        var host = With(JsLibrary.Read("Sums", "var rate = 0.5; function half(n) { return n * rate; }"),
            JsLibrary.Read("Texts", "function show(n) { return Sums.half(n) + ' EUR'; }"));
        JsEngine.Run("Texts.show(5) + Sums.rate + typeof Sums.none", host).Value.Should().Be("2.5 EUR0.5undefined");
    }

    [Fact]
    public void ItsVariables_AreNotSeenWithoutItsName() =>
        JsEngine.Run("hidden", With(JsLibrary.Read("A", "var hidden = 1;"))).Reason.Should().Contain("hidden");

    [Fact]
    public void ItSeesTheScriptThatCallsIt_OnlyThroughWhatItIsGiven() =>
        JsEngine.Run("var mine = 1; A.f()", With(JsLibrary.Read("A", "function f() { return typeof mine; }"))).Value.Should().Be("undefined");

    [Fact]
    public void AValueLeftByOneScript_IsThereForTheNext()
    {
        var host = With(JsLibrary.Read("A", "var n = 0; function next() { return ++n; }"));
        JsEngine.Run("A.next(); A.next()", host).Value.Should().Be(2d);
        JsEngine.Run("A.n = A.n + 10; A.next()", host).Value.Should().Be(13d);
        JsEngine.Run("A.n", host).Value.Should().Be(13d);
    }

    [Fact]
    public void AScriptThatIsStopped_LeavesNothing()
    {
        var host = With(JsLibrary.Read("A", "var n = 1; var list = [1];"));
        JsEngine.Run("A.n = 2; A.list.push(2); while (true) {}", host).Status.Should().Be(JsStatus.Stopped);
        JsEngine.Run("A.n + '/' + A.list.length", host).Value.Should().Be("1/1");
    }

    [Theory]
    [InlineData("A.list.push(4);")]
    [InlineData("A.list[0] = 4;")]
    [InlineData("A.box.inner.x = 4; A.box.inner.y = A.list;")]
    [InlineData("A.keep(4);")]
    [InlineData("A.list = [4];")]
    [InlineData("var a = A.list; a.name = 4;")]
    public void AChangedListOrObject_IsNotGuessedLater(string change)
    {
        var host = With(JsLibrary.Read("A", "var list = [1]; var box = {inner: {x: 1}}; var fine = 'ok'; function keep(v) { box.inner.x = v; }"));
        JsEngine.Run(change, host).Ran.Should().BeTrue();
        JsEngine.Run("A.fine", host).Value.Should().Be("ok");
        var later = JsEngine.Run("A.list.length + A.box.inner.x + A.keep(1)", host);
        later.Status.Should().Be(JsStatus.Stopped);
        later.Reason.Should().Contain("earlier script").And.Contain("'A'");
    }

    [Fact]
    public void AChangeInsideAFunctionsOwnVariables_IsNotGuessedLater()
    {
        var host = With(JsLibrary.Read("A", "var next = (function () { var n = 0; return function () { return ++n; }; })();"));
        JsEngine.Run("A.next()", host).Value.Should().Be(1d);
        JsEngine.Run("A.next()", host).Reason.Should().Contain("earlier script");
    }

    [Fact]
    public void ABrokenLibrary_StopsWhatUsesItWithTheReason()
    {
        JsEngine.Run("A.f()", With(JsLibrary.Read("A", "let x = 1;"))).Reason.Should().Contain("'A'").And.Contain("let");
        JsEngine.Run("A.f()", With(JsLibrary.Read("A", "missing();"))).Reason.Should().Contain("'A'").And.Contain("missing");
    }

    [Fact]
    public void RestoringWhatItRemembered_UndoesLaterScripts()
    {
        var library = JsLibrary.Read("A", "var n = 0;");
        var host = With(library);
        JsEngine.Run("A.n = 1", host);
        var before = library.Remembered;
        var copy = library.Copy();
        JsEngine.Run("A.n = 2", host);
        library.Restore(before);
        JsEngine.Run("A.n", host).Value.Should().Be(1d);
        JsEngine.Run("A.n", With(copy)).Value.Should().Be(1d);
    }

    [Fact]
    public void ALoopThatOnlyChangesALibraryBackAndForth_Repeats() =>
        JsEngine.Run("while (true) A.flip()", With(JsLibrary.Read("A", "var on = false; function flip() { on = !on; }")))
            .Limit.Should().Be(JsLimit.Repeats);

    private sealed class Host(JsLibrary[] libraries) : IJsHost
    {
        public object? This => null;

        public bool TryGetGlobal(string name, out object? value)
        {
            value = libraries.FirstOrDefault(l => l.Name == name);
            return value != null;
        }
    }
}
