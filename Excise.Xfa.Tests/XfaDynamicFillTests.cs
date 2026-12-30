using AwesomeAssertions;
using Excise.Annotations;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;
using Excise.Redaction;
using Excise.TestSupport;

namespace Excise.Xfa.Tests;

/// <summary>
/// #2029 (XFA Phase 3 S2): <see cref="PdfFieldFilling.SetValue"/> on a field excise generated for a
/// dynamic XFA form writes the datasets and lays the form out again in place. Page numbers are the XFA
/// 3.3 specification's. These read the datasets and the regenerated fields; what other readers see
/// (pdf.js's XFA layer, mutool, qpdf, pixel ink) is checked in Excise.Rendering.Tests
/// (XfaDynamicFillOracleTests).
/// </summary>
public class XfaDynamicFillTests
{
    private const string Secret = "Alphasecret";

    private static string Text(string name, string y, string extra = "", string ui = "<textEdit/>", string attrs = "") =>
        $"<field name=\"{name}\" x=\"1in\" y=\"{y}\" w=\"3in\" h=\"0.3in\"{attrs}><ui>{ui}</ui>{extra}</field>";

    internal static readonly string FillTemplate = XfaTestForms.Template(
        "<subform name=\"S\" x=\"0in\" y=\"0in\" w=\"8in\" h=\"10in\" layout=\"position\">"
        + Text("Name", "0.5in")
        + Text("City", "1in")
        + Text("Country", "1.5in", "<items><text>Canada</text><text>France</text></items><items save=\"1\"><text>CA</text><text>FR</text></items>", "<choiceList/>")
        + Text("Agree", "2in", "<items><text>Y</text><text>N</text></items>", "<checkButton/>")
        + "<exclGroup name=\"Sex\" x=\"1in\" y=\"2.5in\" w=\"3in\" h=\"0.3in\" layout=\"lr-tb\">"
        + "<field name=\"M\" w=\"1in\" h=\"0.3in\"><ui><checkButton shape=\"round\"/></ui><items><text>M</text></items></field>"
        + "<field name=\"F\" w=\"1in\" h=\"0.3in\"><ui><checkButton shape=\"round\"/></ui><items><text>F</text></items></field>"
        + "</exclGroup>"
        + Text("Qty", "3in", "", "<numericEdit/>")
        + Text("Total", "3.5in", "<calculate><script contentType=\"application/x-formcalc\">Qty * 2</script></calculate>", "<numericEdit/>")
        + Text("Locked", "4in", "", "<textEdit/>", " access=\"readOnly\"")
        + Text("Born", "4.5in", "<bind match=\"once\"><picture>date{MM/DD/YYYY}</picture></bind>", "<dateTimeEdit/>")
        + Text("Odd", "5in", "<bind match=\"once\"><picture>num{99.999E}</picture></bind>", "<numericEdit/>")
        + Text("Js", "5.5in", "<calculate override=\"warning\"><script contentType=\"application/x-javascript\">this.rawValue = \"JSRAN\";</script></calculate>")
        + Text("Notes", "6in", "", "<textEdit multiLine=\"1\"/>")
        + "</subform>",
        layout: "position");

    internal const string FillData = "<S><Name>Ada Lovelace</Name><Country>CA</Country><Agree>N</Agree><Sex>M</Sex><Qty>1</Qty><Locked>fixed</Locked></S>";

    private static PdfDocument LaidOut(string? template = null, string? data = null, bool runScripts = true)
    {
        var document = PdfDocument.Open(XfaTestForms.BuildPdf(template ?? FillTemplate, XfaTestForms.Data(data ?? FillData)));
        var result = document.ApplyXfaLayout(new XfaLayoutOptions { RunFormCalc = runScripts }, TestContext.Current.CancellationToken);
        result.Status.Should().Be(XfaLayoutStatus.LaidOut, result.FailureReason);
        return document;
    }

    private static PdfField Field(PdfDocument document, string fullName)
    {
        var field = document.GetAcroForm()!.FindField(fullName);
        field.Should().NotBeNull(fullName);
        return field!;
    }

