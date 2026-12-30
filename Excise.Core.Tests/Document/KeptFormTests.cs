using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>
/// #2889: a document keeps the form it read, for every page that asks, until something the form was read
/// from is written to, by whatever route.
/// </summary>
public class KeptFormTests
{
    [Fact]
    public void ReadingEveryPage_ReadsTheFormOnce()
    {
        using var document = PdfDocument.Open(TwoPageForm());
        var form = document.GetAcroForm();

        foreach (var page in document.GetPages())
        {
            page.GetFormFields().Should().NotBeEmpty();
            page.Text.Should().NotBeEmpty();
        }

        document.GetAcroForm().Should().BeSameAs(form);
    }

    public static TheoryData<string> Changes => [.. ChangesByName.Keys];

    private static readonly Dictionary<string, Action<PdfDocument>> ChangesByName = new()
    {
        ["the name of a field"] = d => Object(d, 7).SetString("T", "Renamed"),
        ["the flags on the parent"] = d => Object(d, 9).SetInt("Ff", 3),
        ["a number inside a box"] = d => ((PdfArray)Object(d, 7)["Rect"])[0] = new PdfInteger(90),
        ["a choice inside the list"] = d => ((PdfArray)((PdfArray)Object(d, 10)["Opt"])[1])[1] = new PdfString("Changed"),
        ["a list of children"] = d => ((PdfArray)Object(d, 9)["Kids"]).RemoveAt(1),
        ["the list of fields"] = d => ((PdfArray)Object(d, 6)["Fields"]).RemoveAt(0),
        ["the comments of a page"] = d => ((PdfArray)Object(d, 4)["Annots"]).RemoveAt(0),
        ["the state names of a button"] = d => Object(d, 13).SetInt("New", 1),
        ["a comment that becomes a field"] = d => Object(d, 14).SetName("Subtype", "Widget"),
        ["another object under the same number"] = d => d.ReplaceIndirectObject(7, new PdfDictionary
        {
            ["Type"] = new PdfName("Annot"), ["Subtype"] = new PdfName("Widget"), ["FT"] = new PdfName("Tx"),
            ["T"] = new PdfString("Other"), ["Rect"] = PdfArray.FromRectangle(1, 2, 3, 4),
        }),
        ["another form"] = d => d.Catalog["AcroForm"] = new PdfDictionary { ["Fields"] = new PdfArray(new PdfReference(7, 0)) },
        ["no form"] = d => d.Catalog.Remove("AcroForm"),
        ["a removed page"] = d => d.Pages.RemoveAt(0),
        ["a value"] = d => d.GetAcroForm()!.FindField("Name")!.SetValue("Changed"),
        ["a new field"] = d => d.AddTextField(1, new PdfRectangle(10, 10, 100, 30), "Added"),
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public void AfterAChange_TheFormIsReadAgain(string change)
    {
        using var document = PdfDocument.Open(TwoPageForm());
        var before = document.GetAcroForm();

        ChangesByName[change](document);

        var after = document.GetAcroForm();
        after.Should().NotBeSameAs(before);
        if (document.Catalog.GetOptional("AcroForm") is { } entry)
        {
            Describe(after!).Should().Be(Describe(PdfAcroFormParser.Parse(document, (PdfDictionary)document.Resolve(entry))));
        }
        else
        {
            after.Should().BeNull();
        }
    }

    [Fact]
    public void AFilledField_ShowsItsNewValueInThePageText()
    {
        using var document = PdfDocument.Open(TwoPageForm());
        document.GetPage(1).GetFormFields()[0].Value.Should().Be("Alice");

        document.GetAcroForm()!.FindField("Name")!.SetValue("Beatrice");

        document.GetPage(1).Text.Should().Contain("Beatrice").And.NotContain("Alice");
    }

    private static PdfDictionary Object(PdfDocument document, int number) => (PdfDictionary)document.GetObject(number);

    private static string Describe(PdfAcroForm form) => string.Join('\n', form.Fields.Select(f =>
        $"{f.FullName}|{f.FieldType}|{f.Flags}|{f.Value}|{f.Rect}|{f.PageNumber}|{string.Join(',', f.Options ?? [])}|"
        + string.Join(',', f.Widgets.Select(w => $"{w.Rect} {w.PageNumber} {w.ExportValue}"))));

    private static byte[] TwoPageForm() => RawPdf.FromObjects([
        "<< /Type /Catalog /Pages 2 0 R /AcroForm 6 0 R >>",
        "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 8 0 R >> >> "
            + "/Contents 5 0 R /Annots [7 0 R 11 0 R] >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 8 0 R >> >> "
            + "/Contents 5 0 R /Annots [12 0 R 10 0 R 14 0 R] >>",
        RawPdf.Stream(RawPdf.ShowText("Page text")),
        "<< /Fields [7 0 R 9 0 R 10 0 R] /DR << /Font << /F1 8 0 R >> >> /DA (/F1 10 Tf 0 g) >>",
        "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Name) /V (Alice) /Rect [72 600 300 620] >>",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        "<< /FT /Btn /Ff 0 /T (Agree) /Kids [11 0 R 12 0 R] >>",
        "<< /Type /Annot /Subtype /Widget /FT /Ch /T (Country) /Opt [[(us) (United States)] [(fr) (France)]] "
            + "/Rect [72 500 300 520] >>",
        "<< /Type /Annot /Subtype /Widget /Parent 9 0 R /Rect [72 400 92 420] /AP << /N 13 0 R >> >>",
        "<< /Type /Annot /Subtype /Widget /Parent 9 0 R /Rect [72 400 92 420] /AP << /N 13 0 R >> >>",
        "<< /Yes << >> /Off << >> >>",
        "<< /Type /Annot /Subtype /Text /Contents (Note) /Rect [10 10 20 20] >>",
    ]);
}
