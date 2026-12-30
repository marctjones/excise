using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>The rules of a form's field tree, which every reader and writer of a form shares.</summary>
public class FieldTreeTests
{
    [Theory]
    [InlineData("<< /FT /Sig /T (F) >>", "5", "a field without kids is its own box")]
    [InlineData("<< /FT /Sig /T (F) /Subtype /Widget >>", "5", "one dictionary for field and box")]
    [InlineData("<< /FT /Sig /T (F) /Kids [6 0 R 7 0 R] >>", "6 7", "two boxes")]
    [InlineData("<< /FT /Sig /T (F) /Subtype /Widget /Kids [6 0 R] >>", "5 6", "a box with another below it")]
    [InlineData("<< /FT /Sig /T (F) /Kids [6 0 R 8 0 R] >>", "6", "a kid with a name is a field of its own")]
    [InlineData("<< /FT /Sig /T (F) /Kids 9 0 R >>", "6", "a list kept as an object")]
    public void Boxes_AreTheFieldItselfAndItsKidsWithoutAName(string field, string boxes, string because)
    {
        using var document = Form(field);

        FieldTree.Boxes(document.Resolve, (PdfDictionary)document.GetObject(5)).Select(b => b.ObjectNumber!.Value)
            .Should().Equal(boxes.Split(' ').Select(int.Parse), because);
    }

    [Fact]
    public void ABoxBelowABox_BelongsToTheParsedField()
    {
        using var document = Form("<< /FT /Tx /T (F) /V (text) /Subtype /Widget /Rect [0 0 9 9] /Kids [6 0 R] >>");

        document.GetAcroForm()!.Fields.Single().Widgets.Select(w => w.Rect.Right).Should().Equal(9, 50);
    }

    [Fact]
    public void AFieldThirtyLevelsDown_TakesItsTypeFlagsAndFontFromTheTop()
    {
        // The parser looked 16 levels up, so this field had a type for signing and none in the form.
        const int levels = 30;
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Annots [{levels + 4} 0 R] >>",
            "<< /T (L) /FT /Tx /Ff 4096 /DA (/Helv 11 Tf 0 g) /MaxLen 7 /Kids [5 0 R] >>",
        };
        for (var number = 5; number < levels + 4; number++)
            objects.Add($"<< /T (L) /Parent {number - 1} 0 R /Kids [{number + 1} 0 R] >>");
        objects.Add($"<< /T (Last) /Parent {levels + 3} 0 R /Subtype /Widget /Rect [0 0 9 9] >>");
        using var document = PdfDocument.Open(RawPdf.FromObjects(objects));

        var field = document.GetAcroForm()!.Fields.Single();

        field.FieldType.Should().Be(PdfFieldType.Text);
        field.IsMultiline.Should().BeTrue();
        field.DefaultAppearanceFontSize.Should().Be(11);
    }

    [Fact]
    public void FieldsThatNameEachOtherAsParent_AreReadOnceEach()
    {
        using var document = Form("<< /T (F) /Parent 6 0 R >>");

        FieldTree.SelfAndAbove(document.Resolve, (PdfDictionary)document.GetObject(6)).Should().HaveCount(2);
        FieldTree.TypeOf(document.Resolve, (PdfDictionary)document.GetObject(6)).Should().BeNull();
    }

    [Fact]
    public void Walk_ReachesFieldsAtAnyDepth_AndEachOnce()
    {
        // A redaction has to clear the names of all of them. The last field lists the first one again.
        const int levels = 3000;
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [3 0 R] >> >>",
            "<< /Type /Pages /Kids [] /Count 0 >>",
        };
        for (var number = 3; number < levels + 2; number++)
            objects.Add($"<< /T (L) /Kids [{number + 1} 0 R] >>");
        objects.Add("<< /T (Last) /Kids [3 0 R] >>");
        using var document = PdfDocument.Open(RawPdf.FromObjects(objects));

        var fields = FieldTree.Walk(document).ToList();

        fields.Should().HaveCount(levels);
        fields[^1].PartialName.Should().Be("Last");
        fields[2].FullName.Should().Be("L.L.L");
        fields[^1].FullName.Length.Should().BeLessThan(200, "the name must not grow with every level");
    }

    [Fact]
    public void Walk_GivesParentsBeforeKids_InTheOrderOfTheFile()
    {
        using var document = Form("<< /T (F) /Kids [8 0 R 6 0 R << /T (Inline) >>] >>");

        FieldTree.Walk(document).Select(node => node.FullName).Should().Equal("F", "F.Own", "F", "F.Inline");
    }

    [Fact]
    public void Lists_KnowTheObjectTheyAreWrittenIn()
    {
        using var document = Form("<< /T (F) /Kids [<< /T (Inline) /Kids [6 0 R] >> << /T (List) /Kids 9 0 R >>] >>");

        FieldTree.Lists(document, "Fields").Select(list => list.Owner).Should().Equal(1, 5, 5, 9);
    }

    private static PdfDocument Form(string field) => PdfDocument.Open(RawPdf.FromObjects([
        "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R] >> >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Annots [5 0 R 6 0 R] >>",
        RawPdf.Stream(""),
        field,
        "<< /Subtype /Widget /Parent 5 0 R /Rect [10 10 50 50] >>",
        "<< /Subtype /Widget /Parent 5 0 R /Rect [60 10 90 50] >>",
        "<< /Subtype /Widget /Parent 5 0 R /T (Own) /Rect [60 10 90 50] >>",
        "[6 0 R]",
    ]));
}