    private static void Set(PdfDocument document, string fullName, string? value) => Field(document, fullName).SetValue(value);

    private static string Datasets(PdfDocument document)
    {
        XfaPackets.TryRead(document, out var packets, out var reason).Should().BeTrue(reason);
        return packets!.Datasets!.ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
    }

    private static string DataText(PdfDocument document, string name)
    {
        XfaPackets.TryRead(document, out var packets, out _).Should().BeTrue();
        return packets!.DataRoot!.Descendants().Single(e => e.Name.LocalName == name).Value;
    }

    // ------------------------------------------------------------ write-back, re-layout

    /// <summary>
    /// #2033: Born binds date{MM/DD/YYYY} and has no format picture: the data holds the bind picture's text
    /// and the field the canonical date. Its value is text (no <c>&lt;value&gt;&lt;date/&gt;</c>), so Rule 4's
    /// default date picture does not apply (p165 keys it on the value's type) and the page draws the
    /// canonical text. Amount's format picture is applied.
    /// </summary>
    [Fact]
    public void DisplayText_IsWhatThePageDraws_TheValueStaysCanonical()
    {
        using var document = LaidOut();
        Set(document, "form1[0].S[0].Born[0]", "2026-10-20");

        DataText(document, "Born").Should().Be("10/20/2026");
        var born = Field(document, "form1[0].S[0].Born[0]");
        born.Value.Should().Be("2026-10-20");
        born.XfaDisplayText.Should().Be("2026-10-20");
        Field(document, "form1[0].S[0].Name[0]").XfaDisplayText.Should().Be("Ada Lovelace");

        using var formatted = LaidOut(XfaTestForms.Template(
            Text("Amount", "1in", "<value><decimal/></value><format><picture>num{$z,zz9.99}</picture></format>", "<numericEdit/>"),
            layout: "position"), "<Amount>1234.5</Amount>");
        var amount = Field(formatted, "form1[0].Amount[0]");
        amount.Value.Should().Be("1234.5");
        amount.XfaDisplayText.Should().Be("$1,234.50");
    }

    [Fact]
    public void Text_WritesTheDataNode_AndTheRelayoutRegeneratesTheField()
    {
        using var document = LaidOut();
        var pageDictionary = document.Pages[0].Dictionary;

        Set(document, "form1[0].S[0].Name[0]", "Grace Hopper");

        DataText(document, "Name").Should().Be("Grace Hopper");
        Field(document, "form1[0].S[0].Name[0]").Value.Should().Be("Grace Hopper", "K.2: /V follows the datasets");
        document.Pages[0].Dictionary.Should().BeSameAs(pageDictionary, "the page is updated in place (decision 13)");
        document.PageCount.Should().Be(1);
    }

    [Fact]
    public void MissingDataNode_IsCreatedAlongTheNormalPath()
    {
        using var document = LaidOut();
        Datasets(document).Should().NotContain("<City>");

        Set(document, "form1[0].S[0].City[0]", "Springfield");

        Datasets(document).Should().Contain("<S><Name>Ada Lovelace</Name>").And.Contain("<City>Springfield</City>",
            "p199: the node is created in the data group the field's subform binds");
        Field(document, "form1[0].S[0].City[0]").Value.Should().Be("Springfield");
    }

    [Fact]
    public void FormCalcRunsOnTheRelayout_AndTheCalculatedFieldIsReadOnly()
    {
        using var document = LaidOut();
        Field(document, "form1[0].S[0].Total[0]").Value.Should().Be("2");

        Set(document, "form1[0].S[0].Qty[0]", "21");

        Field(document, "form1[0].S[0].Total[0]").Value.Should().Be("42", "the remerge runs the calculate script again");
        var edit = () => Set(document, "form1[0].S[0].Total[0]", "7");
        edit.Should().Throw<InvalidOperationException>().WithMessage("*calculated*");
    }

