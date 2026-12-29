using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Xfa;
using static Excise.Core.Tests.Xfa.XfaButtonTests;
using static Excise.Core.Tests.Xfa.XfaJavaScriptTests;

namespace Excise.Core.Tests.Xfa;

/// <summary>#2633: a script starts another object's script, keeps values of its own on objects, and writes to the form's data.</summary>
public class XfaStartedScriptTests
{
    private const string FormCalc = "<event activity=\"click\"><script>A.rawValue = Concat(\"by \", $.name)</script></event>";

    [Theory]
    [InlineData("B.execEvent('exit'); A.rawValue += B.rawValue;", "from B1")]
    [InlineData("for (var i = 0; i < 3; i++) B.execEvent('exit'); A.rawValue += B.rawValue;", "from B3")]
    [InlineData("Other.execEvent('click');", "by Other")]
    [InlineData("var x = 1; B.execEvent('exit'); A.rawValue = x;", "1")]
    [InlineData("B.execEvent('enter'); A.rawValue = 'nothing';", "nothing")]
    [InlineData("Sum.execEvent('calculate'); A.rawValue = Sum.rawValue;", "7")]
    [InlineData("Sum.execCalculate(); A.rawValue = Sum.rawValue;", "7")]
    [InlineData("Tools.go(B); A.rawValue += Tools.count;", "from B2")]
    public void AScriptStartsAnother_AndGoesOnWithWhatItDid(string source, string expected)
    {
        using var document = Form("<variables><script name=\"Tools\" contentType=\"application/x-javascript\">var count = 0; function go(f) { count++; f.execEvent('exit'); }</script></variables>"
            + Click("Go", 1, source) + Button("Other", 2, FormCalc) + TextField("A", 1)
            + TextField("B", 2, On("exit", "var x = 5; Tools.count++; A.rawValue = 'from ' + this.name; this.rawValue = Number(this.rawValue) + 1;"))
            + TextField("Sum", 3, Calculate("3 + 4")));
        var change = Press(document, "Go")!;
        Problems(document).Should().BeEmpty();
        Value(document, "A").Should().Be(expected);
        var undo = XfaFormWork.Restore(document, change.Before);
        undo.Run(default, TestContext.Current.CancellationToken);
        undo.Apply();
        (Value(document, "A"), Value(document, "B")).Should().Be(("", ""));
    }

    [Theory]
    [InlineData("A.execEvent('exit')", "start each other without end")]
    [InlineData("Bad.execEvent('exit')", "exit on 'Bad'")]
    [InlineData("try { Bad.execEvent('exit') } catch (e) { }", "exit on 'Bad'")]
    [InlineData("Send.execEvent('click')", "sends the form")]
    [InlineData("Link.execEvent('click')", "opens a web page")]
    [InlineData("Loop.execEvent('exit')", "repeats itself")]
    public void AStartedScriptThatFails_UndoesBoth(string source, string why)
    {
        using var document = Form(Click("Go", 1, "A.rawValue = 'x'; " + source) + Click("Link", 2, "xfa.host.gotoURL('https://example.org')")
            + Button("Send", 3, "<event activity=\"click\"><submit format=\"xml\" target=\"https://example.org\"/></event>")
            + TextField("A", 1, On("exit", "B.execEvent('exit')")) + TextField("B", 2, On("exit", "A.execEvent('exit')"))
            + TextField("Bad", 3, On("exit", "A.rawValue = 'y'; nothing.there()")) + TextField("Loop", 4, On("exit", "while (true) A.rawValue = 'z';")), "<A>kept</A>");
        Press(document, "Go");
        Problems(document).Should().ContainSingle().Which.Should().Contain(why);
        Value(document, "A").Should().Be("kept");
    }

    /// <summary>India's LLP Form 1 and MGT-14 find out this way, as they open, whether JavaScript is on.</summary>
    [Fact]
    public void AFormula_StartsJavaScript_AndUsesWhatItDid()
    {
        using var document = Open(Pdf(TextField("A", 1)
            + TextField("B", 2, "<event activity=\"initialize\"><script>Probe.execEvent(\"click\")\nif (A.rawValue &lt;&gt; \"on\") then $.rawValue = \"off\" else $.rawValue = \"found\" endif</script></event>")
            + Click("Probe", 1, "A.rawValue = 'on';"), ""), out var result);
        result.ScriptFailures.Should().BeEmpty();
        Value(document, "B").Should().Be("found");
    }

    [Theory]
    [InlineData("Go.execEvent(\"click\")", "start each other without end")]
    [InlineData("Bad.execEvent(\"click\")", "click on 'Bad'")]
    [InlineData("Mixed.execEvent(\"click\")", "from a formula that JavaScript started")]
    public void AFormulaThatStartsAFailingScript_IsUndoneWithIt(string formula, string why)
    {
        using var document = Form(Button("Go", 1, $"<event activity=\"click\"><script>A.rawValue = 1\n{formula}</script></event>") + TextField("A", 1)
            + Click("Bad", 2, "A.rawValue = 2; nothing.there();") + Click("Mixed", 3, "Go.execEvent('click');"), "<A>kept</A>");
        Press(document, "Go");
        Problems(document).Should().ContainSingle().Which.Should().Contain(why);
        Value(document, "A").Should().Be("kept");
    }

    [Fact]
    public void AStartedScript_HasNoEntryOfItsOwn()
    {
        using var document = Form(TextField("A", 1, On("exit", "B.execEvent('change'); C.rawValue = xfa.event.newText;"))
            + TextField("B", 2, On("change", "C.rawValue = xfa.event.newText;")) + TextField("C", 3));
        Set(document, "A", "typed");
        Problems(document).Should().ContainSingle().Which.Should().Contain("xfa.event.newText");
        Value(document, "C").Should().BeEmpty();
    }

