using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Tests.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>A flattened form shows what was on screen: all of it, in its place, and nothing the form kept hidden.</summary>
public class AcroFormFlattenerAppearanceTests
{
    private const string Rect = "72 600 300 620";

    private static string Field(string value, string extra = "", string rect = Rect, string da = "/Helv 10 Tf 0 g") =>
        $"<</Type/Annot/Subtype/Widget/FT/Tx/T(field)/V({value})/DA({da})/Rect[{rect}]/P 3 0 R {extra}>>";

    /// <summary>One page with <paramref name="field"/> (object 6), its /Kids and other objects from 7 on.</summary>
    private static PdfDocument Form(string field, string[]? more = null, string annots = "6 0 R", bool withFont = true) =>
        PdfDocument.Open(MarksOnOneLineTests.PdfOf(
        [
            "<</Type/Catalog/Pages 2 0 R/AcroForm<</Fields[6 0 R]" + (withFont ? "/DR<</Font<</Helv 5 0 R>>>>" : "") + ">>>>",
            "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            $"<</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/Resources<<>>/Contents 4 0 R/Annots[{annots}]>>",
            "<</Length 0>>\nstream\n\nendstream",
            "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
            field,
            .. more ?? [],
        ]));

    private static List<Excise.Core.Graphics.Letter> LettersOf(PdfDocument document) =>
        document.GetPage(1).Letters.Where(l => !string.IsNullOrWhiteSpace(l.Value)).ToList();

    private static string TextOf(PdfDocument document) => string.Concat(LettersOf(document).Select(l => l.Value));

    [Theory]
    [InlineData("/F 2")]                    // Hidden
    [InlineData("/F 32")]                   // NoView
    [InlineData("/F 2/AP<</N 7 0 R>>")]
    public void AHiddenField_IsNotDrawn_AndItsValueLeavesTheFile(string extra)
    {
        const string drawing = "BT /Helv 10 Tf 2 5 Td (HIDDENVALUE) Tj ET";
        using var document = Form(Field("HIDDENVALUE", extra),
            [$"<</Type/XObject/Subtype/Form/BBox[0 0 228 20]/Resources<</Font<</Helv 5 0 R>>>>/Length {drawing.Length}>>\nstream\n{drawing}\nendstream"]);
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "HIDDENVALUE").Should().NotBeEmpty();

