using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Forms;
using Excise.TestSupport;

namespace Excise.Xfa.Tests;

/// <summary>
/// #2754: the JavaScript of a dynamic XFA form, run by Excise's own limited engine: as the form opens and after
/// an entry; what it can reach, what it says to the person, and what is undone and reported.
/// </summary>
public class XfaJavaScriptTests
{
    internal static string Js(string source) => $"<script contentType=\"application/x-javascript\">{System.Security.SecurityElement.Escape(source)}</script>";

    internal static string On(string activity, string source, string attrs = "") => $"<event activity=\"{activity}\"{attrs}>{Js(source)}</event>";

    internal static string Calculate(string source) => $"<calculate>{Js(source)}</calculate>";

    internal static string TextField(string name, int row, string inner = "") => Field(name, row, "<ui><textEdit/></ui>", inner);

    private static string Number(string name, int row, string inner = "") =>
        Field(name, row, "<ui><numericEdit/></ui><value><decimal/></value>", inner);

    private static string Check(string name, int row, string inner = "") =>
        Field(name, row, "<ui><checkButton/></ui><items><integer>1</integer><integer>0</integer></items>", inner);

    internal static string Field(string name, int row, string ui, string inner) =>
        $"<field name=\"{name}\" x=\"1in\" y=\"{row * 0.4:0.0}in\" w=\"3in\" h=\"0.3in\">{ui}{inner}</field>";

    internal static byte[] Pdf(string fields, string data = "") =>
        XfaTestForms.BuildPdf(XfaTestForms.Template(fields, layout: "position"), XfaTestForms.Data(data));

    internal static PdfDocument Open(byte[] bytes, out XfaLayoutResult result)
    {
        var document = PdfDocument.Open(bytes);
        result = document.ApplyXfaLayout(new XfaLayoutOptions(), TestContext.Current.CancellationToken);
        result.ShowsForm.Should().BeTrue(result.FailureReason);
        return document;
    }

    internal static PdfDocument Form(string fields, string data = "") => Open(Pdf(fields, data), out _);

    internal static string Path(string name) => $"form1[0].{name}[0]";

    internal static void Set(PdfDocument document, string name, string? value) => document.GetAcroForm()!.FindField(Path(name))!.SetValue(value);

    internal static string Value(PdfDocument document, string name) => document.XfaFillSession!.Find(Path(name))!.Value ?? "";

    internal static string Stored(PdfDocument document, string name)
    {
        XfaPackets.TryRead(document, out var packets, out var reason).Should().BeTrue(reason);
        return packets!.DataRoot!.Descendants().SingleOrDefault(e => e.Name.LocalName == name)?.Value ?? "";
    }

    private static XfaFieldInfo Info(PdfDocument document, string name) => document.XfaFillSession!.Find(Path(name))!;

    // ------------------------------------------------------------ opening

    [Fact]
    public void Opening_RunsInitializeCalculateAndReady_AndTellsTheFormsMessage()
    {
        using var document = Open(Pdf(
            TextField("A", 1, On("initialize", "this.rawValue = 'start'; xfa.host.messageBox('Welcome');"))
            + Number("N", 2) + Number("M", 3)
            + Number("Sum", 4, Calculate("N.rawValue + M.rawValue"))
            + TextField("Hidden", 5, On("ready", "this.presence = 'hidden';", " ref=\"$form\"")),
            "<N>2</N><M>40</M>"), out var result);

        Value(document, "A").Should().Be("start");
        Value(document, "Sum").Should().Be("42", "a field for numbers gives a number, so + adds");
        Info(document, "Hidden").Presence.Should().Be("hidden");
        result.ScriptMessages.Should().Equal("Welcome");
        result.ScriptFailures.Should().BeEmpty();
    }

    [Fact]
    public void AnAnswer_StaysOverWhatAnOpeningScriptSets()
    {
        using var document = Form(TextField("A", 1, On("initialize", "this.rawValue = 'start'")) + TextField("B", 2));
        Set(document, "A", "mine");
        Set(document, "B", "x");
        Value(document, "A").Should().Be("mine");

        using var reopened = Open(document.SaveToBytes(), out _);
        Value(reopened, "A").Should().Be("mine", "the opening script runs again on reopening");
    }

    // ------------------------------------------------------------ after an entry

