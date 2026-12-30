using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Xfa;
using Excise.TestSupport;

namespace Excise.Core.Tests.Xfa;

/// <summary>
/// #2689 and #2690: filling a field of a dynamic XFA form reports a formula that fails, and runs the field's
/// own FormCalc change, click, exit and validate scripts. What they change is stored in the form data, kept on
/// reopening, and taken back with the entry; a script that fails is undone alone.
/// </summary>
public class XfaEventScriptTests
{
    private static string Script(string source, string attrs = "") =>
        $"<script contentType=\"application/x-formcalc\"{attrs}>{System.Security.SecurityElement.Escape(source)}</script>";

    private static string On(string activity, string source, string attrs = "") => $"<event activity=\"{activity}\"{attrs}>{Script(source)}</event>";

    private static string Text(string name, int row, string inner = "", string attrs = "") =>
        $"<field name=\"{name}\" x=\"1in\" y=\"{row * 0.5:0.0}in\" w=\"3in\" h=\"0.3in\"{attrs}><ui><textEdit/></ui>{inner}</field>";

    private static string Check(string name, int row, string inner = "") =>
        $"<field name=\"{name}\" x=\"1in\" y=\"{row * 0.5:0.0}in\" w=\"3in\" h=\"0.3in\"><ui><checkButton/></ui>"
        + $"<items><integer>1</integer><integer>0</integer></items>{inner}</field>";

    private static byte[] Pdf(string fields, string data = "") =>
        XfaTestForms.BuildPdf(XfaTestForms.Template(fields, layout: "position"), XfaTestForms.Data(data));

    private static PdfDocument Open(byte[] bytes, XfaLayoutStatus expected = XfaLayoutStatus.LaidOut, bool runFormCalc = true)
    {
        var document = PdfDocument.Open(bytes);
        var result = document.ApplyXfaLayout(new XfaLayoutOptions { RunFormCalc = runFormCalc }, TestContext.Current.CancellationToken);
        result.Status.Should().Be(expected, result.FailureReason);
        return document;
    }

    private static PdfDocument Form(string fields, string data = "") => Open(Pdf(fields, data));

    private static string Path(string name) => $"form1[0].{name}[0]";

    private static void Set(PdfDocument document, string name, string? value) =>
        document.GetAcroForm()!.FindField(Path(name))!.SetValue(value);

    private static string Value(PdfDocument document, string name) => document.XfaFillSession!.Find(Path(name))!.Value ?? "";

    private static string Stored(PdfDocument document, string name)
    {
        XfaPackets.TryRead(document, out var packets, out var reason).Should().BeTrue(reason);
        return packets!.DataRoot!.Descendants().SingleOrDefault(e => e.Name.LocalName == name)?.Value ?? "";
    }

    private static string Presence(PdfDocument document, string name) =>
        XfaFormSom.ResolveChain(document.XfaFillSession!.Form, Path(name))![^1].Presence;

    private static IReadOnlyList<string> Problems(PdfDocument document) => document.XfaFillSession!.TakeNewScriptProblems();

    // ------------------------------------------------------------ #2689

    [Fact]
    public void AFormulaThatStartsToFail_IsReportedOnce_AndClearsWhenItWorksAgain()
    {
        using var document = Form(Text("Count", 1) + Text("Each", 2, $"<calculate>{Script("100 / Count")}</calculate>"), "<Count>4</Count>");
        var session = document.XfaFillSession!;
        session.CalculationProblems.Should().BeEmpty();
        Value(document, "Each").Should().Be("25");

        Set(document, "Count", "0");
        session.CalculationProblems.Should().ContainSingle().Which.Should().Contain("Each");
        Problems(document).Should().ContainSingle().Which.Should().Contain("Each");

        Set(document, "Count", "0.0");
        Problems(document).Should().BeEmpty("it failed before this fill too");

        Set(document, "Count", "5");
        session.CalculationProblems.Should().BeEmpty();
        Value(document, "Each").Should().Be("20");
    }