    [Fact]
    public void WithFormScriptsTurnedOff_JavaScriptDoesNotRun()
    {
        using var document = LaidOut(runScripts: false);
        Set(document, "form1[0].S[0].Js[0]", "typed");

        Field(document, "form1[0].S[0].Js[0]").Value.Should().Be("typed");
        Datasets(document).Should().NotContain("JSRAN");
    }

    [Fact]
    public void Choice_DisplayTextStoresTheSaveValue_AndAnUnknownValueIsRefusedWithNothingChanged()
    {
        using var document = LaidOut();
        Set(document, "form1[0].S[0].Country[0]", "France");
        DataText(document, "Country").Should().Be("FR", "p758: the save column is stored");

        var before = Datasets(document);
        var edit = () => Set(document, "form1[0].S[0].Country[0]", "Atlantis");
        edit.Should().Throw<ArgumentException>().WithMessage("*Allowed*CA*FR*");
        Datasets(document).Should().Be(before);
    }

    [Fact]
    public void CheckButton_OnAndOff_ByItsValues()
    {
        using var document = LaidOut();
        Set(document, "form1[0].S[0].Agree[0]", "Y");
        DataText(document, "Agree").Should().Be("Y");
        Set(document, "form1[0].S[0].Agree[0]", "Off");
        DataText(document, "Agree").Should().Be("N", "p759: the off value");

        var edit = () => Set(document, "form1[0].S[0].Agree[0]", "maybe");
        edit.Should().Throw<ArgumentException>().WithMessage("*\"Y\"*");
    }

    [Fact]
    public void ExclusionGroup_IsSetThroughTheGroup_ByAMemberOnValue()
    {
        using var document = LaidOut();
        Set(document, "form1[0].S[0].Sex[0]", "F");

        DataText(document, "Sex").Should().Be("F", "short format (p196): the group's own data value");
        Datasets(document).Should().NotContain("<F>", "#2035 item 4: no member node turns the group into the long format");
        Field(document, "form1[0].S[0].Sex[0]").Value.Should().Be("F");
        var edit = () => Set(document, "form1[0].S[0].Sex[0]", "X");
        edit.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("2026-10-20", "10/20/2026")]   // canonical input, localized (p163 Rule 2, p176)
    [InlineData("10/20/2026", "10/20/2026")]   // input in the picture's own form
    public void BindPicture_DateSubset_StoresTheLocalForm(string input, string stored)
    {
        using var document = LaidOut();
        Set(document, "form1[0].S[0].Born[0]", input);
        DataText(document, "Born").Should().Be(stored);
    }

    [Fact]
    public void BindPicture_InputOfNeitherForm_AndAPictureOutsideTheSubset_AreRefused()
    {
        using var document = LaidOut();
        var wrongShape = () => Set(document, "form1[0].S[0].Born[0]", "20/10/2026");
        wrongShape.Should().Throw<ArgumentException>().WithMessage("*MM/DD/YYYY*");
        var unsupported = () => Set(document, "form1[0].S[0].Odd[0]", "5");
        unsupported.Should().Throw<InvalidOperationException>().WithMessage("*bind picture*#2019*");
    }

    [Fact]
    public void ReadOnlyAccess_IsRefusedWithItsReason()
    {
        using var document = LaidOut();
        var edit = () => Set(document, "form1[0].S[0].Locked[0]", "other");
        edit.Should().Throw<InvalidOperationException>().WithMessage("*readOnly*");
        DataText(document, "Locked").Should().Be("fixed");
    }

    [Fact]
    public void SingleLineField_RefusesALineBreak_MultilineTakesIt()
    {
        using var document = LaidOut();
        var edit = () => Set(document, "form1[0].S[0].Name[0]", "two\nlines");
        edit.Should().Throw<ArgumentException>();
        Set(document, "form1[0].S[0].Notes[0]", "two\r\nlines");
        Field(document, "form1[0].S[0].Notes[0]").Value.Should().Be("two\nlines");
    }

