using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Xfa;
using static Excise.Core.Tests.Xfa.XfaButtonTests;
using static Excise.Core.Tests.Xfa.XfaJavaScriptTests;

namespace Excise.Core.Tests.Xfa;

/// <summary>#2920: a script adds and removes rows. Each is stored in the form's data, and one Undo or a failure takes back all of it.</summary>
public class XfaRowScriptTests
{
    private static string Rows(string inner = "", string occur = "min=\"0\" max=\"4\"", string bind = "", string attrs = "") =>
        $"<subform name=\"Row\" x=\"0in\" y=\"4in\" w=\"4in\" h=\"0.4in\"{attrs}><occur {occur}/>{bind}{TextField("Item", 0)}{inner}</subform>";

    private const string Three = "<Row><Item>a</Item></Row><Row><Item>b</Item></Row><Row><Item>c</Item></Row>";

    private static string[] Items(PdfDocument document) =>
        [.. document.XfaFillSession!.Fields.Where(f => f.SomPath.EndsWith("Item[0]", StringComparison.Ordinal)).Select(f => f.Value ?? "")];

    private static string[] StoredItems(PdfDocument document)
    {
        XfaPackets.TryRead(document, out var packets, out _).Should().BeTrue();
        return [.. packets!.DataRoot!.Descendants().Where(e => e.Name.LocalName == "Item").Select(e => e.Value)];
    }

    [Theory]
    [InlineData("var r = _Row.addInstance(1); r.Item.rawValue = 'new' + r.index + _Row.count;", "a,b,c,new34")]
    [InlineData("_Row.removeInstance(1);", "a,c")]
    [InlineData("_Row.setInstances(1);", "a")]
    [InlineData("_Row.setInstances(4); xfa.resolveNode('Row[3]').Item.rawValue = 'z';", "a,b,c,z")]
    [InlineData("for (var i = _Row.count - 1; i >= 0; i--) _Row.removeInstance(i); _Row.addInstance().Item.rawValue = 'only';", "only")]
    [InlineData("_Row.removeInstance(0); Row.Item.rawValue += '!'; _Row.addInstance(1).Item.rawValue = 'n'; _Row.removeInstance(1);", "b!,n")]
    [InlineData("Row.instanceManager.addInstance(1); this.parent.resolveNodes('Row[*]').item(3).Item.rawValue = 'd';", "a,b,c,d")]
    public void AScript_ChangesRows_AndWhatItWritesGoesToTheRightOnes(string source, string expected)
    {
        using var document = Form(Click("Go", 1, source) + Rows(), Three);
        var change = Press(document, "Go")!;
        Problems(document).Should().BeEmpty();
        Items(document).Should().Equal(expected.Split(','));
        StoredItems(document).Where(i => i.Length > 0).Should().Equal(expected.Split(','));

        var undo = XfaFormWork.Restore(document, change.Before);
        undo.Run(default, TestContext.Current.CancellationToken);
        undo.Apply();
        Items(document).Should().Equal("a", "b", "c");
    }

    [Theory]
    [InlineData("_Row.setInstances(5);", "which has 4 at most")]
    [InlineData("_Row.removeInstance(3);", "isn't there")]
    [InlineData("_Row.removeInstance(-1);", "isn't there")]
    [InlineData("var r = Row; _Row.removeInstance(0); r.Item.rawValue = 'x';", "after removing its row")]
    [InlineData("_Row.removeInstance(0); _Row.addInstance(1); nothing.there();", "nothing")]
    [InlineData("while (true) { _Row.removeInstance(2); _Row.addInstance(1); }", "stopped")]
    [InlineData("_Row.moveInstance(0, 1);", "moveInstance")]
    public void AScriptThatFails_LeavesTheRowsAsTheyWere(string source, string why)
    {
        using var document = Form(Click("Go", 1, source) + Rows(), Three);
        Press(document, "Go");
        Problems(document).Should().ContainSingle().Which.Should().Contain(why);
        Items(document).Should().Equal("a", "b", "c");
        document.XfaFillSession!.LastChange.Should().BeNull();
    }

    [Fact]
    public void AnEndlessSection_IsStopped()
    {
        using var document = Form(Click("Go", 1, "while (true) _Row.addInstance(1);") + Rows(occur: "min=\"0\" max=\"-1\""), Three);
        Press(document, "Go");
        Problems(document).Should().ContainSingle().Which.Should().Contain("stopped");
        Items(document).Should().HaveCount(3);
    }

    [Fact]
    public void AButtonInARow_RemovesItsOwnRow_AndTheOthersKeepWhatScriptsGaveThem()
    {
        using var document = Form(Click("Hide", 1, "xfa.resolveNode('Row[2]').Item.presence = 'invisible';")
            + Rows(Click("Delete", 0, "_Row.removeInstance(this.parent.index);")), Three);
        Press(document, "Hide");
        PressAt(document, "form1[0].Row[1].Delete[0]");
        Problems(document).Should().BeEmpty();
        Items(document).Should().Equal("a", "c");
        document.XfaFillSession!.Find("form1[0].Row[1].Item[0]")!.Presence.Should().Be("invisible");
        document.XfaFillSession!.Find("form1[0].Row[0].Item[0]")!.Presence.Should().Be("visible");
    }

