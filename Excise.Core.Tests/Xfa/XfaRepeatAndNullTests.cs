using System.Xml.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Xfa;
using Excise.TestSupport;

namespace Excise.Core.Tests.Xfa;

/// <summary>
/// #2032 (XFA Phase 3 S5): repeating subforms (occur defaults, instances added and removed through the
/// data, p786), multi-select choice lists (a data group of values, p198) and null values (xsi:nil read
/// as null, p139; a cleared value written as its dd:nullType says, p151, p999) through merge, layout,
/// fill and save. What pdf.js and qpdf read of the saved copies is checked in Excise.Rendering.Tests
/// (XfaDynamicFillOracleTests).
/// </summary>
public class XfaRepeatAndNullTests
{
    private const string XsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";

    private static string Row(string occur, string name = "Row", string bind = "") =>
        $"<subform name=\"{name}\" layout=\"tb\" w=\"8in\">{occur}{bind}"
        + "<field name=\"Item\" w=\"3in\" h=\"0.3in\"><ui><textEdit/></ui></field></subform>";

    private static PdfDocument LaidOut(byte[] pdf)
    {
        var document = PdfDocument.Open(pdf);
        var result = document.ApplyXfaLayout(cancellationToken: TestContext.Current.CancellationToken);
        result.Status.Should().BeOneOf(new[] { XfaLayoutStatus.LaidOut, XfaLayoutStatus.AlreadyLaidOut }, result.FailureReason);
        document.XfaFillSession.Should().NotBeNull(document.XfaFillRefusal);
        return document;
    }

    private static PdfDocument LaidOut(string body, string? data) => LaidOut(XfaTestForms.BuildPdf(XfaTestForms.Template(body), data));

    private static int Instances(PdfDocument document, string name = "Row")
        => document.XfaFillSession!.Fields.Count(f => f.SomPath.StartsWith($"form1[0].{name}[", StringComparison.Ordinal) && f.Name == "Item");

    private static XElement DataRoot(PdfDocument document)
    {
        XfaPackets.TryRead(document, out var packets, out var reason).Should().BeTrue(reason);
        return packets!.DataRoot!;
    }

    private static string Datasets(PdfDocument document)
    {
        XfaPackets.TryRead(document, out var packets, out var reason).Should().BeTrue(reason);
        return packets!.Datasets!.ToString(SaveOptions.DisableFormatting);
    }

    private static PdfField Field(PdfDocument document, string fullName)
        => document.GetAcroForm()!.FindField(fullName) ?? throw new InvalidOperationException(fullName + " not found");

    private static string? SessionValue(PdfDocument document, string somPath)
        => document.XfaFillSession!.Fields.Single(f => f.SomPath == somPath).Value;

    // ------------------------------------------------------------ occur defaults (p786)

    [Theory]
    [InlineData("<occur/>", 1)]                          // min 1, max and initial = min
    [InlineData("<occur min=\"2\"/>", 2)]                // max defaults to min (p357)
    [InlineData("<occur min=\"0\" max=\"-1\"/>", 0)]     // initial defaults to min (p340, p344)
    [InlineData("<occur max=\"-1\"/>", 1)]
    [InlineData("<occur initial=\"3\" max=\"-1\"/>", 3)]
    [InlineData("<occur min=\"3\" max=\"1\"/>", 3)]      // a max below min reads as min
    [InlineData("", 1)]
    public void Occur_SpecDefaults_WithoutData(string occur, int expected)
    {
        using var document = LaidOut(XfaTestForms.BuildPdf(XfaTestForms.Template(Row(occur))));
        Instances(document).Should().Be(expected);
    }

    [Fact]
    public void Occur_OmittedMax_IsMin_SoNoInstanceCanBeAdded()
    {
        using var document = LaidOut(Row("<occur min=\"2\"/>"), XfaTestForms.Data(string.Empty));
        Instances(document).Should().Be(2);
        var before = Datasets(document);

        var act = () => XfaDynamicFill.AddInstance(document, "form1.Row");

        act.Should().Throw<InvalidOperationException>().WithMessage("*occur max=2*");
        Datasets(document).Should().Be(before);
    }

    // ------------------------------------------------------------ instance manager