    [Fact]
    public void AFieldObjectReadBeforeAFill_IsRefused_NotSilentlyIgnored()
    {
        using var document = LaidOut();
        var stale = Field(document, "form1[0].S[0].City[0]");
        Set(document, "form1[0].S[0].Name[0]", "Grace Hopper");

        var edit = () => stale.SetValue("Springfield");
        edit.Should().Throw<InvalidOperationException>().WithMessage("*read the form's fields again*");
    }

    [Fact]
    public void SomExpressions_ResolveToTheGeneratedFieldName()
    {
        using var document = LaidOut();
        XfaDynamicFill.ResolveSomPath(document, "form1.S.Name").Should().Be("form1[0].S[0].Name[0]");
        XfaDynamicFill.ResolveSomPath(document, "xfa.form.form1.S.Sex").Should().Be("form1[0].S[0].Sex[0]");
        XfaDynamicFill.ResolveSomPath(document, "$form.form1.S[0].City[0]").Should().Be("form1[0].S[0].City[0]");
        XfaDynamicFill.ResolveSomPath(document, "form1.S.Nowhere").Should().BeNull();
    }

    // ------------------------------------------------------------ change and clear leave no trace (plan section 3)

    [Fact]
    public void ChangingAToB_LeavesNoTraceOfA_AndThePlantedReachableOldFieldIsFound()
    {
        using var document = LaidOut();
        Set(document, "form1[0].S[0].City[0]", Secret);
        var old = Field(document, "form1[0].S[0].City[0]").RawDictionary;

        Set(document, "form1[0].S[0].City[0]", "Beta");

        var saved = document.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, Secret).Should().BeEmpty("the old datasets text, field, widget and appearance are all gone");
        SavedPdfLeakScanner.FindTerm(saved, "Beta").Should().NotBeEmpty();

