using AwesomeAssertions;
using Excise.Core.Document;
using static Excise.Xfa.Tests.XfaJavaScriptTests;

namespace Excise.Xfa.Tests;

/// <summary>#2878: pressing a button of a dynamic XFA form runs its click script, and nothing it can start leaves the form.</summary>
public class XfaButtonTests
{
    internal static string Button(string name, int row, string inner, string attrs = "") =>
        $"<field name=\"{name}\" x=\"5in\" y=\"{row * 0.4:0.0}in\" w=\"1in\" h=\"0.3in\"{attrs}><ui><button/></ui>"
        + $"<caption><value><text>Do {name}</text></value></caption>{inner}</field>";

    internal static string Click(string name, int row, string source) => Button(name, row, On("click", source));

    /// <summary>Press a button as the app does, answering what its script asks. Null when a limit or an error left nothing to apply.</summary>
    internal static XfaFillChange? Press(PdfDocument document, string name, params int[] answers)
    {
        var given = new List<(XfaQuestion, int)>();
        while (true)
        {
            var work = XfaFormWork.Press(document, Path(name));
            work.Answers = given;
            work.Run(default, TestContext.Current.CancellationToken);
            if (work.Question is not { } question)
                return work.Apply();
            given.Add((question, given.Count < answers.Length ? answers[given.Count] : question.Refusal));
        }
    }

    internal static IReadOnlyList<string> Problems(PdfDocument document) => document.XfaFillSession!.TakeNewScriptProblems();

    [Fact]
    public void Press_RunsTheScript_StoresWhatItSets_AndCanBeUndone()
    {
        using var document = Form(Click("Go", 1, "A.rawValue = 'set'; C.presence = 'hidden'; xfa.host.messageBox('Done');")
            + TextField("A", 1) + TextField("B", 2, Calculate("A.rawValue + '!'")) + TextField("C", 3), "<A>old</A>");
        document.GetAcroForm()!.FindField(Path("Go"))!.XfaEditInfo!.Editable.Should().BeTrue();

        var change = Press(document, "Go")!;

        Problems(document).Should().BeEmpty();
        (Value(document, "A"), Value(document, "B"), Stored(document, "A")).Should().Be(("set", "set!", "set"));
        document.XfaFillSession!.Find(Path("C"))!.Presence.Should().Be("hidden");
        document.XfaFillSession!.TakeNewMessages().Should().Equal("Done");
        document.XfaFillSession!.LastChange.Should().BeSameAs(change);

        var undo = XfaFormWork.Restore(document, change.Before);
        undo.Run(default, TestContext.Current.CancellationToken);
        undo.Apply();
        (Value(document, "A"), document.XfaFillSession!.Find(Path("C"))!.Presence).Should().Be(("old", "visible"));
    }

    [Fact]
    public void AButtonThatOnlySaysSomething_ChangesNothing()
    {
        using var document = Form(Click("Help", 1, "xfa.host.messageBox('Fill in A')") + TextField("A", 1));
        var before = document.SaveToBytes().Length;
        Press(document, "Help").Should().NotBeNull();
        document.XfaFillSession!.LastChange.Should().BeNull();
        document.XfaFillSession!.TakeNewMessages().Should().Equal("Fill in A");
        document.SaveToBytes().Length.Should().Be(before);
    }

    [Theory]
    [InlineData("xfa.host.gotoURL('https://example.org/x')", "https://example.org/x")]
    [InlineData("app.launchURL('https://example.org/x', true)", "https://example.org/x")]
    [InlineData("xfa.host.print(1, '0', '0', 0, 0, 0, 0, 0)", "prints")]
    [InlineData("xfa.host.print(1, '0', (xfa.host.numPages - 1).toString(), 0, 1, 0, 0, 0)", "prints")]
    [InlineData("app.execMenuItem('SaveAs')", "SaveAs")]
    [InlineData("app.mailMsg(false, 'a@example.org')", "sends the form")]
    [InlineData("xfa.connectionSet.Data.execute(0)", "goes online")]
    [InlineData("xfa.host.exportData('x.xml')", "file")]
    [InlineData("event.target.submitForm('https://example.org')", "event")]
    [InlineData("while (true) { A.rawValue = 'a'; A.rawValue = 'b'; }", "repeats itself")]
    [InlineData("function f() { f(); } f();", "too many rounds")]
    public void WhatAButtonMayNotDo_UndoesItsScript_AndIsSaid_EachTime(string source, string why)
    {
        using var document = Form(Click("Go", 1, (source.Contains("numPages") ? "" : "A.rawValue = 'changed'; ") + source) + TextField("A", 1), "<A>kept</A>");
        for (var press = 1; press <= 2; press++)
        {
            Press(document, "Go");
            Problems(document).Should().ContainSingle().Which.Should().Contain("click on 'Go'").And.Contain(why);
            Stored(document, "A").Should().Be("kept");
            document.XfaFillSession!.LastChange.Should().BeNull();
        }
    }

