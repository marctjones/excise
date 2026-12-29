using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Editing;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Text;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>
/// #2757: an edit keeps a PDF/A file valid, or takes back the claim. veraPDF agreed on 151 real invoices with a
/// text box, a note, marks, a stamp, page numbers and a redaction added (2026-12-25).
/// </summary>
public class PdfAUpkeepTests
{
    [Fact]
    public void ATextBox_HasItsFontInTheFile_AndTheTextStillReads()
    {
        using var document = Document("3");

        document.AddFreeTextAnnotation(1, new PdfRectangle(10, 10, 190, 60), "Grüße für 5 €");
        document.AddFreeTextAnnotation(1, new PdfRectangle(10, 80, 190, 120), "Again");

        using var saved = PdfDocument.Open(document.SaveToBytes());
        var fonts = saved.GetPage(1).GetAnnotations().Select(a => AppearanceFont(saved, a)).ToList();
        fonts.Should().OnlyContain(f => f.GetDirectNameOrNull("BaseFont") == "EXCISE+LiberationSans" && f.ContainsKey("FontDescriptor"));
        fonts.Select(f => f.GetOptional("FontDescriptor")!.ToString()).Distinct().Should().ContainSingle("the program is in the file once");
        Claims(saved).Should().BeTrue();
        Outputs(saved).Should().Be(1, "plain RGB needs an output intent, and the file had none");
    }

    [Fact]
    public void AFileThatIsNotPdfA_GetsTheUsualFont()
    {
        using var document = Document(null);

        var box = document.AddFreeTextAnnotation(1, new PdfRectangle(10, 10, 190, 60), "Text");
        document.GetPage(1).AddFont(PdfFont.Helvetica(10));

        AppearanceFont(document, box).GetDirectNameOrNull("BaseFont").Should().Be("Helvetica");
        Outputs(document).Should().Be(0);
    }

    [Fact]
    public void AFontAddedToAPageTwice_IsThereOnce()
    {
        using var document = Document("3");
        var page = document.GetPage(1);

        page.AddFont(PdfFont.Helvetica(10)).Should().Be(page.AddFont(PdfFont.Helvetica(12)));
        page.AddFont(PdfFont.HelveticaBold(12)).Should().NotBe(page.AddFont(PdfFont.Helvetica(12)));
    }

    [Fact]
    public void UnderAnOutputIntentForPrint_PlainRgbIsDefined()
    {
        using var document = Document("2", colors: 4);

        var line = document.AddUnderlineAnnotation(1, new PdfRectangle(10, 10, 100, 20));
        document.GetPage(1).RedactArea(new PdfRectangle(10, 100, 50, 120), new RedactionOptions());

        var appearance = Appearance(document, line);
        ((PdfDictionary)document.Resolve(appearance.GetOptional("Resources")!)).ResolveDictionary(document, "ColorSpace")!
            .ContainsKey("DefaultRGB").Should().BeTrue();
        document.GetPage(1).Resources!.ResolveDictionary(document, "ColorSpace")!.ContainsKey("DefaultRGB").Should().BeTrue();
        Outputs(document).Should().Be(1);
    }

    [Fact]
    public void BatesNumbersAndTypedText_GiveTheirColoursAnOutputIntent()
    {
        using var numbered = Document("3");
        new BatesNumberingService().ApplyBatesNumbers(numbered, new BatesOptions());
        using var typed = Document("3");
        PdfTypewriterTextApplier.Apply(typed,
            PdfTypewriterTextOperation.Create(1, new PdfRectangle(10, 10, 190, 60), "Typed"));

        Outputs(numbered).Should().Be(1);
        Outputs(typed).Should().Be(1);
        Claims(numbered).Should().BeTrue();
    }

    [Fact]
    public void PdfA1_AllowsNoTransparency_SoAHighlightCostsTheClaim()
    {
        using var highlighted = Document("1");
        using var underlined = Document("1");

        highlighted.AddHighlightAnnotation(1, new PdfRectangle(10, 10, 100, 20));
        underlined.AddUnderlineAnnotation(1, new PdfRectangle(10, 10, 100, 20));

        Claims(highlighted).Should().BeFalse();
        Claims(underlined).Should().BeTrue();
    }

    [Fact]
    public void AStandardFontWithoutASubstitute_CostsTheClaim()
    {
        using var document = Document("2");

        document.GetPage(1).AddFont(new PdfFont("F1", PdfFont.StandardFonts.ZapfDingbats, 10));

        Claims(document).Should().BeFalse();
    }

    private static PdfDocument Document(string? part, int? colors = null)
    {
        var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(200, 200);
        if (part != null)
        {
            var packet = "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'>"
                + $"<rdf:Description rdf:about='' xmlns:pdfaid='http://www.aiim.org/pdfa/ns/id/' pdfaid:part='{part}' pdfaid:conformance='B'/></rdf:RDF></x:xmpmeta>";
            document.Catalog["Metadata"] = document.AddIndirectObject(new PdfStream(new PdfDictionary(), Encoding.UTF8.GetBytes(packet)));
        }
        if (colors is { } n)
        {
            var profile = new PdfDictionary();
            profile.SetInt("N", n);
            var intent = new PdfDictionary { ["DestOutputProfile"] = document.AddIndirectObject(new PdfStream(profile, [0])) };
            document.Catalog["OutputIntents"] = new PdfArray { (PdfObject)intent };
        }
        return document;
    }

    private static bool Claims(PdfDocument document) => PdfAIdentityXmp.TryRead(document) != null;

    private static int Outputs(PdfDocument document) => (document.Catalog.GetOptional("OutputIntents") as PdfArray)?.Count ?? 0;

    private static PdfStream Appearance(PdfDocument document, PdfAnnotation annotation) =>
        (PdfStream)document.Resolve(annotation.RawDictionary.ResolveDictionary(document, "AP")!.GetOptional("N")!);

    private static PdfDictionary AppearanceFont(PdfDocument document, PdfAnnotation annotation) =>
        (PdfDictionary)document.Resolve(((PdfDictionary)document.Resolve(Appearance(document, annotation).GetOptional("Resources")!))
            .ResolveDictionary(document, "Font")!.GetOptional("Helv")!);
}
