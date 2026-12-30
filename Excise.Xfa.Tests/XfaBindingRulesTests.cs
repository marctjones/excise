using System.Xml.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Xfa;
using Excise.TestSupport;

namespace Excise.Core.Tests.Xfa;

/// <summary>
/// #2035: the data-binding rules the S0 review found missing. Each expectation is written from the XFA
/// 3.3 specification page cited (printed page numbers), not from what the code produced. The fills go
/// through <see cref="PdfField.SetValue(string?)"/> and the datasets are read back as XML.
/// </summary>
public class XfaBindingRulesTests
{
    private static string Text(string name, string y, string extra = "", string ui = "<textEdit/>") =>
        $"<field name=\"{name}\" x=\"1in\" y=\"{y}\" w=\"3in\" h=\"0.3in\"><ui>{ui}</ui>{extra}</field>";

    private static string Form(string body) => XfaTestForms.Template(
        "<subform name=\"S\" x=\"0in\" y=\"0in\" w=\"8in\" h=\"10in\" layout=\"position\">" + body + "</subform>",
        layout: "position");

    private static (PdfDocument Document, XfaLayoutResult Result) LaidOut(string template, string data)
    {
        var document = PdfDocument.Open(XfaTestForms.BuildPdf(template, XfaTestForms.Data(data)));
        var result = document.ApplyXfaLayout(cancellationToken: TestContext.Current.CancellationToken);
        result.Status.Should().Be(XfaLayoutStatus.LaidOut, result.FailureReason);
        return (document, result);
    }

    private static XfaFieldInfo Info(XfaLayoutResult result, string somPath)
        => result.Fields.Single(f => f.SomPath == somPath);

    private static XElement DataRoot(PdfDocument document)
    {
        XfaPackets.TryRead(document, out var packets, out var reason).Should().BeTrue(reason);
        return packets!.DataRoot!;
    }

    private static PdfField Field(PdfDocument document, string fullName)
        => document.GetAcroForm()!.FindField(fullName) ?? throw new InvalidOperationException(fullName + " not generated");

    // ------------------------------------------------------------ item 3: global binding order (p176, p246, p348)

    [Fact]
    public void GlobalField_BindsTheNodeInItsRecordFirst_NotAnEarlierSameNamedNodeElsewhere()
    {
        // p176: "If the normal matching rules fail to provide a match for it" only then is global data
        // sought. The normal rules find S's own Code; the earlier Other/Code must not win.
        var (document, result) = LaidOut(
            Form(Text("Code", "1in", "<bind match=\"global\"/>")),
            "<Other><Code>EARLY</Code></Other><S><Code>LOCAL</Code></S>");
        using var _ = document;

        Info(result, "form1[0].S[0].Code[0]").Value.Should().Be("LOCAL");

        Field(document, "form1[0].S[0].Code[0]").SetValue("CHANGED");

        var data = DataRoot(document);
        data.Element("S")!.Element("Code")!.Value.Should().Be("CHANGED", "the fill writes the node the merge bound");
        data.Element("Other")!.Element("Code")!.Value.Should().Be("EARLY", "the other same-named node is not touched");
        Field(document, "form1[0].S[0].Code[0]").Value.Should().Be("CHANGED");
    }

    [Fact]
    public void GlobalFields_WithNoMatchInTheirRecord_FallBackToTheGlobalValue_AndShareIt()
    {
        // p246: a global data value binds many fields. The root's Code matches normally; the two in S
        // find nothing in S and fall back to it. Setting any one sets all of them (p85, p200).
        var (document, result) = LaidOut(
            XfaTestForms.Template(
                Text("Code", "0.5in", "<bind match=\"global\"/>")
                + "<subform name=\"S\" x=\"0in\" y=\"1in\" w=\"8in\" h=\"3in\" layout=\"position\">"
                + Text("Code", "0in", "<bind match=\"global\"/>") + Text("Code", "1in", "<bind match=\"global\"/>")
                + "</subform>",
                layout: "position"),
            "<Code>G</Code><S/>");
        using var _ = document;

        result.Fields.Where(f => f.Name == "Code").Select(f => f.Value).Should().Equal("G", "G", "G");

        Field(document, "form1[0].S[0].Code[1]").SetValue("SHARED");

        DataRoot(document).Descendants("Code").Should().ContainSingle().Which.Value.Should().Be("SHARED");
        Field(document, "form1[0].Code[0]").Value.Should().Be("SHARED");
        Field(document, "form1[0].S[0].Code[0]").Value.Should().Be("SHARED");
    }

    // ------------------------------------------------------------ item 2: bindItems on check buttons, items ref (p212, p759-760)

    [Fact]
    public void BindItems_OnACheckButton_SuppliesItsOnAndOffValues()
    {
        // p212: check boxes and radio buttons are suitable UIs for bindItems. p759: the first value is
        // the on value, the second the off value. The template's own items (1/0) are replaced.
        var (document, result) = LaidOut(
            Form(Text("Agree", "1in",
                "<items><text>1</text><text>0</text></items><bindItems ref=\"$data.form1.Opts.o[*]\" valueRef=\"v\"/>",
                "<checkButton/>")),
            "<Opts><o v=\"YES\"/><o v=\"NO\"/></Opts><S><Agree>YES</Agree></S>");
        using var _ = document;

        var agree = Info(result, "form1[0].S[0].Agree[0]");
        (agree.OnValue, agree.OffValue).Should().Be(("YES", "NO"));
        XfaValues.IsOn(agree.Node).Should().BeTrue("the data holds the bound on value");

        Field(document, "form1[0].S[0].Agree[0]").SetValue("Off");
        DataRoot(document).Element("S")!.Element("Agree")!.Value.Should().Be("NO");
    }

