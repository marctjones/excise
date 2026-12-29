using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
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
