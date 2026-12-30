using System.Xml.Linq;
using AwesomeAssertions;
using Excise.Content;
using Excise.Core.Document;
using Excise.Drawing;
using Excise.Fonts;
using Excise.Forms;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Excise.TestSupport.Fixtures;

namespace Excise.Xfa.Tests;

/// <summary>
/// Placement and text of dynamic XFA forms, on shapes reduced from public forms that Excise laid out
/// differently from Adobe or pdf.js (#2623 to #2632).
/// </summary>
public class XfaFormFidelityTests
{
    private const string TwoColumns =
        "<pageSet><pageArea name=\"P\" id=\"P\">"
        + "<contentArea name=\"Left\" id=\"Left\" x=\"0.5in\" y=\"0.5in\" w=\"3.5in\" h=\"10in\"/>"
        + "<contentArea name=\"Right\" id=\"Right\" x=\"4.5in\" y=\"0.5in\" w=\"3.5in\" h=\"10in\"/>"
        + "<medium stock=\"letter\" short=\"8.5in\" long=\"11in\"/></pageArea></pageSet>";

    private static string Field(string name, string size = "w=\"2in\" h=\"0.5in\"", string inner = "")
        => $"<field name=\"{name}\" {size}>{inner}<ui><textEdit/></ui></field>";

    private static Dictionary<string, XfaFieldInfo> LayOut(PdfDocument document, XfaLayoutOptions? options = null)
    {
        var result = document.ApplyXfaLayout(options, TestContext.Current.CancellationToken);
        result.Status.Should().Be(XfaLayoutStatus.LaidOut, result.FailureReason);
        return result.Fields.Where(f => f.Name != null).ToDictionary(f => f.Name!);
    }

    private static XfaBudget Budget() => new(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);

    private static XfaFontSpec Font(string face, double size) => new(face, size, false, false, false, PdfColor.Black);

    [Fact]
    public void ABreakToANamedColumn_FillsThatColumnOfTheSamePage()
    {
        using var document = PdfDocument.Open(XfaTestForms.BuildPdf(XfaTestForms.Template(
            $"<subform name=\"A\" layout=\"tb\">{Field("One")}</subform>"
            + $"<subform name=\"B\" layout=\"tb\"><breakBefore targetType=\"contentArea\" target=\"#Right\" startNew=\"1\"/>{Field("Two")}</subform>",
            pageSet: TwoColumns)));

        var fields = LayOut(document);

        document.PageCount.Should().Be(1);
        fields["One"].Rect!.Value.X.Should().BeApproximately(36, 0.1);
        fields["Two"].Rect!.Value.X.Should().BeApproximately(324, 0.1);
        fields["Two"].Rect!.Value.Y2.Should().BeApproximately(fields["One"].Rect!.Value.Y2, 0.1);
    }

    /// <summary>The label was squeezed into what the first field left of the line, and its text cut off.</summary>
    [Fact]
    public void AGrowingItemThatDoesNotFitItsLine_MovesToTheNextOne()
    {
        using var document = PdfDocument.Open(XfaTestForms.BuildPdf(XfaTestForms.Template(
            "<subform name=\"L\" layout=\"lr-tb\" w=\"6in\">" + Field("First", "w=\"5in\" h=\"0.5in\"")
            + "<field name=\"Late\" minH=\"0.2in\"><font typeface=\"Arial\" size=\"10pt\"/><ui><textEdit/></ui>"
            + "<value><text>A sentence that needs two inches of line</text></value></field></subform>")));

        var fields = LayOut(document);

        var first = fields["First"].Rect!.Value;
        var late = fields["Late"].Rect!.Value;
        late.X.Should().BeApproximately(first.X, 0.1);
        late.Y2.Should().BeLessThanOrEqualTo(first.Y + 0.1);
        late.Width.Should().BeGreaterThan(150);
    }

    private static XfaTextBlock Rich(string body, double width) => XfaText.Layout(
        XfaRichText.Paragraphs(XElement.Parse($"<body xmlns=\"http://www.w3.org/1999/xhtml\">{body}</body>"), Font("Arial", 10), null),
        width, true, XfaParaSpec.Default, Font("Arial", 10), Budget());