    // ------------------------------------------------------------ what runs

    [Fact]
    public void TickingOneBox_ClearsTheOther_InTheDataToo()
    {
        using var document = Form(
            Check("Yes", 1, On("click", "No.rawValue = 0")) + Check("No", 2, On("click", "Yes.rawValue = 0")), "<No>1</No>");

        Set(document, "Yes", "1");

        Stored(document, "Yes").Should().Be("1");
        Stored(document, "No").Should().NotBe("1");
        document.GetAcroForm()!.FindField(Path("No"))!.Value.Should().NotBe("1");
        Problems(document).Should().BeEmpty();
        document.XfaFillSession!.LastChange.Should().NotBeNull();
    }

    [Fact]
    public void Scripts_RunInOrder_EachOnWhatTheLastOneLeft_AndCalculationsFollow()
    {
        using var document = Form(
            Check("Go", 1, On("exit", "Log.rawValue = Concat(Log, \"e\")") + On("click", "Log.rawValue = Concat(Log, \"k\")")
                + On("change", "Log.rawValue = Concat(Log, \"c\")"))
            + Text("Log", 2)
            + Text("Twice", 3, $"<calculate>{Script("Concat(Log, Log)")}</calculate>"));

        Set(document, "Go", "1");

        Stored(document, "Log").Should().Be("cke");
        Value(document, "Twice").Should().Be("ckecke");
    }

    [Fact]
    public void Text_IsNotClicked_AndSeesItsNewAndOldText()
    {
        using var document = Form(
            Text("A", 1, On("click", "B.rawValue = \"clicked\"") + On("change", "C.rawValue = Concat($event.prevText, \">\", $event.newText, \">\", $.rawValue)"))
            + Text("B", 2) + Text("C", 3), "<A>old</A>");

        Set(document, "A", "new");

        Stored(document, "B").Should().BeEmpty();
        Stored(document, "C").Should().Be("old>new>new");
    }

    [Theory]
    [InlineData("<event activity=\"exit\"><script contentType=\"application/x-perl\">B.rawValue = 1</script></event>")]
    [InlineData("<event activity=\"exit\"><script contentType=\"application/x-javascript\" runAt=\"server\">B.rawValue = 1</script></event>")]
    [InlineData("<event activity=\"docReady\"><script contentType=\"application/x-javascript\">B.rawValue = 1</script></event>")]
    [InlineData("<event activity=\"exit\"><script contentType=\"application/x-formcalc\" runAt=\"server\">B.rawValue = 1</script></event>")]
    [InlineData("<event activity=\"exit\" ref=\"$host\"><script contentType=\"application/x-formcalc\">B.rawValue = 1</script></event>")]
    [InlineData("<event activity=\"enter\"><script contentType=\"application/x-formcalc\">B.rawValue = 1</script></event>")]
    [InlineData("<event activity=\"mouseDown\"><script contentType=\"application/x-formcalc\">B.rawValue = 1</script></event>")]
    public void OtherScripts_DoNotRun(string ev)
    {
        using var document = Form(Text("A", 1, ev) + Text("B", 2));
        Set(document, "A", "x");
        Stored(document, "B").Should().BeEmpty();
        document.XfaFillSession!.LastChange.Should().BeNull();
        Problems(document).Should().BeEmpty();
    }

    [Fact]
    public void AValueAScriptSets_SetsOffNoFurtherScript()
    {
        using var document = Form(
            Text("A", 1, On("exit", "B.rawValue = \"b\"")) + Text("B", 2, On("exit", "A.rawValue = \"looped\"") + On("change", "C.rawValue = \"looped\""))
            + Text("C", 3));
        Set(document, "A", "a");
        (Stored(document, "A"), Stored(document, "B"), Stored(document, "C")).Should().Be(("a", "b", ""));
    }

    [Fact]
    public void FormCalcTurnedOff_RunsNoEventScript()
    {
        using var document = Open(Pdf(Text("A", 1, On("exit", "B.rawValue = 1")) + Text("B", 2)), runFormCalc: false);
        Set(document, "A", "x");
        Stored(document, "B").Should().BeEmpty();
    }