        // Planted: the replaced field kept reachable. The scanner must see it.
        document.Catalog["Planted"] = document.AddIndirectObject(old);
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), Secret).Should().NotBeEmpty();
    }

    [Fact]
    public void Clearing_LeavesNothing_AndNoNullMarker()
    {
        using var document = LaidOut(data: "<S><Name xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\"/></S>");
        Set(document, "form1[0].S[0].Name[0]", Secret);
        Datasets(document).Should().NotContain("nil", "p141: an assigned value is no longer null");

        Set(document, "form1[0].S[0].Name[0]", null);

        DataText(document, "Name").Should().BeEmpty();
        Datasets(document).Should().NotContain("nil", "p150-151: an empty node is the null value of the default nullType");
        Field(document, "form1[0].S[0].Name[0]").Value.Should().BeNullOrEmpty();
        var saved = document.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, Secret).Should().BeEmpty();

        // Planted: the filled datasets stream kept reachable.
        using var filled = LaidOut();
        Set(filled, "form1[0].S[0].Name[0]", Secret);
        var acroForm = (PdfDictionary)filled.Resolve(filled.Catalog.GetOptional("AcroForm")!);
        var packet = XfaStaticDataSync.FindPacket(filled, (PdfArray)filled.Resolve(acroForm.GetOptional("XFA")!), "datasets")!;
        document.Catalog["Planted"] = document.AddIndirectObject(PdfStream.CreateCompressed(packet.DecodedData));
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), Secret).Should().NotBeEmpty();
    }

    [Fact]
    public void AFill_ResetsANonEmptyFormPacket_AndReportsIt()
    {
        var xdp = "<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\">" + FillTemplate
            + "<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\"><xfa:data>" + XfaTestForms.Data(FillData) + "</xfa:data></xfa:datasets>"
            + "<form xmlns=\"http://www.xfa.org/schema/xfa-form/2.8/\" checksum=\"abc\"><subform name=\"form1\"><field name=\"Name\"><value><text>"
            + Secret + "</text></value></field></subform></form></xdp:xdp>";
        using var document = PdfDocument.Open(XfaTestForms.BuildPdfFromXdp(xdp));
        document.ApplyXfaLayout(cancellationToken: TestContext.Current.CancellationToken).Status.Should().Be(XfaLayoutStatus.LaidOut);

        Set(document, "form1[0].S[0].Name[0]", "Grace Hopper");

        document.XfaFillSession!.Notes.Should().Contain(n => n.Contains("form packet", StringComparison.Ordinal));
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), Secret).Should().BeEmpty("decision 14: the saved form state went");
    }

    // ------------------------------------------------------------ pages in place, annotations (decision 13)

    private static readonly string GrowingTemplate = XfaTestForms.Template(
        "<subform name=\"S\" w=\"8in\" layout=\"tb\">"
        + "<field name=\"Notes\" w=\"8in\" minH=\"0.3in\"><ui><textEdit multiLine=\"1\"/></ui><font size=\"12pt\"/></field>"
        + "<field name=\"After\" w=\"3in\" h=\"0.3in\"><ui><textEdit/></ui></field>"
        + "</subform>");

    private static string ManyLines(int count) => string.Join("\n", Enumerable.Range(1, count).Select(i => $"line {i}"));

    [Fact]
    public void UserAnnotation_AndOutline_KeepTheirPage()
    {
        using var document = LaidOut();
        var note = document.AddTextAnnotation(1, new PdfRectangle(500, 700, 520, 720), "my note");
        document.AddOutlineItem("Form", 1);
        var page = document.Pages[0].Dictionary;

        Set(document, "form1[0].S[0].Name[0]", "Grace Hopper");

        document.Pages[0].Dictionary.Should().BeSameAs(page);
        var annots = (PdfArray)document.Resolve(page.GetOptional("Annots")!);
        annots.Select(a => document.Resolve(a)).OfType<PdfDictionary>()
            .Select(d => d.GetOptional("Contents")).OfType<PdfString>().Select(c => c.Value)
            .Should().Contain("my note", "a user annotation stays on its page");
        document.GetAcroForm()!.Fields.Should().Contain(f => f.FullName == "form1[0].S[0].Name[0]");
        _ = note;
    }

    [Fact]
    public void PageCountChange_WithoutUserAnnotations_AppendsAndRemovesPages()
    {
        using var document = LaidOut(GrowingTemplate, "<S/>");
        document.PageCount.Should().Be(1);
        var first = document.Pages[0].Dictionary;

        Set(document, "form1[0].S[0].Notes[0]", ManyLines(70));
        document.PageCount.Should().BeGreaterThan(1, "fixture sanity: the notes push the next field to a new page");
        document.Pages[0].Dictionary.Should().BeSameAs(first);

        Set(document, "form1[0].S[0].Notes[0]", "short");
        document.PageCount.Should().Be(1);
        document.Pages[0].Dictionary.Should().BeSameAs(first);
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "line 69").Should().BeEmpty("the removed page and its widgets went");
    }

    [Fact]
    public void PageCountChange_WithAUserAnnotation_IsRefused_AndNothingChanges()
    {
        using var document = LaidOut(GrowingTemplate, "<S/>");
        document.AddTextAnnotation(1, new PdfRectangle(500, 700, 520, 720), "my note");
        var datasets = Datasets(document);
        var fields = document.GetAcroForm()!.Fields.Select(f => f.FullName).ToList();

        var edit = () => Set(document, "form1[0].S[0].Notes[0]", ManyLines(70));

        edit.Should().Throw<InvalidOperationException>().WithMessage("*annotation*");
        Datasets(document).Should().Be(datasets);
        document.PageCount.Should().Be(1);
        document.GetAcroForm()!.Fields.Select(f => f.FullName).Should().Equal(fields);
        Set(document, "form1[0].S[0].After[0]", "still fillable");
        Field(document, "form1[0].S[0].After[0]").Value.Should().Be("still fillable");
    }

    [Fact]
    public void PagesAddedSinceTheLayout_RefuseTheFill()
    {
        using var document = LaidOut();
        document.Pages.AddBlank(612, 792);
        var datasets = Datasets(document);

        var edit = () => Set(document, "form1[0].S[0].Name[0]", "Grace Hopper");

        edit.Should().Throw<InvalidOperationException>().WithMessage("*added, removed or reordered*");
        Datasets(document).Should().Be(datasets);
    }

    // ------------------------------------------------------------ refusals that keep signed or saved state

    [Fact]
    public void XmlSignature_RefusesEveryFill()
    {
        var data = "<S><Name>Ada</Name><Signature xmlns=\"http://www.w3.org/2000/09/xmldsig#\"><SignedInfo/></Signature></S>";
        using var document = LaidOut(data: data);
        var edit = () => Set(document, "form1[0].S[0].Name[0]", "Grace Hopper");
        edit.Should().Throw<InvalidOperationException>().WithMessage("*XML signature*");
    }

    [Fact]
    public void AfterARedaction_TheGeneratedFieldsAreGone_SoNothingCanBringTheDatasetsBack()
    {
        using var document = LaidOut();
        Set(document, "form1[0].S[0].Name[0]", Secret);
        document.GetPage(1).RedactArea(new PdfRectangle(80, 792 - 70, 320, 792 - 40), RedactionOptions.Default with { DrawBox = false });

        (document.GetAcroForm()?.Fields ?? Array.Empty<PdfField>()).Should().BeEmpty("decision 17 flattened the generated fields");
        PdfXfaLayout.HasXfaEntry(document).Should().BeFalse("decision 5");
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), Secret).Should().BeEmpty();
    }

    /// <summary>#2631: a rich-text field whose data is an XHTML body saved without its namespace takes a value.</summary>
    [Fact]
    public void RichTextData_WithoutTheXhtmlNamespace_IsReplacedByTheTypedText()
    {
        using var document = LaidOut(
            XfaTestForms.Template(Text("Ifp", "1in", "<value><exData contentType=\"text/html\"/></value>"), layout: "position"),
            "<Ifp><body><p>BRINY TWO</p></body></Ifp>");
        Set(document, "form1[0].Ifp[0]", "BRINY THREE");
        Datasets(document).Should().Contain("<Ifp>BRINY THREE</Ifp>");
        Field(document, "form1[0].Ifp[0]").Value.Should().Be("BRINY THREE");
    }

    /// <summary>#2631: a field bound to Name[3] while there is none yet: the ones before it are created, empty.</summary>
    [Fact]
    public void DataRef_PastTheNextFreeIndex_CreatesTheOnesBefore_UpToALimit()
    {
        string Bound(string name, string y, int index) =>
            Text(name, y, $"<bind match=\"dataRef\" ref=\"$record.Names.Name[{index}]\"/>");
        using var document = LaidOut(
            XfaTestForms.Template(Bound("Third", "1in", 3) + Bound("First", "2in", 0) + Bound("Huge", "3in", 2000000000), layout: "position"),
            "");
        Set(document, "form1[0].Third[0]", "Delta");
        Datasets(document).Should().Contain("<Names><Name /><Name /><Name /><Name>Delta</Name></Names>");
        Set(document, "form1[0].First[0]", "Alpha");
        Datasets(document).Should().Contain("<Names><Name>Alpha</Name><Name /><Name /><Name>Delta</Name></Names>");
        Field(document, "form1[0].Third[0]").Value.Should().Be("Delta");
        FluentActions.Invoking(() => Set(document, "form1[0].Huge[0]", "x")).Should().Throw<InvalidOperationException>();
    }

    /// <summary>#2622: a wage the form's data picture has no room for is stored plain, and still there after a reopen.</summary>
    [Fact]
    public void AValueTheBindPictureCannotHold_IsStored_AndSurvivesAReopen()
    {
        using var document = LaidOut(
            XfaTestForms.Template(Text("Wage", "1in", "<bind><picture>num{9.99}</picture></bind>"), layout: "position"), "");
        Set(document, "form1[0].Wage[0]", "1234.56");
        Datasets(document).Should().Contain("<Wage>1234.56</Wage>");

        using var reopened = PdfDocument.Open(document.SaveToBytes());
        reopened.ApplyXfaLayout();
        Field(reopened, "form1[0].Wage[0]").Value.Should().Be("1234.56");
    }
}
