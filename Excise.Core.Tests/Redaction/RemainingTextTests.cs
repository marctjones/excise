using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.Core.Primitives;
using Xunit;

namespace Excise.Core.Tests.Redaction;

/// <summary>
/// #2891: what redaction leaves of a comment, a title, a bookmark, a page label or a form option keeps its
/// other characters. A no-break space came back as a euro sign.
/// </summary>
public class RemainingTextTests
{
    private const string Term = "KESTREL";
    private const string Nbsp = "\u00A0";

    // The same text in the file, as UTF-16.
    private static readonly string Written =
        "<FEFF" + Convert.ToHexString(System.Text.Encoding.BigEndianUnicode.GetBytes($"{Term} owes 10{Nbsp}000")) + ">";

    [Fact]
    public void ANoBreakSpaceBesideARemovedTerm_Stays()
    {
        var pdf = RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R /Outlines 5 0 R /PageLabels << /Nums [0 << /P " + Written + " >>] >> "
                + "/AcroForm << /Fields [8 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Annots [7 0 R 8 0 R] >>",
            RawPdf.Stream(""),
            "<< /Type /Outlines /First 6 0 R /Last 6 0 R /Count 1 >>",
            $"<< /Title {Written} /Parent 5 0 R /Dest [3 0 R /Fit] >>",
            $"<< /Type /Annot /Subtype /Text /Rect [10 10 30 30] /Contents {Written} >>",
            $"<< /Type /Annot /Subtype /Widget /FT /Ch /T (Party) /Opt [{Written}] /Rect [72 500 300 520] >>",
            $"<< /Title {Written} >>",
        ], trailer: "/Info 9 0 R");
        SavedPdfLeakScanner.FindTerm(pdf, Term).Should().NotBeEmpty();

        using var document = PdfDocument.Open(pdf);
        PdfDocumentSanitizer.ScrubTerms(document, [Term], caseSensitive: false, RedactionCarriers.All, CarrierScrubPolicy.Default);
        var saved = document.SaveToBytes();

        SavedPdfLeakScanner.FindTerm(saved, Term).Should().BeEmpty();
        using var reopened = PdfDocument.Open(saved);
        var left = $"owes 10{Nbsp}000";
        reopened.Info!.GetDirectString("Title").Should().EndWith(left);
        reopened.GetPageLabel(1).Should().Contain(left);
        ((PdfDictionary)reopened.Resolve(((PdfDictionary)reopened.Resolve(reopened.Catalog["Outlines"]))["First"])).GetDirectString("Title").Should().EndWith(left);
        reopened.GetPage(1).GetAnnotations().Select(a => a.Contents).Should().Contain(c => c != null && c.EndsWith(left));
        reopened.GetAcroForm()!.Fields.Single().Options!.Single().Should().EndWith(left);
    }

    [Fact]
    public void ALinkWithBytesPastAscii_KeepsThem()
    {
        // In UTF-8, as many programs write it: the no-break space is C2 A0.
        using var document = PdfDocument.Open(RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Annots [4 0 R] >>",
            "<< /Type /Annot /Subtype /Link /Rect [10 10 30 30] /A 5 0 R >>",
            $"<< /S /URI /URI (https://example.com/{Term}/a\u00C2\u00A0b) >>",
        ]));

        document.RedactText(Term, RedactionOptions.ForProfile(RedactionProfile.Standard) with
        {
            CarrierPolicy = CarrierScrubPolicy.Default.With(RedactionCarriers.ActionUris, CarrierScrubMode.Strip),
        });

        using var reopened = PdfDocument.Open(document.SaveToBytes());
        var link = reopened.GetPage(1).GetAnnotations().Single().RawDictionary;
        ((PdfString)((PdfDictionary)reopened.Resolve(link["A"]))["URI"]).Bytes.Should()
            .EndWith([(byte)'a', 0xC2, 0xA0, (byte)'b']);
    }
}
