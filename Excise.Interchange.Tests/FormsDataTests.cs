using System.Text;
using AwesomeAssertions;
using Excise.Annotations;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.Interchange.Tests;

/// <summary>
/// FDF and XFDF (ISO 32000-2 §12.7.8, ISO 19444-1). The files under "Acrobat" below are written by hand in
/// the form Acrobat gives them, so what is read is not only what Excise writes.
/// </summary>
public class FormsDataTests
{
    private static readonly PdfRectangle Box = new(100, 600, 250, 620);

    private static FormsDataFile Read(string text) => FormsDataFile.Read(Encoding.Latin1.GetBytes(text));

    private static FormsDataFile Through(FormsDataFile file, bool xfdf) =>
        FormsDataFile.Read(xfdf ? XfdfFormat.Write(file) : FdfFormat.Write(file));

    private static PdfDocument Form()
    {
        var document = PdfDocument.CreateNew();
        document.Pages.AddBlank();
        document.AddTextField(1, Box, "person.name");
        document.AddTextField(1, Box, "person.town");
        document.AddCheckBox(1, Box, "agree");
        document.AddChoiceField(1, Box, "colour", ["Red", "Green"]);
        return document;
    }

    private static PdfField Field(PdfDocument document, string name) => document.GetAcroForm()!.FindField(name)!;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FormValues_GoToAnotherCopyOfTheForm(bool xfdf)
    {
        using var filled = Form();
        Field(filled, "person.name").SetValue("Zoë (O'Brien) \\ 1\u00A0000 <&>");
        Field(filled, "agree").SetValue("Yes");
        Field(filled, "colour").SetValue("Green");
        using var target = Form();
        Field(target, "person.town").SetValue("Bergen");

        using var file = Through(FormsDataExport.FormValues(filled, "/home/someone/tax.pdf"), xfdf);
        var result = FormImport.Apply(target, file);

        file.PdfName.Should().Be("tax.pdf", "the folder says who made the file");
        result.Problems.Should().BeEmpty();
        Field(target, "person.name").Value.Should().Be("Zoë (O'Brien) \\ 1\u00A0000 <&>");
        Field(target, "agree").Value.Should().Be("Yes");
        Field(target, "colour").Value.Should().Be("Green");
        Field(target, "person.town").Value.Should().BeNullOrEmpty("the file has it blank");

        FormImport.Restore(target, result.Changes, before: true);
        Field(target, "person.name").Value.Should().BeNullOrEmpty();
        (Field(target, "agree").Value ?? "Off").Should().Be("Off");
        Field(target, "person.town").Value.Should().Be("Bergen");
        FormImport.Restore(target, result.Changes, before: false);
        Field(target, "colour").Value.Should().Be("Green");
    }

    [Fact]
    public void AcrobatFormData_NestedFieldsAndABlankValue_AreRead()
    {
        using var file = Read("""
            %FDF-1.2
            1 0 obj
            <</FDF<</F(form.pdf)/Fields[<</T(person)/Kids[<</T(name)/V(Ada)>><</T(town)/V()>>]>><</T(agree)/V/Yes>>]/ID[<0102><0304>]>>/Type/Catalog>>
            endobj
            trailer
            <</Root 1 0 R>>
            %%EOF
            """);

        file.Fields.Select(f => (f.FullName, string.Join('|', f.Values))).Should()
            .Equal(("person.name", "Ada"), ("person.town", ""), ("agree", "Yes"));
        file.PdfId.Should().Equal(1, 2);
    }

    [Fact]
    public void WhatTheFormCannotTake_IsReportedAndLeftAlone()
    {
        using var target = Form();
        target.AddTextField(1, Box, "fixed", "kept", readOnly: true);
        target.AddTextField(1, Box, "short").RawDictionary.SetInt("MaxLen", 3);
        using var file = Read("""
            <?xml version="1.0" encoding="UTF-8"?>
            <xfdf xmlns="http://ns.adobe.com/xfdf/"><fields>
              <field name="fixed"><value>changed</value></field>
              <field name="short"><value>four</value></field>
              <field name="colour"><value>Blue</value></field>
              <field name="nobody"><value>x</value></field>
              <field name="blank"><value></value></field>
              <field name="person"><field name="name"><value>Ada</value></field></field>
            </fields></xfdf>
            """);

        var result = FormImport.Apply(target, file);

        result.Filled.Should().Be(1);
        result.Changes.Should().ContainSingle().Which.FullName.Should().Be("person.name");
        result.Problems.Should().HaveCount(4);
        result.Problems[0].Should().Contain("'nobody'").And.NotContain("blank");
        Field(target, "fixed").Value.Should().Be("kept");
        Field(target, "short").Value.Should().BeNullOrEmpty();
        Field(target, "colour").Value.Should().BeNullOrEmpty();
    }