    [Fact]
    public void RadioGroup_RunsTheChosenButtonsScripts_AndAScriptCanChooseAButton()
    {
        static string Group(string name, int row, string inner = "") =>
            $"<exclGroup name=\"{name}\" x=\"1in\" y=\"{row * 0.5:0.0}in\" w=\"3in\" h=\"0.3in\" layout=\"lr-tb\">"
            + $"<field name=\"M{name}\" w=\"1in\" h=\"0.3in\"><ui><checkButton shape=\"round\"/></ui><items><text>M</text></items>{inner}</field>"
            + $"<field name=\"F{name}\" w=\"1in\" h=\"0.3in\"><ui><checkButton shape=\"round\"/></ui><items><text>F</text></items></field></exclGroup>";
        using var document = Form(Group("One", 1, On("click", "Two.rawValue = \"F\"\nNote.rawValue = One.rawValue")) + Group("Two", 2) + Text("Note", 3),
            "<Two>M</Two>");

        Set(document, "One", "M");

        Problems(document).Should().BeEmpty();
        (Stored(document, "One"), Stored(document, "Two"), Stored(document, "Note")).Should().Be(("M", "F", "M"));
    }

    // ------------------------------------------------------------ failures

    [Theory]
    [InlineData("B.rawValue = 1\n$host.messageBox(\"x\")")]
    [InlineData("$record.missing = 1")]
    [InlineData("B.rawValue = 1\nC.access = \"open\"")]
    [InlineData("B.rawValue = C.mandatory")]
    [InlineData("B.rawValue = 1 / 0")]
    [InlineData("B.rawValue = 1\nLoose.rawValue = 2")]
    [InlineData("B.rawValue = (")]
    [InlineData("B.rawValue = Twin.rawValue")]
    [InlineData("Twin.presence = \"hidden\"")]
    [InlineData("while (1) do B.rawValue = 1 endwhile")]
    public void AScriptThatFails_IsUndoneAlone_AndTheEntryIsKept(string source)
    {
        using var document = Form(
            Text("A", 1, On("change", source) + On("exit", "D.rawValue = \"ran\""))
            + Text("B", 2) + Text("C", 3) + Text("D", 4) + Text("Loose", 5, "<bind match=\"none\"/>")
            + Text("Twin", 6) + Text("Twin", 7), "<B>before</B>");

        Set(document, "A", "typed");

        Stored(document, "A").Should().Be("typed");
        Stored(document, "B").Should().Be("before");
        Stored(document, "D").Should().Be("ran", "a failed script does not stop the next");
        Problems(document).Should().ContainSingle();

        Set(document, "A", "again");
        Problems(document).Should().BeEmpty("the same failure is said once");
    }

    // ------------------------------------------------------------ show and hide

    [Fact]
    public void AHiddenPart_StaysHidden_AfterMoreFills_AndAfterSavingAndReopening()
    {
        var bytes = Pdf(Text("A", 1, On("exit", "if ($.rawValue eq \"no\") then More.presence = \"hidden\" else More.presence = \"visible\" endif"))
            + Text("More", 2) + Text("B", 3));
        using var document = Open(bytes);
        Set(document, "A", "no");
        Presence(document, "More").Should().Be("hidden");
        Set(document, "B", "x");
        Presence(document, "More").Should().Be("hidden", "every layout starts from the template");

        using var reopened = Open(document.SaveToBytes(), XfaLayoutStatus.AlreadyLaidOut);
        Presence(reopened, "More").Should().Be("hidden");
        Set(reopened, "B", "y");
        Presence(reopened, "More").Should().Be("hidden");
        Set(reopened, "A", "yes");
        Presence(reopened, "More").Should().Be("visible");
    }