    [Fact]
    public void AddInstance_AppendsADataGroup_AndTheNewRowTakesAValue()
    {
        using var document = LaidOut(Row("<occur min=\"1\" max=\"3\"/>"), XfaTestForms.Data("<Row><Item>first</Item></Row><Tail>t</Tail>"));
        Instances(document).Should().Be(1);

        XfaDynamicFill.AddInstance(document, "xfa.form.form1.Row");

        Instances(document).Should().Be(2);
        var rows = DataRoot(document).Elements().Where(e => e.Name.LocalName == "Row").ToList();
        rows.Should().HaveCount(2);
        ((string?)rows[1].Attribute(XName.Get("dataNode", "http://www.xfa.org/schema/xfa-data/1.0/"))).Should().Be("dataGroup",
            "p149: an empty element is a data value unless it says it is a group; pdf.js binds a subform only to a group");
        rows[1].ElementsAfterSelf().First().Name.LocalName.Should().Be("Tail", "a new instance follows the last one");

        Field(document, "form1[0].Row[1].Item[0]").SetValue("second");
        rows = DataRoot(document).Elements().Where(e => e.Name.LocalName == "Row").ToList();
        rows[1].Value.Should().Be("second");
        SessionValue(document, "form1[0].Row[0].Item[0]").Should().Be("first");

        XfaDynamicFill.AddInstance(document, "form1.Row");
        Instances(document).Should().Be(3);
        var full = Datasets(document);
        var act = () => XfaDynamicFill.AddInstance(document, "form1.Row");
        act.Should().Throw<InvalidOperationException>().WithMessage("*has 3 instance(s), and 4 would be more than its occur max=3 allows*");
        Datasets(document).Should().Be(full, "a refused change leaves the data as it was");
    }

    [Fact]
    public void AddInstance_GivesTheInstancesMadeUpToMinADataGroup_SoTheCountHolds()
    {
        using var document = LaidOut(Row("<occur min=\"2\" max=\"-1\"/>"), XfaTestForms.Data("<Row><Item>a</Item></Row>"));
        Instances(document).Should().Be(2, "p786: the merge makes min instances when there is less data");

        XfaDynamicFill.AddInstance(document, "form1.Row");

        Instances(document).Should().Be(3);
        DataRoot(document).Elements().Count(e => e.Name.LocalName == "Row").Should().Be(3);
        SessionValue(document, "form1[0].Row[0].Item[0]").Should().Be("a");
    }

    [Fact]
    public void RemoveInstance_RemovesTheNamedOne_DownToMin_AndLeavesNoTraceOfIt()
    {
        using var document = LaidOut(Row("<occur min=\"1\" max=\"-1\"/>"),
            XfaTestForms.Data("<Row><Item>a</Item></Row><Row><Item>Bsecret</Item></Row><Row><Item>c</Item></Row>"));
        Instances(document).Should().Be(3);

        XfaDynamicFill.RemoveInstance(document, "form1.Row[1]");

        Instances(document).Should().Be(2);
        SessionValue(document, "form1[0].Row[1].Item[0]").Should().Be("c");
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "Bsecret").Should().BeEmpty();