    [Fact]
    public void AnEntry_AddsARow_AndTheFieldsLaterScriptsRunWhereItIsNow()
    {
        using var document = Form(TextField("A", 1, On("change", "_Row.addInstance(1).Item.rawValue = 'x';") + On("exit", "B.rawValue = _Row.count;")) + TextField("B", 2)
            + Rows(On("initialize", "Item.rawValue = 'default';").Replace("<event", "<event name=\"i\"")), "");
        Set(document, "A", "1");
        Problems(document).Should().BeEmpty();
        Items(document).Should().Equal(["x"], "the row's own script runs after the row is there, and does not take the value back");
        Value(document, "B").Should().Be("1");
    }

    [Fact]
    public void AFieldThatRemovesItsRow_RunsNoMoreScripts()
    {
        using var document = Form(TextField("B", 2) + Rows(TextField("Gone", 1, On("change", "_Row.removeInstance(this.parent.index);") + On("exit", "B.rawValue = 'ran';")
            + $"<validate>{Js("false")}</validate>")), Three);
        document.GetAcroForm()!.FindField("form1[0].Row[1].Gone[0]")!.SetValue("x");
        Problems(document).Should().BeEmpty();
        Items(document).Should().Equal("a", "c");
        Value(document, "B").Should().BeEmpty();
        document.XfaFillSession!.LastCheckProblems.Should().BeEmpty();
    }

    [Fact]
    public void ANewRowsOwnScripts_HaveNotRunYet_SoItsValuesCannotBeRead()
    {
        using var document = Form(Click("Go", 1, "var r = _Row.addInstance(1); A.rawValue = r.Item.rawValue;") + TextField("A", 1)
            + Rows(TextField("Sum", 1, Calculate("1 + 1"))), "");
        Press(document, "Go");
        Problems(document).Should().ContainSingle().Which.Should().Contain("before the row's own scripts have run");
        Items(document).Should().BeEmpty();
    }

    [Theory]
    [InlineData("<bind match=\"dataRef\" ref=\"$.list.entry[*]\"/>", "<list><entry><Item>a</Item></entry><entry><Item>b</Item></entry><end/></list>", "a,b,new")]
    [InlineData("<bind match=\"dataRef\" ref=\"$record.list.entry[*]\"/>", "", "new")]
    public void RowsBoundToAListInTheData_AreAddedBehindIt(string bind, string data, string expected)
    {
        using var document = Form(Click("Go", 1, "_Row.addInstance(1).Item.rawValue = 'new';") + Click("Less", 2, "_Row.removeInstance(0);") + Rows(bind: bind), data);
        Press(document, "Go");
        Problems(document).Should().BeEmpty();
        Items(document).Should().Equal(expected.Split(','));
        StoredItems(document).Should().Equal(expected.Split(','));
        Press(document, "Less");
        Items(document).Should().Equal(expected.Split(',')[1..]);
    }

    [Theory]
    [InlineData("<bind match=\"none\"/>", "binds no data")]
    [InlineData("<bind match=\"dataRef\" ref=\"$.list.entry[0]\"/>", "dataRef")]
    public void RowsTheDataHasNoPlaceFor_AreRefused_AndSaid(string bind, string why)
    {
        using var document = Form(Click("Go", 1, "_Row.addInstance(1); A.rawValue = 'x';") + TextField("A", 1) + Rows(bind: bind));
        Press(document, "Go");
        Problems(document).Should().ContainSingle().Which.Should().Contain("adds a row of 'Row'").And.Contain(why);
        Value(document, "A").Should().BeEmpty();
    }

    [Fact]
    public void LockedRows_AreForTheFormsScripts_NotForThePerson()
    {
        using var document = Form(Click("Go", 1, "_Row.addInstance(1);") + Rows(attrs: " access=\"readOnly\""), Three);
        var byHand = () => XfaDynamicFill.AddInstance(document, "form1.Row");
        byHand.Should().Throw<InvalidOperationException>().WithMessage("*readOnly*");
        Press(document, "Go");
        Items(document).Should().HaveCount(4);
    }

    [Fact]
    public void OpeningScripts_CannotAddRows()
    {
        using var document = Open(Pdf(TextField("A", 1, On("initialize", "_Row.addInstance(1);")) + Rows(), Three), out var result);
        result.ScriptFailures.Should().ContainSingle().Which.Should().Contain("only buttons and entries");
        Items(document).Should().HaveCount(3);
    }

    [Fact]
    public void AFormsVariable_KeepsWhatAScriptWrites_UntilItIsUndone()
    {
        using var document = Form("<variables><text name=\"state\">0</text></variables>"
            + Click("Go", 1, "state.value = Number(state.value) + 1; A.rawValue = state.value;")
            + Click("Bad", 2, "state.value = 'bad'; nothing.there();") + TextField("A", 1));
        Press(document, "Go");
        Press(document, "Bad");
        var second = Press(document, "Go")!;
        Value(document, "A").Should().Be("2");
        var undo = XfaFormWork.Restore(document, second.Before);
        undo.Run(default, TestContext.Current.CancellationToken);
        undo.Apply();
        Press(document, "Go");
        Value(document, "A").Should().Be("2");
    }

    private static void PressAt(PdfDocument document, string path)
    {
        var work = XfaFormWork.Press(document, path);
        work.Run(default, TestContext.Current.CancellationToken);
        work.Apply();
    }
}
