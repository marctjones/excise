using AwesomeAssertions;
using Excise.Annotations;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Redaction.Removals;
using Excise.TestSupport;
using Xunit;

namespace Excise.Redaction.Tests;

/// <summary>Taking comments off a page also drops the text that was read from them (#2909).</summary>
public class PageAnnotationsTests
{
    [Fact]
    public void Markup() => AssertTheTextGoes(
        document => MaximumInteractiveRemover.RemoveAnnotations(document, true, true, false, []).Markup);

    [Fact]
    public void HiddenComments() => AssertTheTextGoes(
        document =>
        {
            // Hidden only now, so that the page's text was read while it was shown.
            RedactionObjectGraph.Annotations(document).Single()["F"] = new PdfInteger(2);
            return HiddenAnnotationRemover.RemoveHiddenAnnotationText(document, false, []).Dropped;
        });

    [Fact]
    public void Remove_KeepsTheOthers_AndEntriesItCannotRead()
    {
        using var document = With("[7 0 R 99 0 R 8 0 R]");
        var page = document.GetPage(1);

        PageAnnotations.Remove(document, page, a => a.GetDirectNameOrNull("Subtype") == "FreeText").Should().ContainSingle();

        page.Dictionary["Annots"].Should().BeOfType<PdfArray>().Which.Count.Should().Be(2);
    }

    private static void AssertTheTextGoes(Func<PdfDocument, int> remove)
    {
        using var document = With("[7 0 R]");
        document.GetPage(1).Text.Should().Contain("SECRETNAME", "control: a text box is text of the page");

        remove(document).Should().Be(1);

        document.GetPage(1).Text.Should().NotContain("SECRETNAME").And.Contain("Ordinary");
    }

    private static PdfDocument With(string annotations)
    {
        var pdf = new RawPdf();
        pdf.Set(3, RawPdf.Page($"/Annots {annotations}"));
        pdf.Set(7, "<< /Type /Annot /Subtype /FreeText /Rect [72 400 300 440] /DA (/Helv 12 Tf 0 g) /Contents (SECRETNAME) >>");
        pdf.Set(8, "<< /Type /Annot /Subtype /Link /Rect [72 300 300 340] >>");
        return PdfDocument.Open(pdf.Build());
    }
}