        XfaDynamicFill.RemoveInstance(document, "form1.Row[0]");
        SessionValue(document, "form1[0].Row[0].Item[0]").Should().Be("c");
        var act = () => XfaDynamicFill.RemoveInstance(document, "form1.Row");
        act.Should().Throw<InvalidOperationException>().WithMessage("*fewer than its occur min=1 allows*");
    }

    [Fact]
    public void RemoveInstances_ReadEveryIndexAgainstTheFormAsOpened()
    {
        using var document = LaidOut(Row("<occur min=\"1\" max=\"-1\"/>"),
            XfaTestForms.Data("<Row><Item>a</Item></Row><Row><Item>b</Item></Row><Row><Item>c</Item></Row><Row><Item>d</Item></Row>"));

        XfaDynamicFill.RemoveInstances(document, new[] { "form1.Row[1]", "form1.Row[2]" });

        DataRoot(document).Elements().Select(e => e.Value).Should().Equal("a", "d");
        var before = Datasets(document);
        ((Action)(() => XfaDynamicFill.RemoveInstances(document, new[] { "form1.Row[0]", "form1.Row[1]" })))
            .Should().Throw<InvalidOperationException>().WithMessage("*0 would be fewer than its occur min=1*");
        ((Action)(() => XfaDynamicFill.RemoveInstances(document, new[] { "form1.Row[1]", "form1.Row[1]" })))
            .Should().Throw<InvalidOperationException>().WithMessage("*already removed*");
        Datasets(document).Should().Be(before, "all are checked before anything changes");
    }

    [Fact]
    public void Instances_OfAFormWithAnXmlSignature_OrOfAReadOnlySubform_AreRefused()
    {
        const string data = "<Row><Item>a</Item></Row><Row><Item>b</Item></Row>";
        using (var signed = LaidOut(Row("<occur min=\"1\" max=\"-1\"/>"),
                   XfaTestForms.Data(data + "<Signature xmlns=\"http://www.w3.org/2000/09/xmldsig#\"><SignedInfo/></Signature>")))
        {
            var before = Datasets(signed);
            ((Action)(() => XfaDynamicFill.AddInstance(signed, "form1.Row"))).Should().Throw<InvalidOperationException>().WithMessage("*XML signature*");
            ((Action)(() => XfaDynamicFill.RemoveInstance(signed, "form1.Row[1]"))).Should().Throw<InvalidOperationException>().WithMessage("*XML signature*");
            Datasets(signed).Should().Be(before);
        }

        var locked = "<subform name=\"Box\" layout=\"tb\" w=\"8in\" access=\"readOnly\">" + Row("<occur min=\"1\" max=\"-1\"/>") + "</subform>";
        using var document = LaidOut(locked, XfaTestForms.Data($"<Box>{data}</Box>"));
        var unchanged = Datasets(document);
        ((Action)(() => XfaDynamicFill.AddInstance(document, "form1.Box.Row"))).Should().Throw<InvalidOperationException>().WithMessage("*access is readOnly*");
        ((Action)(() => XfaDynamicFill.RemoveInstance(document, "form1.Box.Row[1]"))).Should().Throw<InvalidOperationException>().WithMessage("*access is readOnly*");
        Datasets(document).Should().Be(unchanged);
    }

    [Theory]
    [InlineData("<bind match=\"none\"/>", "*binds no data*")]
    [InlineData("<bind match=\"global\"/>", "*match=\"global\"*")]
    [InlineData("<bind match=\"dataRef\" ref=\"$.Row[*]\"/>", "*match=\"dataRef\"*")]
    public void Instances_OfASubformThatDoesNotOwnItsData_AreRefused(string bind, string message)
    {
        using var document = LaidOut(Row("<occur min=\"1\" max=\"-1\"/>", bind: bind), XfaTestForms.Data("<Row><Item>a</Item></Row>"));
        var before = Datasets(document);

        var act = () => XfaDynamicFill.AddInstance(document, "form1.Row");

        act.Should().Throw<InvalidOperationException>().WithMessage(message);
        Datasets(document).Should().Be(before);
    }

    [Fact]
    public void Instances_OfAField_OrOfNothing_AreRefused()
    {
        using var document = LaidOut(Row("<occur max=\"-1\"/>"), XfaTestForms.Data("<Row><Item>a</Item></Row>"));
        ((Action)(() => XfaDynamicFill.AddInstance(document, "form1.Row.Item"))).Should().Throw<InvalidOperationException>().WithMessage("*no subform*");
        ((Action)(() => XfaDynamicFill.RemoveInstance(document, "form1.Nope"))).Should().Throw<InvalidOperationException>().WithMessage("*no subform*");
    }

    [Fact]
    public void AddedInstances_SurviveSaveAndReopen()
    {
        byte[] saved;
        using (var document = LaidOut(Row("<occur min=\"0\" max=\"-1\"/>"), XfaTestForms.Data(string.Empty)))
        {
            Instances(document).Should().Be(0, "p786: min 0 and no data, no instance");
            ((Action)(() => XfaDynamicFill.RemoveInstance(document, "form1.Row"))).Should().Throw<InvalidOperationException>().WithMessage("*no instance*");
            XfaDynamicFill.AddInstance(document, "form1.Row");
            XfaDynamicFill.AddInstance(document, "form1._Row");
            Field(document, "form1[0].Row[1].Item[0]").SetValue("kept");
            saved = document.SaveToBytes();
        }

        using var reopened = LaidOut(saved);
        Instances(reopened).Should().Be(2);
        SessionValue(reopened, "form1[0].Row[1].Item[0]").Should().Be("kept");
    }

    // ------------------------------------------------------------ the app's row controls (#2032)

    [Fact]
    public void RepeatingSections_ListInstances_AndEnableChangesOnlyWithinOccur()
    {
        using var document = LaidOut(Row("<occur min=\"1\" max=\"2\"/>"), XfaTestForms.Data("<Row><Item>a</Item></Row>"));

        var section = XfaDynamicFill.RepeatingSections(document).Should().ContainSingle().Subject;
        section.Name.Should().Be("Row");
        (section.Count, section.Min, section.Max, section.Refusal).Should().Be((1, 1, 2, (string?)null));
        section.Instances.Select(i => i.SomPath).Should().Equal("form1[0].Row[0]");
        section.Instances[0].PageIndex.Should().Be(0);
        section.CanAdd.Should().BeTrue();
        section.CanRemove.Should().BeFalse("one instance is occur min");

        XfaDynamicFill.AddInstance(document, section.Expression);
        section = XfaDynamicFill.RepeatingSections(document).Single();
        section.Instances.Select(i => i.SomPath).Should().Equal("form1[0].Row[0]", "form1[0].Row[1]");
        section.CanAdd.Should().BeFalse("two instances are occur max");
        section.CanRemove.Should().BeTrue();
        ((Action)(() => XfaDynamicFill.AddInstance(document, section.Expression))).Should().Throw<InvalidOperationException>(
            "a disabled control is one the engine refuses");
    }

    [Fact]
    public void RepeatingSections_WithNoInstance_AndOnesTheEngineDoesNotManage_SayWhy()
    {
        var body = Row("<occur min=\"0\" max=\"-1\"/>")
            + Row("<occur min=\"1\" max=\"-1\"/>", name: "Shared", bind: "<bind match=\"global\"/>")
            + "<subform layout=\"tb\" w=\"8in\"><occur min=\"1\" max=\"-1\"/><field name=\"Loose\" w=\"3in\" h=\"0.3in\"><ui><textEdit/></ui></field></subform>"
            + Row("<occur min=\"1\"/>", name: "Fixed");
        using var document = LaidOut(body, XfaTestForms.Data("<Shared><Item>s</Item></Shared>"));

        var sections = XfaDynamicFill.RepeatingSections(document);

        sections.Select(s => s.Name).Should().Equal(new[] { "Row", "Shared", "(unnamed section)" }, "Fixed has max = min and does not repeat");
        var row = sections[0];
        (row.Count, row.CanAdd, row.CanRemove, row.Refusal).Should().Be((0, true, false, (string?)null));
        XfaDynamicFill.AddInstance(document, row.Expression);
        XfaDynamicFill.RepeatingSections(document)[0].Count.Should().Be(1);

        sections[1].Refusal.Should().Contain("match=\"global\"");
        sections[2].Refusal.Should().NotBeNull();
        sections.Skip(1).Should().OnlyContain(s => !s.CanAdd && !s.CanRemove);
    }

    [Fact]
    public void RestoreData_PutsARemovedRowBack_WithItsValueAndPlace()
    {
        using var document = LaidOut(Row("<occur min=\"1\" max=\"-1\"/>"),
            XfaTestForms.Data("<Row><Item>a</Item></Row><Row><Item>Bsecret</Item></Row><Row><Item>c</Item></Row>"));
        var before = XfaDynamicFill.CaptureData(document);

        XfaDynamicFill.RemoveInstance(document, "form1.Row[1]");
        var after = XfaDynamicFill.CaptureData(document);
        SessionValue(document, "form1[0].Row[1].Item[0]").Should().Be("c");

        XfaDynamicFill.RestoreData(document, before);
        Instances(document).Should().Be(3);
        new[] { 0, 1, 2 }.Select(i => SessionValue(document, $"form1[0].Row[{i}].Item[0]")).Should().Equal("a", "Bsecret", "c");
        Field(document, "form1[0].Row[1].Item[0]").Value.Should().Be("Bsecret", "the generated fields are laid out again from the data");

        XfaDynamicFill.RestoreData(document, after);
        new[] { 0, 1 }.Select(i => SessionValue(document, $"form1[0].Row[{i}].Item[0]")).Should().Equal("a", "c");
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "Bsecret").Should().BeEmpty();
    }

    // ------------------------------------------------------------ multi-select (p198)

    private const string Colors =
        "<subform name=\"S\" layout=\"tb\" w=\"8in\"><field name=\"Colors\" w=\"3in\" h=\"1in\">"
        + "<ui><choiceList open=\"multiSelect\"/></ui>"
        + "<items><text>Red</text><text>Green</text><text>Blue</text></items>"
        + "<items save=\"1\"><text>R</text><text>G</text><text>B</text></items></field></subform>";

    [Fact]
    public void MultiSelect_WritesOneValuePerSelection_AndReopensWithThem()
    {
        byte[] saved;
        using (var document = LaidOut(Colors, XfaTestForms.Data("<S><Colors><value>G</value></Colors></S>")))
        {
            SessionValue(document, "form1[0].S[0].Colors[0]").Should().Be("G");
            Field(document, "form1[0].S[0].Colors[0]").SetValue("Red\nBlue");
            var colors = DataRoot(document).Descendants().Single(e => e.Name.LocalName == "Colors");
            colors.Elements().Select(e => (e.Name.LocalName, e.Value)).Should().Equal(("value", "R"), ("value", "B"));
            saved = document.SaveToBytes();
        }

        using var reopened = LaidOut(saved);
        SessionValue(reopened, "form1[0].S[0].Colors[0]").Should().Be("R\nB");
        Field(reopened, "form1[0].S[0].Colors[0]").SetValue(null);
        DataRoot(reopened).Descendants().Single(e => e.Name.LocalName == "Colors").Nodes().Should().BeEmpty();
    }

    // ------------------------------------------------------------ null values (p139-151, p999)

    private const string NameForm =
        "<subform name=\"S\" layout=\"tb\" w=\"8in\"><field name=\"Name\" w=\"3in\" h=\"0.3in\"><ui><textEdit/></ui></field>"
        + "<field name=\"City\" w=\"3in\" h=\"0.3in\"><ui><textEdit/></ui></field></subform>";

    [Fact]
    public void XsiNil_IsNull_WhateverTheElementHolds()
    {
        using var document = LaidOut(NameForm,
            XfaTestForms.Data($"<S xmlns:xsi=\"{XsiNamespace}\"><Name xsi:nil=\"true\">ghost</Name><City xsi:nil=\"false\">Paris</City></S>"));

        SessionValue(document, "form1[0].S[0].Name[0]").Should().BeEmpty("p139: the element may be non-empty when xsi:nil is true");
        SessionValue(document, "form1[0].S[0].City[0]").Should().Be("Paris");
    }

    /// <summary>A form whose datasets carry a default data description (named after the root subform, p987).</summary>
    private static byte[] Described(string? nameNullType, string? groupNullType, string nameData)
    {
        string Attr(string? v) => v == null ? string.Empty : $" dd:nullType=\"{v}\"";
        var xdp = "<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\">"
                  + XfaTestForms.Template(NameForm)
                  + "<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\">"
                  + $"<xfa:data><form1><S>{nameData}<City>Lyon</City></S></form1></xfa:data>"
                  + "<dd:dataDescription xmlns:dd=\"http://ns.adobe.com/data-description/\" dd:name=\"form1\">"
                  + $"<form1><S{Attr(groupNullType)}><dd:group><Name{Attr(nameNullType)}/></dd:group><City/></S></form1>"
                  + "</dd:dataDescription></xfa:datasets></xdp:xdp>";
        return XfaTestForms.BuildPdfFromXdp(xdp);
    }

    private static XElement? DataNamed(PdfDocument document, string name)
        => DataRoot(document).Descendants().SingleOrDefault(e => e.Name.LocalName == name);

    [Fact]
    public void Clearing_WithNullTypeXsi_WritesAnEmptyNilElement()
    {
        using var document = LaidOut(Described("xsi", null, "<Name>Secretname</Name>"));
        Field(document, "form1[0].S[0].Name[0]").SetValue(null);

        var name = DataNamed(document, "Name")!;
        name.Nodes().Should().BeEmpty();
        ((string?)name.Attribute(XName.Get("nil", XsiNamespace))).Should().Be("true", "p151: nullType xsi unloads a null as xsi:nil=\"true\"");
        SessionValue(document, "form1[0].S[0].Name[0]").Should().BeEmpty();

        Field(document, "form1[0].S[0].Name[0]").SetValue("Back");
        DataNamed(document, "Name")!.Attributes().Should().NotContain(a => a.Name.LocalName == "nil", "p141: a value is no longer null");
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "Secretname").Should().BeEmpty();
    }

    [Fact]
    public void Clearing_WithNullTypeExclude_InheritedFromTheGroup_RemovesTheElement()
    {
        using var document = LaidOut(Described(null, "exclude", "<Name>Ada</Name>"));
        Field(document, "form1[0].S[0].Name[0]").SetValue(null);

        DataNamed(document, "Name").Should().BeNull("p151: nullType exclude unloads a null as no element; dd:nullType is inherited");
        DataNamed(document, "City")!.Value.Should().Be("Lyon");
        SessionValue(document, "form1[0].S[0].Name[0]").Should().BeNullOrEmpty();

        Field(document, "form1[0].S[0].Name[0]").SetValue("Again");
        DataNamed(document, "Name")!.Value.Should().Be("Again", "the merge creates the node afresh");
    }

    [Fact]
    public void Filling_OneOfSeveralSameNamedObjects_KeepsTheValueOnIt()
    {
        // Same-named objects of one scope take their data nodes in document order (p191). Writing a
        // node for the filled one alone gave its answer to the first (the HSBC form's four radio
        // groups named alike), and filling the first then overwrote it.
        const string Field3 = "<field name=\"Q\" w=\"50mm\" h=\"8mm\"><ui><textEdit/></ui>{0}</field>";
        var body = string.Format(Field3, "") + string.Format(Field3, "<value><text>preset</text></value>") + string.Format(Field3, "")
                   + "<subform name=\"G\" layout=\"tb\"><field name=\"T\" w=\"50mm\" h=\"8mm\"><ui><textEdit/></ui></field></subform>"
                   + "<subform name=\"G\" layout=\"tb\"><field name=\"T\" w=\"50mm\" h=\"8mm\"><ui><textEdit/></ui></field></subform>";
        using var document = LaidOut(body, null);

        Field(document, "form1[0].Q[2]").SetValue("third");
        SessionValue(document, "form1[0].Q[0]").Should().BeNullOrEmpty();
        SessionValue(document, "form1[0].Q[1]").Should().Be("preset", "the value the template gives it is still shown");
        SessionValue(document, "form1[0].Q[2]").Should().Be("third");

        Field(document, "form1[0].Q[0]").SetValue("first");
        Field(document, "form1[0].G[1].T[0]").SetValue("second group");
        DataRoot(document).Elements().Where(e => e.Name.LocalName == "Q").Select(e => e.Value)
            .Should().Equal("first", "preset", "third");
        SessionValue(document, "form1[0].G[0].T[0]").Should().BeNullOrEmpty();
        SessionValue(document, "form1[0].G[1].T[0]").Should().Be("second group");
    }

    [Theory]
    [InlineData(null, null)]          // a description that sets no nullType: the default, empty
    [InlineData("empty", "xsi")]      // the nearest setting wins over the inherited one
    public void Clearing_WithNullTypeEmpty_WritesAnEmptyElementWithNoMarker(string? nameNullType, string? groupNullType)
    {
        using var document = LaidOut(Described(nameNullType, groupNullType, $"<Name xmlns:xsi=\"{XsiNamespace}\" xsi:nil=\"false\">Ada</Name>"));
        Field(document, "form1[0].S[0].Name[0]").SetValue(null);

        var name = DataNamed(document, "Name")!;
        name.Nodes().Should().BeEmpty();
        name.Attributes().Should().NotContain(a => a.Name.LocalName == "nil");
    }
}
