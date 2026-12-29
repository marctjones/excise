using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>Numbers, names, strings and booleans that a file stores as objects of their own (ISO 32000-2 §7.3.10, #2910).</summary>
public class SeparateValuesTests
{
    [Fact]
    public void EachKindOfValue_IsReadThroughItsReference()
    {
        using var document = PdfDocument.Open(Pdf("", "2.5", "/A", "(text)", "true", "null"));
        var separate = new PdfDictionary();
        foreach (var (key, number) in new[] { ("Number", 10), ("Name", 11), ("String", 12), ("Bool", 13), ("Null", 14), ("Missing", 99) })
            separate[key] = new PdfReference(number, 0);

        Assert.Equal(2.5, separate.ResolveNumber(document, "Number", 7));
        Assert.Equal(2, separate.ResolveInt(document, "Number", 7));
        Assert.Equal("A", separate.ResolveName(document, "Name"));
        Assert.Equal("text", separate.ResolveString(document, "String"));
        Assert.True(separate.ResolveBool(document, "Bool"));
        // Nothing, or another kind of value: the default.
        foreach (var key in new[] { "Null", "Missing", "Absent", "Name" })
        {
            Assert.Equal(7, separate.ResolveNumber(document, key, 7));
            Assert.Equal(7, separate.ResolveInt(document, key, 7));
            Assert.Null(separate.ResolveString(document, key));
            Assert.True(separate.ResolveBool(document, key, true));
        }
        Assert.Null(separate.ResolveName(document, "Number"));
        // Without a document only a value written in place is known.
        Assert.Null(separate.ResolveName((PdfDocument?)null, "Name"));
    }

    [Fact]
    public void AFormField_IsReadTheSame()
    {
        using var document = PdfDocument.Open(Pdf(
            "/Annots [20 0 R] ", "10", "60", "/Widget", "/Ch", "(Colour)", "(Red)", "(Blue)", "4", "131072"));

        var field = Assert.Single(document.GetAcroForm()!.Fields);

        Assert.Equal("Colour", field.FullName);
        Assert.Equal(PdfFieldType.Choice, field.FieldType);
        Assert.Equal("Red", field.Value);
        Assert.Equal(["Red", "Blue"], field.Options);
        Assert.Equal(new PdfRectangle(10, 10, 60, 60), field.Rect);
    }

    [Fact]
    public void RedactingAnArea_RemovesACommentThere_WhenItsPlaceIsStoredSeparately()
    {
        var pdf = Pdf("/Annots [15 0 R] ", "10", "60", "/Text", "(Secretword)", "4",
            "<< /Type /Annot /Subtype 12 0 R /Rect [10 0 R 10 0 R 11 0 R 11 0 R] /Contents 13 0 R /F 14 0 R >>");
        using var document = PdfDocument.Open(pdf);

        document.GetPage(1).RedactArea(new PdfRectangle(0, 0, 80, 80), RedactionOptions.Default);

        Assert.Empty(document.GetPage(1).GetAnnotations());
        Assert.Empty(SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "Secretword"));
    }

    /// <summary>A page with these entries; <paramref name="values"/> are the objects from 10 on, 20 is a list field made of them.</summary>
    private static byte[] Pdf(string page, params string[] values)
    {
        var bodies = new List<string>
        {
            $"<< /Type /Catalog /Pages 2 0 R {(page.Contains("20 0 R", StringComparison.Ordinal) ? "/AcroForm << /Fields [20 0 R] >>" : "")} >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R {page}>>",
            RawPdf.Stream(""),
        };
        while (bodies.Count < 9)
            bodies.Add("null");
        bodies.AddRange(values);
        while (bodies.Count < 19)
            bodies.Add("null");
        bodies.Add("<< /Type /Annot /Subtype 12 0 R /FT 13 0 R /T 14 0 R /V 15 0 R /Opt [15 0 R 16 0 R] /F 17 0 R /Ff 18 0 R /Rect [10 0 R 10 0 R 11 0 R 11 0 R] >>");
        return RawPdf.FromObjects(bodies);
    }
}