    [Fact]
    public void AHangingIndent_KeepsTheFirstWordInsideTheBox()
    {
        var lines = Rich("<p style=\"text-indent:-14pt\">one two three four five six</p>", 60).Lines;

        lines[0].Runs[0].X.Should().BeApproximately(0, 0.01);
        lines[1].Runs[0].X.Should().BeApproximately(14, 0.01);
    }

    [Fact]
    public void ATab_MovesToItsStop()
    {
        var line = Rich("<p style=\"tab-interval:36pt\">a<span style=\"xfa-tab-count:1\"> </span>b</p>", 200).Lines[0];

        line.Runs.Select(r => r.Text).Should().Equal("a", "b");
        line.Runs[1].X.Should().BeApproximately(36, 0.01);
    }

    [Fact]
    public void MarkupInCData_IsReadAsRichText()
    {
        var data = XElement.Parse("<exData contentType=\"text/html\"><![CDATA[<body xmlns=\"http://www.w3.org/1999/xhtml\"><p>Hello</p></body>]]></exData>");

        var body = XfaRichText.FindXhtmlBody(data);

        body.Should().NotBeNull();
        body!.Value.Should().Be("Hello");
    }

    /// <summary>Kug 101 numbers a question "4." in a box 0.3pt too narrow; the dot was clipped away.</summary>
    [Fact]
    public void AWordAHairTooWide_IsNotBroken()
        => XfaText.Layout(XfaText.PlainParagraphs("4.", Font("Arial", 10)), 8.05, true, XfaParaSpec.Default, Font("Arial", 10), Budget())
            .Lines.Should().ContainSingle();

    /// <summary>
    /// From the runs Designer caches (<c>renderCache.textRun</c>): the first line is as high as its font,
    /// the next ones 1.2 times that, and the baseline is the face's descent above each line's bottom.
    /// </summary>
    [Fact]
    public void Lines_SitWhereDesignerCachesThem()
    {
        var block = XfaText.Layout(XfaText.PlainParagraphs("a\nb", Font("Myriad Pro", 10)), 100, true,
            XfaParaSpec.Default, Font("Myriad Pro", 10), Budget());

        block.Lines.Select(l => l.Height).Should().Equal(10, 12);
        block.Lines.Select(l => l.Descent).Should().Equal(2.5, 2.5);
    }

    [Fact]
    public void AFontInTheFormsResources_MeasuresAndDrawsItsText()
    {
        using var document = PdfDocument.Open(XfaTestForms.BuildPdf(XfaTestForms.Template(
            "<draw name=\"D\" w=\"4in\" h=\"0.5in\"><font typeface=\"DejaVu Sans\" size=\"10pt\"/><value><text>Hamburg</text></value></draw>")));
        var program = TestFontFixtures.LoadDejaVuSansBytes();
        var widths = new PdfArray();
        for (int code = 0; code < 256; code++)
            widths.Add(700);
        var descriptor = new PdfDictionary { ["FontFamily"] = new PdfString("DejaVu Sans") };
        descriptor.SetInt("FontWeight", 400);
        descriptor["FontFile2"] = document.AddIndirectObject(new PdfStream(program));
        var font = new PdfDictionary { ["Widths"] = widths, ["FontDescriptor"] = document.AddIndirectObject(descriptor) };
        font.SetName("Type", "Font");
        font.SetName("Subtype", "TrueType");
        font.SetName("BaseFont", "DejaVuSans");
        font.SetName("Encoding", "WinAnsiEncoding");
        font.SetInt("FirstChar", 0);
        var reference = document.AddIndirectObject(font);
        ((PdfDictionary)document.Resolve(document.Catalog["AcroForm"]))["DR"] =
            new PdfDictionary { ["Font"] = new PdfDictionary { ["DejaVuSans"] = reference } };

        var spec = Font("DejaVu Sans", 10) with { FormFonts = XfaFormFonts.Read(document) };
        spec.Width("Hamburg").Should().BeApproximately(49, 0.01);
        LayOut(document);

        document.Pages[0].GetFonts().Should().ContainSingle().Which.Font.Should().BeSameAs(font);
        document.Pages[0].Text.Should().Contain("Hamburg");
    }

