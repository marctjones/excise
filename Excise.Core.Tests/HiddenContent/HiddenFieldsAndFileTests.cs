using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.HiddenContent;
using Excise.Core.Primitives;
using Excise.Core.Xfa;
using Excise.TestSupport;
using Xunit;
using static Excise.Core.Tests.Text.Segmentation.FormXObjectRedactionTests;

namespace Excise.Core.Tests.HiddenContent;

/// <summary>#2687: fields and comments that do not show, each reason, and what the file carries beside its pages.</summary>
public class HiddenFieldsAndFileTests
{
    // Flags of §12.5.3 Table 167: 2 Hidden, 4 Print, 32 NoView.
    [Theory]
    [InlineData("/F 2", HiddenItemReason.Hidden)]
    [InlineData("/F 6", HiddenItemReason.Hidden)]
    [InlineData("/F 32", HiddenItemReason.NotOnScreen)]
    [InlineData("/F 36", HiddenItemReason.PrintOnly)]
    [InlineData("/F 4 /OC 6 0 R", HiddenItemReason.LayerOff)]
    public void AFieldAndAComment_GiveTheirReason(string entries, object reason)
    {
        var findings = Scan(
            $"<< /Type /Annot /Subtype /Widget /FT /Tx /T (salary) /V (90000) /Rect [50 50 150 70] {entries} >>",
            $"<< /Type /Annot /Subtype /Text /Contents (Ask the client) /Rect [200 200 220 220] {entries} >>");

        findings.Should().HaveCount(2).And.OnlyContain(f => f.Reason == (HiddenItemReason)reason
            && f.Group == HiddenContentGroup.FieldsAndComments && f.PageNumber == 1 && f.Explanation.Length > 0);
        findings[0].Should().Match<HiddenContentFinding>(f =>
            f.Kind == HiddenContentKind.HiddenField && f.Name == "salary" && f.Text == "90000" && f.Area == new PdfRectangle(50, 50, 150, 70));
        findings[1].Should().Match<HiddenContentFinding>(f =>
            f.Kind == HiddenContentKind.HiddenAnnotation && f.Name == "Note" && f.Text == "Ask the client");
    }

    [Fact]
    public void WhatShows_IsNotReported() => Scan(
        "<< /Type /Annot /Subtype /Widget /FT /Tx /T (a) /V (x) /Rect [50 50 150 70] /F 4 >>",
        "<< /Type /Annot /Subtype /Widget /FT /Sig /T (s) /Rect [0 0 0 0] /F 132 >>",
        "<< /Type /Annot /Subtype /Text /Contents (note) /Rect [200 200 220 220] >>",
        "<< /Type /Annot /Subtype /Popup /Rect [900 200 990 220] /F 2 >>").Should().BeEmpty();

    [Fact]
    public void AFieldWithSeveralBoxes_CountsOnlyTheHiddenOnes()
    {
        using var document = PdfDocument.Open(Pdf("/Fields [10 0 R]", ["11 0 R", "12 0 R"],
            Obj("<< /FT /Tx /T (name) /V (Ann) /Kids [11 0 R 12 0 R] >>"),
            Obj("<< /Type /Annot /Subtype /Widget /Parent 10 0 R /Rect [50 50 150 70] /F 4 >>"),
            Obj("<< /Type /Annot /Subtype /Widget /Parent 10 0 R /Rect [50 90 150 110] /F 2 >>")));

        var finding = HiddenContentScanner.Scan(document).Findings.Should().ContainSingle().Subject;
        finding.Places.Should().Equal(new HiddenContentPlace(1, new PdfRectangle(50, 90, 150, 110)));
        finding.Explanation.Should().Contain("1 of its 2 boxes");
    }

    [Fact]
    public void APasswordField_KeepsItsValue()
    {
        var finding = Scan("<< /Type /Annot /Subtype /Widget /FT /Tx /Ff 8192 /T (pin) /V (4711) /Rect [50 50 150 70] /F 2 >>")
            .Should().ContainSingle().Subject;
        finding.Text.Should().BeNull();
        finding.IsValueWithheld.Should().BeTrue();
    }

    [Fact]
    public void ABoxWithoutASize_HasNothingToOutline()
    {
        Scan("<< /Type /Annot /Subtype /Widget /FT /Tx /T (id) /V (7) /Rect [0 0 0 0] /F 2 >>")
            .Should().ContainSingle().Which.Places.Should().Equal(new HiddenContentPlace(1, null));
        Scan("<< /Type /Annot /Subtype /Widget /FT /Tx /T (id) /V (7) /Rect [0 0 0 0] /F 4 >>")
            .Should().ContainSingle().Which.Reason.Should().Be(HiddenItemReason.NoBox);
    }

    [Fact]
    public void AFieldOutsideThePage_IsReported() =>
        Scan("<< /Type /Annot /Subtype /Widget /FT /Tx /T (far) /V (7) /Rect [700 50 800 70] /F 4 >>")
            .Should().ContainSingle().Which.Reason.Should().Be(HiddenItemReason.OutsidePage);