    [Theory]
    [InlineData("<event activity=\"click\"><submit format=\"xml\" target=\"https://example.org\"/></event>", "", "sends the form")]
    [InlineData("", "", "no script")]
    [InlineData("<event activity=\"click\"><script contentType=\"application/x-javascript\" runAt=\"server\">1</script></event>", "", "no script")]
    [InlineData("<event activity=\"click\"><script contentType=\"application/x-javascript\">1</script></event>", " access=\"protected\"", "locked")]
    public void AButtonThatDoesNothingHere_SaysWhy_AndCannotBePressed(string inner, string attrs, string why)
    {
        using var document = Form(Button("Go", 1, inner, attrs));
        document.GetAcroForm()!.FindField(Path("Go"))!.XfaEditInfo!.ReadOnlyReasons.Should().ContainSingle().Which.Should().Contain(why);
        var press = () => Press(document, "Go");
        press.Should().Throw<InvalidOperationException>().WithMessage($"*{why}*");
    }

    [Fact]
    public void AQuestion_IsAskedBeforeAnythingChanges_AndTheScriptGoesOnWithTheAnswer()
    {
        using var document = Form(Click("Clear", 1, "if (xfa.host.messageBox('Clear A?', 'Sure', 1, 2) == 4) A.rawValue = ''; else B.rawValue = 'no';")
            + TextField("A", 1) + TextField("B", 2), "<A>x</A>");
        var work = XfaFormWork.Press(document, Path("Clear"));
        work.Answers = [];
        work.Run(default, TestContext.Current.CancellationToken);
        work.Question.Should().Be(new XfaQuestion("Clear A?", XfaQuestionButtons.YesNo));

        Press(document, "Clear", XfaQuestion.No);
        (Value(document, "A"), Value(document, "B")).Should().Be(("x", "no"));
        Press(document, "Clear", XfaQuestion.Yes);
        Value(document, "A").Should().BeEmpty();
    }

    /// <summary>A fault of Excise's own costs the script that met it, not the form: its changes are taken back and the form stays open.</summary>
    [Fact]
    public void AnUnexpectedErrorInAScript_FailsOnlyThatScript()
    {
        using var document = Form(Click("Go", 1, "A.rawValue = 'half'; xfa.host.messageBox('Sure?', 'T', 1, 2);") + TextField("A", 1) + Click("Next", 2, "A.rawValue = 'next';"), "<A>x</A>");
        var work = XfaFormWork.Press(document, Path("Go"));
        work.Answers = new BrokenAnswers();
        work.Run(default, TestContext.Current.CancellationToken);
        work.Apply();

        Problems(document).Should().ContainSingle().Which.Should().Contain("Go").And.Contain(nameof(NullReferenceException));
        Value(document, "A").Should().Be("x");
        Press(document, "Next");
        Value(document, "A").Should().Be("next");
    }

    private sealed class BrokenAnswers : IReadOnlyList<(XfaQuestion, int)>
    {
        public int Count => throw new NullReferenceException();
        public (XfaQuestion, int) this[int index] => throw new NullReferenceException();
        public IEnumerator<(XfaQuestion, int)> GetEnumerator() => throw new NullReferenceException();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void AScriptThatKeepsAsking_IsStopped_AndOneThatCannotAskIsToo()
    {
        using var document = Form(Click("Nag", 1, "while (app.alert('Agree?', 2, 2) != 4) {}") + TextField("A", 1, On("exit", "app.alert('Sure?', 2, 1)")));
        Press(document, "Nag");
        Problems(document).Should().ContainSingle().Which.Should().Contain("asked more than");
        Set(document, "A", "x");
        Problems(document).Should().ContainSingle().Which.Should().Contain("asks a question");
    }

    [Fact]
    public void Reset_PutsBackWhatTheFormWasMadeWith()
    {
        const string group = "<exclGroup name=\"Pick\" x=\"1in\" y=\"3in\"><field name=\"P1\" w=\"1in\" h=\"0.2in\"><ui><checkButton/></ui><items><text>one</text></items></field>"
            + "<field name=\"P2\" y=\"0.3in\" w=\"1in\" h=\"0.2in\"><ui><checkButton/></ui><items><text>two</text></items></field></exclGroup>";
        using var document = Form(Click("All", 1, "xfa.host.resetData();") + Click("One", 2, "xfa.host.resetData(B.somExpression);")
            + TextField("A", 1, "<value><text>start</text></value>") + TextField("B", 2) + TextField("C", 3, Calculate("A.rawValue + B.rawValue")) + group,
            "<A>a</A><B>b</B><Pick>two</Pick>");

        Press(document, "One");
        Problems(document).Should().BeEmpty();
        (Value(document, "A"), Value(document, "B"), Value(document, "Pick")).Should().Be(("a", "", "two"));
        Press(document, "All");
        Problems(document).Should().BeEmpty();
        (Value(document, "A"), Value(document, "C"), Value(document, "Pick"), Stored(document, "Pick")).Should().Be(("start", "startnull", "", ""));
    }

    [Fact]
    public void Recalculate_ComesAfterTheScript_WhichCannotReadTheResultYet()
    {
        using var document = Form(Click("Go", 1, "A.rawValue = '2'; xfa.form.recalculate(1); xfa.form.recalculate; B.rawValue = xfa.host.version > 9 ? 'new' : 'old';")
            + Click("Early", 2, "A.rawValue = '3'; xfa.form.recalculate(1); B.rawValue = Sum.rawValue;")
            + TextField("A", 1) + TextField("B", 2) + TextField("Sum", 3, Calculate("'=' + A.rawValue")));
        Press(document, "Go");
        (Value(document, "Sum"), Value(document, "B")).Should().Be(("=2", "new"));
        Press(document, "Early");
        Problems(document).Should().ContainSingle().Which.Should().Contain("reads 'Sum'");
        Value(document, "Sum").Should().Be("=2");
    }
}
