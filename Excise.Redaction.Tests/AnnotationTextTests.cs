using AwesomeAssertions;
using Excise.Core.Document;
using Excise.HiddenContent;
using Excise.Objects.Primitives;
using Excise.Redaction.Carriers;
using Excise.Redaction.Removals;
using Excise.TestSupport;
using Xunit;

namespace Excise.Redaction.Tests;

/// <summary>Every caller reads the same entries of a comment (#2897).</summary>
public class AnnotationTextTests
{
    [Fact]
    public void TheTextOfARedactMark_IsCountedAsAPlaceTheTermIs()
    {
        using var document = With("/Subtype /Redact /OverlayText (Smith)");

        CarrierMentions.Find(document, "Smith", RedactionOptions.Default).Comments.Should().Be(1);
    }

    [Fact]
    public void AHiddenRedactMark_LosesAllItsText()
    {
        using var document = With("/Subtype /Redact /F 2 /Contents (a) /OverlayText (b) /T (c)");

        HiddenAnnotationRemover.RemoveHiddenAnnotationText(document, keepAttachments: false, []).Scrubbed.Should().Be(1);
        AnnotationText.Keys.Should().NotContain(key => Only(document).GetOptional(key) != null);
    }

    [Fact]
    public void AHiddenFormField_KeepsItsName()
    {
        using var document = With("/Subtype /Widget /FT /Tx /F 2 /Contents (a) /T (Name)");

        HiddenAnnotationRemover.RemoveHiddenAnnotationText(document, keepAttachments: false, []).Scrubbed.Should().Be(1);
        Only(document).GetOptional("Contents").Should().BeNull();
        Only(document).GetDirectStringOrNull("T").Should().Be("Name");
    }

    private static PdfDocument With(string annotation)
    {
        var pdf = new RawPdf();
        pdf.Set(3, RawPdf.Page("/Annots [7 0 R]"));
        pdf.Set(7, $"<< /Type /Annot /Rect [10 10 90 40] {annotation} >>");
        return PdfDocument.Open(pdf.Build());
    }

    private static PdfDictionary Only(PdfDocument document) => RedactionObjectGraph.Annotations(document).Single();
}