    [Fact]
    public void Redaction_RemovesTheRecordOfWhatScriptsHid()
    {
        using var document = Form(Text("A", 1, On("exit", "More.presence = \"hidden\"")) + Text("More", 2));
        Set(document, "A", "no");
        XfaWidgetWriter.ReadPresence(document, document.Pages[0]).Should().NotBeEmpty();
        XfaFormRedaction.Remove(document);
        XfaWidgetWriter.ReadPresence(document, document.Pages[0]).Should().BeEmpty();
    }

    [Fact]
    public void RemovingARow_MovesWhatScriptsHid_WithTheRowsAfterIt()
    {
        var row = "<subform name=\"Row\" layout=\"position\" w=\"6in\" h=\"0.8in\"><occur min=\"0\" max=\"-1\"/>"
            + Text("A", 0, On("exit", "B.presence = \"hidden\"")) + "<field name=\"B\" x=\"4.1in\" y=\"0in\" w=\"1.5in\" h=\"0.3in\"><ui><textEdit/></ui></field></subform>";
        using var document = Open(XfaTestForms.BuildPdf(XfaTestForms.Template(row),
            XfaTestForms.Data("<Row><A>0</A></Row><Row><A>1</A></Row><Row><A>2</A></Row>")));
        document.GetAcroForm()!.FindField("form1[0].Row[2].A[0]")!.SetValue("last");
        document.XfaFillSession!.Presence.Keys.Should().Equal("form1[0].Row[2].B[0]");

        XfaDynamicFill.RemoveInstance(document, "form1[0].Row[0]");
        document.XfaFillSession!.Presence.Keys.Should().Equal("form1[0].Row[1].B[0]");

        XfaDynamicFill.RemoveInstance(document, "form1[0].Row[1]");
        document.XfaFillSession!.Presence.Should().BeEmpty();
    }

    // ------------------------------------------------------------ undo

    [Fact]
    public void LastChange_TakesBackTheEntryAndWhatTheScriptsChanged_AndPutsBothForwardAgain()
    {
        using var document = Form(
            Check("Yes", 1, On("click", "No.rawValue = 0\nMore.presence = \"hidden\"")) + Check("No", 2) + Text("More", 3), "<No>1</No>");
        Set(document, "Yes", "1");
        var change = document.XfaFillSession!.LastChange!;

        XfaDynamicFill.RestoreData(document, change.Before);
        (Stored(document, "Yes"), Stored(document, "No"), Presence(document, "More")).Should().Be(("", "1", "visible"));

        XfaDynamicFill.RestoreData(document, change.After);
        Stored(document, "Yes").Should().Be("1");
        Stored(document, "No").Should().NotBe("1");
        Presence(document, "More").Should().Be("hidden");
    }

    // ------------------------------------------------------------ validate

    [Fact]
    public void AFormulaCheck_WarnsWithTheFormsMessage_KeepsTheValue_AndItsWritesAreUndone()
    {
        using var document = Form(
            Text("A", 1, "<validate scriptTest=\"error\"><message><text name=\"scriptTest\">Too much.</text></message>"
                + Script("B.rawValue = \"written\"\n$.rawValue <= 10") + "</validate>") + Text("B", 2));

        Set(document, "A", "11");
        XfaDynamicFill.ValidationWarnings(document, Path("A"), "11").Should().Equal("Too much.");
        Stored(document, "A").Should().Be("11");
        (Stored(document, "B"), Value(document, "B")).Should().Be(("", ""));

        Set(document, "A", "9");
        XfaDynamicFill.ValidationWarnings(document, Path("A"), "9").Should().BeEmpty();
        Set(document, "A", null);
        XfaDynamicFill.ValidationWarnings(document, Path("A"), null).Should().BeEmpty("the null test speaks for an empty field");
    }

    [Fact]
    public void AFormulaCheckTurnedOff_DoesNotRun()
    {
        using var document = Form(Text("A", 1, $"<validate scriptTest=\"disabled\">{Script("0")}</validate>"));
        Set(document, "A", "x");
        XfaDynamicFill.ValidationWarnings(document, Path("A"), "x").Should().BeEmpty();
    }
}