    /// <summary>Canada IMM 5650: the state name is UTF-8 bytes in the file and text everywhere else (#2632).</summary>
    [Fact]
    public void AnAccentedRadioValue_ReadsBackAsText_AndCanBeChosenAgain()
    {
        static string Option(string value)
            => $"<field w=\"1in\" h=\"0.3in\"><ui><checkButton shape=\"round\"/></ui><items><text>{value}</text></items></field>";
        using var document = PdfDocument.Open(XfaTestForms.BuildPdf(XfaTestForms.Template(
            $"<exclGroup name=\"Who\" layout=\"tb\">{Option("employés")}{Option("autres")}</exclGroup>")));
        document.ApplyXfaLayout(cancellationToken: TestContext.Current.CancellationToken)
            .Status.Should().Be(XfaLayoutStatus.LaidOut);
        document.GetAcroForm()!.FindField("form1[0].Who[0]")!.SetValue("employés");

        using var reopened = PdfDocument.Open(document.SaveToBytes());
        reopened.ApplyXfaLayout(cancellationToken: TestContext.Current.CancellationToken);
        // Every fill lays the form out again and replaces its fields.
        PdfField Who() => reopened.GetAcroForm()!.FindField("form1[0].Who[0]")!;

        Who().Value.Should().Be("employés");
        Who().ButtonExportValues.Should().Equal("employés", "autres");
        Who().RawDictionary.GetDirectNameOrNull("V").Should().Be("employÃ©s", "the file keeps the UTF-8 bytes");
        Who().SetValue("autres");
        Who().SetValue("employés");
        Who().WidgetDictionaries.Select(w => w.GetDirectNameOrNull("AS")).Should().Equal("employÃ©s", "Off");
    }

    /// <summary>The same names in a form without XFA, which <see cref="PdfField"/> writes itself.</summary>
    [Fact]
    public void AnAccentedRadioValue_CanBeChosenInAnOrdinaryForm()
    {
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(200, 200);
        var on = PdfName.FromText("employés");
        var states = new PdfDictionary { [on] = document.AddIndirectObject(new PdfStream(Array.Empty<byte>())) };
        var box = new PdfDictionary { ["AP"] = new PdfDictionary { ["N"] = states } };
        box.SetName("FT", "Btn");
        box.SetName("Subtype", "Widget");
        box.SetString("T", "Who");
        box["Rect"] = new PdfArray { 10, 10, 20, 20 };
        var reference = document.AddIndirectObject(box);
        document.Pages[0].Dictionary["Annots"] = new PdfArray { reference };
        document.Catalog["AcroForm"] = new PdfDictionary { ["Fields"] = new PdfArray { reference } };
        var field = document.GetAcroForm()!.FindField("Who")!;

        field.SetValue("employés");

        field.Value.Should().Be("employés");
        box.GetDirectNameOrNull("V").Should().Be(on.Value);
        box.GetDirectNameOrNull("AS").Should().Be(on.Value);
    }

    [Fact]
    public void ALayoutStoppedByTheClock_SaysSo()
    {
        using var document = PdfDocument.Open(XfaTestForms.BuildPdf(XfaTestForms.Template(
            string.Concat(Enumerable.Range(0, 200).Select(i => Field("F" + i))))));

        var result = document.ApplyXfaLayout(new XfaLayoutOptions { TimeLimit = TimeSpan.Zero }, TestContext.Current.CancellationToken);

        result.Status.Should().Be(XfaLayoutStatus.Failed);
        result.TimedOut.Should().BeTrue();
    }

    /// <summary>Compressing the whole fallback font took most of the time of every entry (#2629).</summary>
    [Fact]
    public void AnEmbeddedFont_IsCompressedOnlyWhenSaved()
    {
        using var document = PdfDocument.CreateNew();
        var page = document.Pages.AddBlank(200, 200);
        using (var graphics = page.GetGraphics())
            graphics.DrawString("Ж", PdfFont.FromTrueType(TestFontFixtures.LoadDejaVuSansBytes(), 12), PdfBrush.Black, 20, 20);

        Program(document).ContainsKey("Filter").Should().BeFalse();
        using var saved = PdfDocument.Open(document.SaveToBytes());
        Program(saved).GetDirectNameOrNull("Filter").Should().Be("FlateDecode");
        saved.Pages[0].Text.Should().Contain("Ж");

        static PdfStream Program(PdfDocument document)
        {
            var type0 = document.Pages[0].GetFonts().Single().Font;
            var cid = (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(type0["DescendantFonts"]))[0]);
            var descriptor = (PdfDictionary)document.Resolve(cid["FontDescriptor"]);
            return (PdfStream)document.Resolve(descriptor["FontFile2"]);
        }
    }
}