    [Fact]
    public void BindItems_OnARadioMember_SelectsByTheBoundOnValue()
    {
        var group =
            "<exclGroup name=\"Sex\" x=\"1in\" y=\"1in\" w=\"3in\" h=\"0.3in\" layout=\"lr-tb\">"
            + "<field name=\"M\" w=\"1in\" h=\"0.3in\"><ui><checkButton shape=\"round\"/></ui><items><text>M</text></items>"
            + "<bindItems ref=\"$data.form1.Codes.male\" valueRef=\"$\"/></field>"
            + "<field name=\"F\" w=\"1in\" h=\"0.3in\"><ui><checkButton shape=\"round\"/></ui><items><text>F</text></items>"
            + "<bindItems ref=\"$data.form1.Codes.female\" valueRef=\"$\"/></field>"
            + "</exclGroup>";
        var (document, result) = LaidOut(Form(group),
            "<Codes><male>1</male><female>2</female></Codes><S><Sex>2</Sex></S>");
        using var _ = document;

        Info(result, "form1[0].S[0].Sex[0]").Value.Should().Be("2", "p196: the group's value selects the member whose on value it is");
        Info(result, "form1[0].S[0].Sex[0].F[0]").OnValue.Should().Be("2");
    }

    [Fact]
    public void ItemsRef_IncorporatesEveryChildOfTheReferencedNode_AfterTheOwnItems()
    {
        // p760: "All of the child nodes of the referenced node are incorporated into the list of items,
        // regardless of the name of the child node."
        var (document, result) = LaidOut(
            Form(Text("Pick", "1in", "<items ref=\"$data.form1.Lov\"><text>First</text></items>", "<choiceList/>")),
            "<Lov><a>One</a><b>Two</b></Lov><S/>");
        using var _ = document;

        Info(result, "form1[0].S[0].Pick[0]").Items.Select(i => i.Save).Should().Equal("First", "One", "Two");

        Field(document, "form1[0].S[0].Pick[0]").SetValue("Two");
        DataRoot(document).Element("S")!.Element("Pick")!.Value.Should().Be("Two");
    }

    /// <summary>xfa fuzz target: filling a field whose name is no XML name threw a raw XmlException.</summary>
    [Theory]
    [InlineData("a;b", "S")]
    [InlineData("Code", "S'x")]
    public void FieldWhoseNameXmlCannotHold_IsRefusedWithAReason(string field, string subform)
    {
        var (document, _) = LaidOut(Form(Text(field, "1in")).Replace("name=\"S\"", $"name=\"{subform}\""), "");
        using var _2 = document;

        XfaStaticDataSync.WriteDynamic(document, $"form1[0].{subform}[0].{field}[0]", XfaNodeKind.Field, "X", _ => { })
            .Should().Contain("XML data cannot hold");
    }

    // ------------------------------------------------------------ item 4: short-format members (p196)

    private static readonly string ShortGroup = Form(
        "<exclGroup name=\"Sex\" x=\"1in\" y=\"1in\" w=\"3in\" h=\"0.3in\" layout=\"lr-tb\">"
        + "<field name=\"M\" w=\"1in\" h=\"0.3in\"><ui><checkButton shape=\"round\"/></ui><items><text>M</text></items></field>"
        + "<field name=\"F\" w=\"1in\" h=\"0.3in\"><ui><checkButton shape=\"round\"/></ui><items><text>F</text></items></field>"
        + "</exclGroup>");

    [Fact]
    public void ShortFormatMember_HasNoCreatablePath_AndIsWrittenThroughItsGroup()
    {
        var (document, result) = LaidOut(ShortGroup, "<S><Sex>M</Sex></S>");
        using var _ = document;
        Info(result, "form1[0].S[0].Sex[0]").GroupFormat.Should().Be(XfaExclGroupFormat.Short);
        Info(result, "form1[0].S[0].Sex[0].F[0]").CreatablePath.Should().BeNull(
            "a short-format member has no data node of its own; creating one would make the group long-format");

        var notes = new List<string>();
        XfaStaticDataSync.WriteDynamic(document, "form1[0].S[0].Sex[0].F[0]", XfaNodeKind.Field, "F", notes.Add)
            .Should().BeNull();

        var sex = DataRoot(document).Element("S")!;
        sex.Element("Sex")!.Value.Should().Be("F");
        sex.Elements().Select(e => e.Name.LocalName).Should().Equal(new[] { "Sex" }, "no member node was created");

        // Turning off a member that is not the selected one leaves the selection alone.
        XfaStaticDataSync.WriteDynamic(document, "form1[0].S[0].Sex[0].M[0]", XfaNodeKind.Field, null, notes.Add)
            .Should().BeNull();
        DataRoot(document).Element("S")!.Element("Sex")!.Value.Should().Be("F");

        XfaStaticDataSync.WriteDynamic(document, "form1[0].S[0].Sex[0].F[0]", XfaNodeKind.Field, null, notes.Add)
            .Should().BeNull();
        DataRoot(document).Element("S")!.Element("Sex")!.Value.Should().BeEmpty();
        notes.Should().BeEmpty();
    }

    [Fact]
    public void UnboundNamedGroup_MemberSelection_CreatesTheGroupNode_NotAMemberNode()
    {
        var (document, _) = LaidOut(ShortGroup, "<S/>");
        using var _d = document;

        XfaStaticDataSync.WriteDynamic(document, "form1[0].S[0].Sex[0].M[0]", XfaNodeKind.Field, "M", _ => { })
            .Should().BeNull();

        DataRoot(document).Element("S")!.Elements().Select(e => (e.Name.LocalName, e.Value))
            .Should().Equal(new[] { ("Sex", "M") });
    }
}