    [Fact]
    public void APasswordField_IsNotExported()
    {
        using var document = Form();
        document.AddTextField(1, Box, "pin", "1234").RawDictionary.SetInt("Ff", 0x2000);

        using var file = FormsDataExport.FormValues(document, "a.pdf");

        file.Fields.Should().NotContain(f => f.FullName == "pin");
        Encoding.Latin1.GetString(FdfFormat.Write(file)).Should().NotContain("1234");
        file.Notes.Should().ContainSingle().Which.Should().Contain("password");
    }

    private static PdfDocument Commented()
    {
        var document = PdfDocument.CreateNew();
        document.Pages.AddBlank();
        document.Pages.AddBlank();
        var note = document.AddTextAnnotation(1, new(50, 700, 70, 720), "First\rSecond — “line”", "Ada",
            popupRect: new(300, 600, 480, 700));
        document.AddReply(1, note, "Agreed", "Bo");
        document.SetReviewState(1, note, PdfReviewState.Accepted, "Bo");
        document.AddHighlightAnnotation(1, [new(50, 500, 200, 512), new(50, 480, 120, 492)], "both lines");
        document.AddUnderlineAnnotation(1, new PdfRectangle(50, 450, 200, 462));
        document.AddSquareAnnotation(2, new(50, 400, 100, 450), "box", borderWidth: 2, interiorRed: 0, interiorGreen: 1, interiorBlue: 0);
        document.AddArrowAnnotation(2, 50, 300, 200, 350);
        document.AddPolygonAnnotation(2, [(300, 300), (350, 300), (325, 350)]);
        document.AddInkAnnotation(2, [[(10, 10), (20, 30), (40, 15)], [(50, 10), (60, 30)]]);
        document.AddFreeTextAnnotation(2, new(50, 200, 250, 240), "Typed", quadding: PdfFreeTextQuadding.Centered);
        document.AddStampAnnotation(2, new(300, 100, 450, 150), "Approved");
        return document;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Comments_GoToAnotherCopyOfThePdf(bool xfdf)
    {
        using var reviewed = Commented();
        using var blank = PdfDocument.CreateNew();
        blank.Pages.AddBlank();
        blank.Pages.AddBlank();

        using var file = Through(FormsDataExport.Comments(reviewed, "a.pdf"), xfdf);
        var result = CommentImport.Apply(blank, file);
        result.Problems.Should().BeEmpty();
        result.Comments.Should().Be(10);

        using var saved = PdfDocument.Open(blank.SaveToBytes());
        for (var page = 1; page <= 2; page++)
        {
            // XFDF has eight bits for a colour.
            static string Bytes((double R, double G, double B)? c) => c is { } v ? $"{v.R * 255:F0} {v.G * 255:F0} {v.B * 255:F0}" : "";
            string Describe(PdfAnnotation a) =>
                $"{a.Subtype} {a.Rect.Left:F1} {a.Rect.Bottom:F1} {a.Rect.Right:F1} {a.Rect.Top:F1} {a.Contents?.ReplaceLineEndings("|")} "
                + $"{a.Author} {Bytes(a.Color)} {a.BorderWidth} {a.InteriorColor} {a.PopupRect} {a.IsReply} {a.Name} {a.Flags} "
                + $"{a.RawDictionary.GetDirectStringOrNull("State")} {string.Join(',', a.Vertices ?? [])} {a.InkStrokes?.Count}";
            saved.GetPage(page).GetAnnotations().Where(a => a.Subtype != PdfAnnotationSubtype.Popup).Select(Describe).Should()
                .Equal(reviewed.GetPage(page).GetAnnotations().Where(a => a.Subtype != PdfAnnotationSubtype.Popup).Select(Describe));
            saved.GetPage(page).GetAnnotations().Where(a => a.Subtype != PdfAnnotationSubtype.Popup)
                .Should().OnlyContain(a => a.HasAppearance, "every reader has to draw it the same");
        }
        var thread = PdfCommentInventory.Read(saved).Comments[0];
        thread.State.Should().Be(PdfReviewState.Accepted);
        thread.Replies.Should().ContainSingle().Which.Annotation.Contents.Should().Be("Agreed");
    }

    [Fact]
    public void Comments_AlreadyInThePdf_AreNotAddedTwice_AndAnImportCanBeTakenBack()
    {
        using var document = Commented();
        var before = document.GetPage(1).GetAnnotations().Count;
        using var file = Through(FormsDataExport.Comments(document, "a.pdf"), xfdf: true);

        var again = CommentImport.Apply(document, file);
        again.Added.Should().BeEmpty();
        again.AlreadyThere.Should().Be(10);

        document.GetPage(1).GetAnnotations()[0].RawDictionary.SetString("Contents", "Edited here");
        var changed = CommentImport.Apply(document, file);
        changed.Comments.Should().Be(1);
        changed.Problems.Should().ContainSingle().Which.Should().Contain("Both are kept");
        document.GetPage(1).GetAnnotations().Count.Should().Be(before + 2, "the note comes with its card");

        CommentImport.Remove(document, changed.Added);
        document.GetPage(1).GetAnnotations().Count.Should().Be(before);
        document.GetPage(1).GetAnnotations()[0].Contents.Should().Be("Edited here");
    }

    [Fact]
    public void RedactionMarksHiddenCommentsAndAttachedFiles_StayBehind()
    {
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank();
        document.AddSquareAnnotation(1, new(10, 10, 50, 50), "hidden").RawDictionary.SetInt("F", 2);
        document.AddSquareAnnotation(1, new(10, 10, 50, 50), "mark").RawDictionary.SetName("Subtype", "Redact");
        document.AddSquareAnnotation(1, new(10, 10, 50, 50), "file").RawDictionary.SetName("Subtype", "FileAttachment");

        using var file = FormsDataExport.Comments(document, "a.pdf");

        file.Annotations.Should().BeEmpty();
        file.Notes.Should().HaveCount(2);
    }

    /// <summary>Acrobat gives a reply's parent by name, puts the card in the list and compresses the look.</summary>
    [Fact]
    public void AcrobatComments_WithActionsAndLinks_BringOnlyTheComment()
    {
        using var file = Read("""
            %FDF-1.2
            1 0 obj
            <</FDF<</Annots[2 0 R 3 0 R 4 0 R 5 0 R]/F(http://example.com/x.pdf)/JavaScript<</After(app.alert\(1\))>>>>/Type/Catalog>>
            endobj
            2 0 obj
            <</Subtype/Text/Type/Annot/NM(a)/Page 0/Rect[10 700 30 720]/Contents(Look)/T(Ada)/Popup 3 0 R/A<</S/URI/URI(http://example.com)>>/AA<</E<</S/JavaScript/JS(x)>>>>/OC 6 0 R>>
            endobj
            3 0 obj
            <</Subtype/Popup/Type/Annot/Page 0/Parent 2 0 R/Rect[300 600 480 700]>>
            endobj
            4 0 obj
            <</Subtype/Text/Type/Annot/NM(b)/Page 0/Rect[10 700 30 720]/Contents(Yes)/IRT(a)>>
            endobj
            5 0 obj
            <</Subtype/Link/Type/Annot/Page 0/Rect[10 700 30 720]/A<</S/URI/URI(http://example.com)>>>>
            endobj
            trailer
            <</Root 1 0 R>>
            %%EOF
            """);
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank();

        var result = CommentImport.Apply(document, file);

        file.Notes.Should().ContainSingle().Which.Should().Contain("did not run");
        result.Comments.Should().Be(2);
        result.Problems.Should().ContainSingle().Which.Should().Contain("links");
        var note = PdfCommentInventory.Read(document).Comments.Should().ContainSingle().Subject;
        note.Annotation.PopupRect.Should().Be(new PdfRectangle(300, 600, 480, 700));
        note.Replies.Should().ContainSingle().Which.Annotation.Contents.Should().Be("Yes");
        var bytes = Encoding.Latin1.GetString(document.SaveToBytes());
        bytes.Should().NotContain("example.com").And.NotContain("JavaScript").And.NotContain("/AA");
    }

    [Fact]
    public void CommentsForAnotherPdf_AreReported()
    {
        using var file = Read("""
            <xfdf xmlns="http://ns.adobe.com/xfdf/"><annots>
              <square page="7" rect="1,2,30,40" name="far"/>
              <text page="0" rect="1,2,30,40" name="r" inreplyto="gone"><contents>Alone</contents></text>
              <text page="0" rect="1,2,30,40" name="s" inreplyto="gone" state="Accepted" statemodel="Review"/>
              <circle page="0" name="nowhere"/>
            </annots></xfdf>
            """);
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank();

        var result = CommentImport.Apply(document, file);

        result.Comments.Should().Be(1);
        result.Problems.Should().HaveCount(4);
        document.GetPage(1).GetAnnotations().Should().ContainSingle().Which.Contents.Should().Be("Alone");
    }

    public static TheoryData<string> Hostile => new()
    {
        "",
        "not a data file",
        "<html/>",
        "<!DOCTYPE xfdf [<!ENTITY e SYSTEM 'file:///etc/passwd'>]><xfdf><fields><field name='a'><value>&e;</value></field></fields></xfdf>",
        "<xfdf><fields>" + string.Concat(Enumerable.Repeat("<field name='a'>", 100_000)),
        "%FDF-1.2\n1 0 obj\n" + new string('[', 100_000),
        "%FDF-1.2\n" + string.Concat(Enumerable.Repeat("1 0 obj\n(never closed\n", 2000)),
        "%FDF-1.2\n1 0 obj\n<</FDF<</Fields[]>>>>\nendobj\ntrailer\n<</Root 1 0 R/Encrypt 2 0 R>>",
        "%FDF-1.2\n1 0 obj\n<</Fields[2 0 R]>>\nendobj\n",
        "%FDF-1.2\n1 0 obj\n<</FDF<</Fields[2 0 R]>>>>\nendobj\n2 0 obj\n<</T(a)/Kids[2 0 R]>>\nendobj\n",
    };

    [Theory]
    [MemberData(nameof(Hostile))]
    public void AFileThatIsDamagedOrHostile_IsRefusedCleanly(string text) =>
        FluentActions.Invoking(() => Read(text)).Should().Throw<FormsDataException>();

    [Fact]
    public void AnAppearanceThatNamesAFileOrNeverEnds_IsNotTaken()
    {
        var chain = new StringBuilder();
        for (var i = 10; i < 3000; i++)
            chain.Append(System.Globalization.CultureInfo.InvariantCulture, $"{i} 0 obj\n<</Next {i + 1} 0 R>>\nendobj\n");
        using var file = Read($"""
            %FDF-1.2
            1 0 obj
            <</FDF<</Annots[<</Subtype/Square/Page 0/NM(a)/Rect[10 10 90 90]/AP<</N 2 0 R>>>><</Subtype/Square/Page 0/NM(b)/Rect[10 10 90 90]/AP<</N 3 0 R>>>>]>>>>
            endobj
            2 0 obj
            <</Subtype/Form/BBox[0 0 80 80]/F(/etc/passwd)/Length 4>>
            stream
            q Q 
            endstream
            endobj
            3 0 obj
            <</Subtype/Form/BBox[0 0 80 80]/Resources 10 0 R/Length 4>>
            stream
            q Q 
            endstream
            endobj
            {chain}
            """);
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank();

        CommentImport.Apply(document, file).Comments.Should().Be(2);

        var bytes = Encoding.Latin1.GetString(document.SaveToBytes());
        bytes.Should().NotContain("passwd").And.NotContain("/Next");
        document.GetPage(1).GetAnnotations().Should().OnlyContain(a => a.HasAppearance);
    }
}