        document.FlattenAcroForm();

        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "HIDDENVALUE").Should().BeEmpty();
        document.GetPage(1).GetAnnotations().Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APassword_ShowsAsAsterisks(bool withFont)
    {
        using var document = Form(Field("SECRETPASS", "/Ff 8192"), withFont: withFont);

        document.FlattenAcroForm();

        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "SECRETPASS").Should().BeEmpty();
        TextOf(document).Should().Be("**********");
    }

    /// <summary>A tagged file's structure tree still names the widget, so the widget is still in the copy.</summary>
    [Theory]
    [InlineData("/F 2/DV(KEPTVALUE)/RV(KEPTVALUE)")]
    [InlineData("/Ff 8192")]
    public void AWidgetTheStructureTreeNames_KeepsNoValue(string extra)
    {
        using var document = Form(Field("KEPTVALUE", extra));
        var reference = new PdfDictionary { ["Type"] = new PdfName("OBJR"), ["Obj"] = new PdfReference(6, 0) };
        var tree = new PdfDictionary { ["Type"] = new PdfName("StructTreeRoot"), ["K"] = reference };
        document.Catalog["StructTreeRoot"] = tree;

        document.FlattenAcroForm();

        var saved = document.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, "KEPTVALUE").Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(saved, "Widget").Should().NotBeEmpty("the tree still names the widget");
    }

    [Fact]
    public void MaximumRedaction_DrawsNoHiddenValueOrPassword()
    {
        using var document = Form(Field("SECRETPASS", "/Ff 8192"));
        document.RedactText("OTHERWORD", RedactionOptions.Maximum);
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "SECRETPASS").Should().BeEmpty();

        using var hidden = Form(Field("HIDDENVALUE", "/F 2"));
        hidden.RedactText("OTHERWORD", RedactionOptions.Maximum);
        SavedPdfLeakScanner.FindTerm(hidden.SaveToBytes(), "HIDDENVALUE").Should().BeEmpty();
    }

    /// <summary>The flattened value is still text redaction can reach.</summary>
    [Fact]
    public void MaximumRedaction_OfAFlattenedAnswer_RemovesIt()
    {
        using var document = Form(Field("KEEPME SECRETS"));
        document.FlattenAcroForm();
        TextOf(document).Should().Be("KEEPMESECRETS");

        document.RedactText("SECRETS", RedactionOptions.Maximum);

        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "SECRETS").Should().BeEmpty();
        TextOf(document).Should().Contain("KEEPME");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryLineOfALongAnswer_IsInsideTheBox(bool withFont)
    {
        var value = string.Join("\\n", Enumerable.Range(1, 8).Select(i => $"multi{i}"));
        using var document = Form(Field(value, "/Ff 4096", "72 600 300 650"), withFont: withFont);

        document.FlattenAcroForm();

        TextOf(document).Should().Be(string.Concat(Enumerable.Range(1, 8).Select(i => $"multi{i}")));
        LettersOf(document).Should().OnlyContain(l => l.StartY >= 600 && l.StartY <= 650);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALongSingleLine_IsInsideTheBox(bool withFont)
    {
        using var document = Form(Field("a long answer that does not fit in this small box", rect: "72 600 172 620"), withFont: withFont);

        document.FlattenAcroForm();

        LettersOf(document).Should().OnlyContain(l => l.StartX >= 72 && l.GlyphRectangle.Right <= 173 && l.StartY >= 600);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARightAlignedAnswer_EndsAtTheRight(bool withFont)
    {
        using var document = Form(Field("RIGHT", "/Q 2"), withFont: withFont);

        document.FlattenAcroForm();

        LettersOf(document).Max(l => l.GlyphRectangle.Right).Should().BeInRange(294, 300);
    }

    [Fact]
    public void AFieldShownTwice_IsDrawnTwice()
    {
        using var document = Form("<</FT/Tx/T(twice)/V(TWICE)/DA(/Helv 10 Tf 0 g)/Kids[7 0 R 8 0 R]>>",
            [
                "<</Type/Annot/Subtype/Widget/Parent 6 0 R/Rect[72 500 300 520]/P 3 0 R>>",
                "<</Type/Annot/Subtype/Widget/Parent 6 0 R/Rect[72 450 300 470]/P 3 0 R>>",
            ], annots: "7 0 R 8 0 R");

        document.FlattenAcroForm();

        TextOf(document).Should().Be("TWICETWICE");
        LettersOf(document).Select(l => l.StartY > 490).Distinct().Should().HaveCount(2);
        document.GetPage(1).GetAnnotations().Should().BeEmpty();
    }

    /// <summary>The appearance in the file is what was on screen, so it is what is drawn.</summary>
    [Fact]
    public void AnAppearanceInTheFile_IsKept()
    {
        const string drawing = "BT /Helv 10 Tf 2 5 Td (1,234.50) Tj ET";
        using var document = Form(Field("1234.5", "/AP<</N 7 0 R>>"),
            [$"<</BBox[0 0 228 20]/Length {drawing.Length}>>\nstream\n{drawing}\nendstream"]);

        document.FlattenAcroForm();

        using var saved = PdfDocument.Open(document.SaveToBytes());
        TextOf(saved).Should().Be("1,234.50");
    }

    [Theory]
    [InlineData("/V/Off", false)]
    [InlineData("/V/Yes", true)]
    [InlineData("/V/Yes/AS/Yes", true)]
    [InlineData("/V/Off/AS/Off", false)]
    public void ACheckBox_IsDrawnInItsState(string state, bool isTicked)
    {
        const string tick = "BT /Helv 10 Tf 2 2 Td (4) Tj ET";
        using var document = Form(
            $"<</Type/Annot/Subtype/Widget/FT/Btn/T(agree)/Rect[72 600 86 614]/P 3 0 R/AP<</N<</Yes 7 0 R>>>>{state}>>",
            [$"<</Type/XObject/Subtype/Form/BBox[0 0 14 14]/Resources<</Font<</Helv 5 0 R>>>>/Length {tick.Length}>>\nstream\n{tick}\nendstream"]);

        document.FlattenAcroForm();

        TextOf(document).Should().Be(isTicked ? "4" : "");
    }
}