    [Fact]
    public void AnOpeningScript_StartsAnother()
    {
        using var document = Open(Pdf(TextField("A", 1) + TextField("B", 2, On("initialize", "Other.execEvent('click');")) + Button("Other", 1, FormCalc), ""), out var result);
        result.ScriptFailures.Should().BeEmpty();
        Value(document, "A").Should().Be("by Other");
    }

    /// <summary>A US insurance form does this in 28 fields: the check remembers its result on the field and starts the exit script, which starts the check when that hasn't run.</summary>
    [Fact]
    public void ACheckAndAnExitScript_ThatStartEachOther_EndByWhatTheyRemember()
    {
        using var document = Form(TextField("A", 1, On("exit", "if (!(this.tst)) { if (this.tst == undefined) this.execEvent('validate'); else xfa.host.setFocus(this.somExpression); } else B.rawValue = this.rawValue;")
            + $"<validate>{Js("this.tst = this.rawValue.length < 4; this.tst || Boolean(this.execEvent('exit'));")}</validate>") + TextField("B", 2));
        Set(document, "A", "123");
        Problems(document).Should().BeEmpty();
        document.XfaFillSession!.LastCheckProblems.Should().BeEmpty();
        Set(document, "A", "12");
        Value(document, "B").Should().Be("12");
        Set(document, "A", "12345");
        document.XfaFillSession!.LastCheckProblems.Should().ContainSingle();
        Problems(document).Should().BeEmpty();
    }

    [Fact]
    public void WhatAScriptKeepsOnAnObject_LastsWhileTheFormIsOpen_AndIsNotInTheFile()
    {
        using var document = Form(Click("Go", 1, "A.seen = (A.seen || 0) + 1; A.note = 'secret-7'; B.rawValue = A.seen + ':' + A.note + ':' + A.never;")
            + Click("Other", 2, "A.never = null; A.rawValue = A.unheard;") + TextField("A", 1) + TextField("B", 2));
        Press(document, "Go");
        Press(document, "Go");
        Value(document, "B").Should().Be("2:secret-7:undefined");
        document.XfaFillSession!.Presence.Values.Should().Contain(v => v.Contains("secret-7"));

        Press(document, "Other");
        Problems(document).Should().ContainSingle().Which.Should().Contain("unheard");

        using var saved = Open(document.SaveToBytes(), out _);
        saved.XfaFillSession!.Presence.Should().NotContain(p => p.Value.Contains("secret-7"));
    }

    [Fact]
    public void ASectionWithoutRows_IsUndefined_SoThatAScriptCanFindOut()
    {
        using var document = Form(Click("Go", 1, "var n; try { n = this.parent.Row.instanceManager.count; } catch (e) { this.parent._Row.addInstance(1); } A.rawValue = _Row.count;") + TextField("A", 1)
            + $"<subform name=\"Row\"><occur min=\"0\" max=\"-1\"/>{TextField("Item", 0)}</subform>");
        Press(document, "Go");
        Problems(document).Should().BeEmpty();
        Value(document, "A").Should().Be("1");
    }

    [Theory]
    [InlineData("$record.info.state.value = 'new'; $record.info.typeName = 'kind'; A.rawValue = $record.info.state.value;", true)]
    [InlineData("$record.info.state = \"new\"\n$record.info.typeName = \"kind\"\nA.rawValue = $record.info.state", false)]
    public void AnEventScript_WritesTheFormsData_AndOneUndoTakesItBack(string source, bool javaScript)
    {
        using var document = Form(Button("Go", 1, javaScript ? On("click", source) : $"<event activity=\"click\"><script>{source}</script></event>") + TextField("A", 1),
            "<info><first>1</first><state>old</state></info>");
        var change = Press(document, "Go")!;
        Problems(document).Should().BeEmpty();
        (Value(document, "A"), Stored(document, "state"), Stored(document, "first")).Should().Be(("new", "new", "1"));
        XfaPackets.TryRead(document, out var packets, out _).Should().BeTrue();
        packets!.DataRoot!.Elements().First(e => e.Name.LocalName == "info").Attribute("typeName")!.Value.Should().Be("kind");

        var undo = XfaFormWork.Restore(document, change.Before);
        undo.Run(default, TestContext.Current.CancellationToken);
        undo.Apply();
        Stored(document, "state").Should().Be("old");
    }

    [Theory]
    [InlineData("$record.A.value = 'data'; B.rawValue = A.rawValue;", "data", "data")]
    [InlineData("A.rawValue = 'field'; B.rawValue = $record.A.value;", "field", "field")]
    public void DataThatAFieldShows_IsOneValueWithIt(string source, string a, string b)
    {
        using var document = Form(Click("Go", 1, source) + TextField("A", 1) + TextField("B", 2), "<A>old</A>");
        Press(document, "Go");
        Problems(document).Should().BeEmpty();
        (Value(document, "A"), Value(document, "B"), Stored(document, "A")).Should().Be((a, b, a));
    }

    [Theory]
    [InlineData("$record.missing.value = 'x';")]
    [InlineData("$record.info.loadXML('&lt;a/>');")]
    [InlineData("$record.info.value = 'x';")]
    [InlineData("$record.info.state.value = 'x'; nothing.there();")]
    public void WhatTheDataCannotTake_ChangesNothing(string source)
    {
        using var document = Form(Click("Go", 1, source) + TextField("A", 1), "<info><state>old</state></info>");
        Press(document, "Go");
        Problems(document).Should().ContainSingle();
        Stored(document, "state").Should().Be("old");
    }
}