    [Fact]
    public void ADynamicXfaForm_GivesItsOwnReasons_AndNoPage()
    {
        static string Field(string name, string presence) =>
            $"<field name=\"{name}\" presence=\"{presence}\" w=\"2in\" h=\"0.3in\"><ui><textEdit/></ui><value><text>v-{name}</text></value></field>";
        var template = XfaTestForms.Template(Field("Shown", "visible") + Field("A", "hidden") + Field("B", "invisible")
            + Field("C", "inactive") + "<subform name=\"Part\" presence=\"hidden\" layout=\"tb\">" + Field("D", "visible") + "</subform>"
            + "<field name=\"Pin\" presence=\"hidden\" w=\"2in\" h=\"0.3in\"><ui><passwordEdit/></ui><value><text>4711</text></value></field>");
        using var document = PdfDocument.Open(XfaTestForms.BuildPdf(template));
        document.ApplyXfaLayout().ShowsForm.Should().BeTrue();

        var fields = HiddenContentScanner.Scan(document).Findings.Where(f => f.Kind == HiddenContentKind.HiddenField).ToList();

        fields.Select(f => (f.Name!.Split('.')[^1], f.Reason, f.Text)).Should().BeEquivalentTo(new[]
        {
            ("A[0]", HiddenItemReason.XfaHidden, (string?)"v-A"),
            ("B[0]", HiddenItemReason.XfaInvisible, "v-B"),
            ("C[0]", HiddenItemReason.XfaInactive, "v-C"),
            ("D[0]", HiddenItemReason.XfaHidden, "v-D"),
            ("Pin[0]", HiddenItemReason.XfaHidden, null),
        });
        fields.Should().OnlyContain(f => f.Places.Count == 0, "the box Excise makes for them on page 1 is not where they belong");
    }

    [Fact]
    public void AttachmentsScriptsAndDetails_AreListed()
    {
        var pdf = Pdf("", ["10 0 R", "11 0 R"],
            Obj("<< /Type /Annot /Subtype /FileAttachment /Rect [50 50 70 70] /FS << /Type /Filespec /F (costs.xlsx) /EF << /F 12 0 R >> >> >>"),
            Obj("<< /Type /Annot /Subtype /Link /Rect [90 50 170 70] /A << /S /JavaScript /JS (app.beep\\(\\)) >> >>"),
            Stream("/Type /EmbeddedFile", "abc"));
        using var document = PdfDocument.Open(pdf);
        document.SetAuthor("Ann Example");
        document.SetProducer("Some Software");

        var findings = HiddenContentScanner.Scan(document).Findings;

        findings.Should().OnlyContain(f => f.Group == HiddenContentGroup.InFile);
        findings.Single(f => f.Kind == HiddenContentKind.Attachment).Should()
            .Match<HiddenContentFinding>(f => f.Name == "costs.xlsx" && f.PageNumber == 1);
        findings.Where(f => f.Kind == HiddenContentKind.Script).Select(f => f.Text).Should()
            .BeEquivalentTo("app.alert(1)", "app.beep()");
        findings.Single(f => f.Kind == HiddenContentKind.DocumentDetail).Should()
            .Match<HiddenContentFinding>(f => f.Name == "Author" && f.Text == "Ann Example");
    }

    /// <summary>One page with these annotations, whose fields are all in the form.</summary>
    private static IReadOnlyList<HiddenContentFinding> Scan(params string[] annotations)
    {
        var numbers = annotations.Select((_, i) => $"{10 + i} 0 R").ToArray();
        var fields = numbers.Where((_, i) => annotations[i].Contains("/Widget"));
        using var document = PdfDocument.Open(
            Pdf($"/Fields [{string.Join(' ', fields)}]", numbers, [.. annotations.Select(Obj)], script: false));
        return HiddenContentScanner.Scan(document).Findings;
    }

    internal static byte[] Pdf(string form, string[] annotations, params byte[][] objects) => Pdf(form, annotations, objects, script: form.Length == 0);

    private static byte[] Pdf(string form, string[] annotations, byte[][] objects, bool script) => Build(
    [
        Obj("<< /Type /Catalog /Pages 2 0 R /AcroForm << " + form + " >> /OCProperties << /OCGs [6 0 R] /D << /OFF [6 0 R] >> >> "
            + (script ? "/Names << /JavaScript << /Names [(start) << /S /JavaScript /JS (app.alert\\(1\\)) >>] >> >>" : "") + " >>"),
        Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
        Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Annots [{string.Join(' ', annotations)}] >>"),
        Stream("", ""),
        Obj(HelveticaFont),
        Obj("<< /Type /OCG /Name (Internal) >>"),
        Obj("null"),
        Obj("null"),
        Obj("null"),
        .. objects,
    ]);
}