    [Fact]
    public void AnEntry_ShowsLocksRequiresAndFills_AndOneUndoTakesItBack()
    {
        using var document = Form(
            Check("Married", 1, On("change", """
                if (xfa.event.newText == "1") { Spouse.presence = "visible"; Spouse.mandatory = "error"; Notes.access = "readOnly"; City.rawValue = "Toronto"; }
                """))
            + TextField("Spouse", 2).Replace("<field ", "<field presence=\"hidden\" ") + TextField("Notes", 3) + TextField("City", 4));
        Set(document, "Married", "1");

        Info(document, "Spouse").Presence.Should().Be("visible");
        Info(document, "Notes").Access.Should().Be(XfaAccess.ReadOnly);
        Stored(document, "City").Should().Be("Toronto");
        XfaDynamicFill.ValidationWarnings(document, Path("Spouse"), "").Should().NotBeEmpty();

        using (var reopened = Open(document.SaveToBytes(), out _))
        {
            Info(reopened, "Spouse").Presence.Should().Be("visible");
            Info(reopened, "Notes").Access.Should().Be(XfaAccess.ReadOnly);
        }

        XfaDynamicFill.RestoreData(document, document.XfaFillSession!.LastChange!.Before);
        Info(document, "Spouse").Presence.Should().Be("hidden");
        Info(document, "Notes").Access.Should().Be(XfaAccess.Open);
        Stored(document, "City").Should().BeEmpty();
    }

    [Fact]
    public void AValidateScript_AnswersAndChangesNothing()
    {
        using var document = Form(
            TextField("A", 1, $"<validate><message><text name=\"scriptTest\">Too short</text></message>{Js("B.rawValue = 'x'; this.rawValue.length > 3")}</validate>")
            + TextField("B", 2));
        Set(document, "A", "ab");
        document.XfaFillSession!.LastCheckProblems.Should().Equal("Too short");
        Stored(document, "B").Should().BeEmpty();
        Set(document, "A", "abcd");
        document.XfaFillSession!.LastCheckProblems.Should().BeEmpty();
    }

    /// <summary>The check of a real form: is the date entered after today? It gives <c>true</c> or <c>false</c> as its last value.</summary>
    [Theory]
    [InlineData("2001-02-03", 0)]
    [InlineData("2999-02-03", 1)]
    public void ADateCheck_KnowsToday(string entered, int problems)
    {
        using var document = Form(TextField("A", 1, $"<validate><message><text name=\"scriptTest\">After today</text></message>{Js("""
            var parts = this.rawValue.split("-"), now = new Date(), month = String(now.getMonth() + 1), day = String(now.getDate());
            if (month.length == 1) { month = "0" + month; }
            if (day.length == 1) { day = "0" + day; }
            if (parts[0] + parts[1] + parts[2] > now.getFullYear() + "" + month + "" + day) { false; } else { true; }
            """)}</validate>"));
        Set(document, "A", entered);
        document.XfaFillSession!.TakeNewScriptProblems().Should().BeEmpty();
        document.XfaFillSession!.LastCheckProblems.Should().HaveCount(problems);
    }

    [Fact]
    public void ADateItself_IsNoValueForAField()
    {
        using var document = Form(TextField("A", 1, On("exit", "B.rawValue = new Date(0);")) + TextField("B", 2));
        Set(document, "A", "x");
        document.XfaFillSession!.TakeNewScriptProblems().Should().ContainSingle().Which.Should().Contain("date");
        Stored(document, "B").Should().BeEmpty();
    }

    [Fact]
    public void AMessage_IsToldOnce_AndAQuestionEndsTheScript()
    {
        using var document = Form(
            TextField("A", 1, On("exit", "app.alert('Check the date'); B.rawValue = 1;"))
            + TextField("B", 2)
            + TextField("C", 3, On("exit", "D.rawValue = 1; if (xfa.host.messageBox('Sure?', 'Title', 2, 2) == 4) D.rawValue = 2;"))
            + TextField("D", 4));
        Set(document, "A", "x");
        document.XfaFillSession!.TakeNewMessages().Should().Equal("Check the date");
        document.XfaFillSession!.TakeNewMessages().Should().BeEmpty();

        Set(document, "C", "x");
        Stored(document, "D").Should().BeEmpty();
        document.XfaFillSession!.TakeNewScriptProblems().Should().ContainSingle().Which.Should().Contain("asks a question");
    }

    [Fact]
    public void AHeaderOrFooter_KnowsItsPageAndTheFormsNameAndVariables()
    {
        // As the footers of the Canadian IMM forms do.
        const string pageSet = "<variables><text name=\"Version\">05-2020</text></variables><pageSet><pageArea name=\"P\">"
            + "<contentArea x=\"0.5in\" y=\"0.5in\" w=\"7.5in\" h=\"9in\"/><medium short=\"8.5in\" long=\"11in\"/>"
            + "<field name=\"Footer\" x=\"1in\" y=\"10in\" w=\"5in\" h=\"0.3in\" access=\"readOnly\"><ui><textEdit/></ui>";
        var script = On("ready", "this.rawValue = xfa.form.nodes.item(0).name + ' (' + Version.value + ') ' + xfa.layout.page(this);", " ref=\"$layout\"");
        const string body = "<subform w=\"7in\" h=\"6in\"/><subform w=\"7in\" h=\"6in\"/>";
        using var document = Open(XfaTestForms.BuildPdf(XfaTestForms.Template(body, pageSet: pageSet + script + "</field></pageArea></pageSet>"),
            XfaTestForms.Data("")), out var result);

        result.ScriptFailures.Should().BeEmpty();
        document.PageCount.Should().Be(2);
        result.Fields.Where(f => f.Name == "Footer").Select(f => f.Value).Should().Equal("form1 (05-2020) 1", "form1 (05-2020) 2");
    }

    /// <summary>
    /// The Canadian visa forms IMM 5257 and IMM 1295 ask a header's object for a value another script keeps on it.
    /// That ended the whole layout, so the forms opened on their placeholder page.
    /// </summary>
    [Fact]
    public void AHeaderOrFooter_CanAskForAValueNoScriptHasSetYet_AndForItsOwnPlace()
    {
        const string pageSet = "<pageSet><pageArea name=\"P\">"
            + "<contentArea x=\"0.5in\" y=\"0.5in\" w=\"7.5in\" h=\"9in\"/><medium short=\"8.5in\" long=\"11in\"/>"
            + "<field name=\"Footer\" x=\"1in\" y=\"10in\" w=\"5in\" h=\"0.3in\" access=\"readOnly\"><ui><textEdit/></ui>";
        var script = On("ready", "this.rawValue = typeof this.wasShown + ' ' + this.somExpression; this.wasShown = true;", " ref=\"$layout\"");
        using var document = Open(XfaTestForms.BuildPdf(XfaTestForms.Template("<subform w=\"7in\" h=\"6in\"/>",
            pageSet: pageSet + script + "</field></pageArea></pageSet>"), XfaTestForms.Data("")), out var result);

        result.ScriptFailures.Should().BeEmpty();
        result.Fields.Single(f => f.Name == "Footer").Value.Should().StartWith("undefined ").And.EndWith("Footer[0]");
    }

    [Fact]
    public void ASubformSet_IsReachedByItsName_AndLookedThrough()
    {
        using var document = Form("<subformSet name=\"Pages\"><subform name=\"Page1\">" + TextField("A", 1, On("exit",
            "Pages.Page1.B.rawValue = 'x'; form1.Pages.Page1.C.rawValue = Page1.B.rawValue + 'y';")) + TextField("B", 2) + TextField("C", 3) + "</subform></subformSet>");
        document.GetAcroForm()!.FindField("form1[0].Page1[0].A[0]")!.SetValue("go");
        document.XfaFillSession!.TakeNewScriptProblems().Should().BeEmpty();
        (Stored(document, "B"), Stored(document, "C")).Should().Be(("x", "xy"));
    }

    // ------------------------------------------------------------ what a script cannot do

    [Theory]
    [InlineData("xfa.host.gotoURL('http://example.com')")]
    [InlineData("xfa.host.print(1, '0', '0', 0, 1, 0, 0, 0)")]
    [InlineData("xfa.host.exportData()")]
    [InlineData("xfa.host.importData('file')")]
    [InlineData("app.launchURL('http://example.com')")]
    [InlineData("event.target.submitForm('http://example.com')")]
    [InlineData("xfa.connectionSet.x.execute(0)")]
    [InlineData("var c = this.constructor.constructor('return 1')()")]
    [InlineData("eval('1')")]
    [InlineData("SOAP.connect('http://example.com')")]
    [InlineData("B.nodes = 1")]
    [InlineData("var x = B.madeUp")]
    public void AnythingOutsideTheForm_EndsTheScript_WhichIsUndoneAndNamed(string source)
    {
        using var document = Form(TextField("A", 1, On("exit", "B.rawValue = 'written'; " + source)) + TextField("B", 2));
        Set(document, "A", "x");

        Stored(document, "A").Should().Be("x");
        Stored(document, "B").Should().BeEmpty();
        document.XfaFillSession!.TakeNewScriptProblems().Should().ContainSingle().Which.Should().Contain("exit on 'A'");
        document.XfaFillSession!.LastChange.Should().BeNull();
    }
}
