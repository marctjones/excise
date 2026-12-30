using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>#2966: a choice whose options are [export, display] pairs stores the export value (ISO 32000-2 §12.7.5.4).</summary>
public class ChoiceStoredValueTests
{
    private const int Combo = 1 << 17;
    private const int Edit = 1 << 18;
    private const string Pairs = "[(1) (First)] [(2) (Second)]";

    [Theory]
    [InlineData("Second")]
    [InlineData("2")]
    public void TheStoredValueIsWritten_WhicheverIsGiven_AndThePageShowsTheWords(string given)
    {
        using var document = Form(Pairs, Combo);

        Field(document).Fill(given);

        using var saved = PdfDocument.Open(document.SaveToBytes());
        Field(saved).Value.Should().Be("2");
        saved.GetPage(1).Text.Should().Contain("Second").And.NotContain("First");
    }

    [Fact]
    public void WordsThatAreAnotherOptionsCode_MeanTheOptionThatShowsThem()
    {
        using var document = Form("[(0) (1)] [(1) (2)]", Combo);

        Field(document).SetValue("1");

        Field(document).Value.Should().Be("0", "a person picks what the list shows");
    }

    [Fact]
    public void AnAnswerThatIsPutBack_StaysAsItWas()
    {
        using var document = Form("[(0) (1)] [(1) (2)]", Combo);

        Field(document).SetValue("1");
        Field(document).SetHeldValue("1");
        Field(document).Value.Should().Be("1");

        Field(document).SetValue("1");
        Field(document).RestoreValue("1");
        Field(document).Value.Should().Be("1");
    }

    [Fact]
    public void SomethingElse_IsRefused_OrTakenWhereTheFieldAllowsIt()
    {
        using var strict = Form(Pairs, Combo);
        using var free = Form(Pairs, Combo | Edit);

        FluentActions.Invoking(() => Field(strict).Fill("Third")).Should().Throw<ArgumentException>();
        Field(strict).Value.Should().Be("1");
        Field(free).Fill("Third");
        Field(free).Value.Should().Be("Third");
        Field(free).Fill("Second");
        Field(free).Value.Should().Be("2");
    }

    [Fact]
    public void PlainOptions_AreStoredAsTheyAre()
    {
        using var document = Form("(First) (Second)", Combo);

        Field(document).Fill("Second");

        Field(document).Value.Should().Be("Second");
    }

    [Theory]
    [InlineData("Second")]
    [InlineData(null)]
    public void TheRowsChosenBefore_AreForgotten(string? answer)
    {
        using var document = Form(Pairs, flags: 0);

        Field(document).SetValue(answer);

        Field(document).RawDictionary.ContainsKey("I").Should().BeFalse("some readers mark those rows and not the answer");
    }

    [Fact]
    public void AFlattenedForm_ShowsTheWords_AlsoWhenTheFieldsFontCantBeUsed()
    {
        using var document = Form(Pairs, Combo, look: "/Missing 12 Tf 0 g");

        Field(document).Fill("Second");
        document.FlattenAcroForm();

        document.GetPage(1).Text.Should().Contain("Second");
    }

    [Theory]
    [InlineData("/F1 12 Tf 0 g")]
    [InlineData("/Missing 12 Tf 0 g")]
    public void RedactingTheWords_OfAFilledChoice_TakesThemOutOfTheFile(string look)
    {
        using var document = Form(Pairs, Combo, look);
        Field(document).Fill("Second");
        using var filled = PdfDocument.Open(document.SaveToBytes());

        filled.RedactText("Second", new RedactionOptions());

        using var saved = PdfDocument.Open(filled.SaveToBytes());
        foreach (var (_, _, obj) in saved.GetAllObjects())
        {
            var text = obj is PdfStream stream ? Encoding.Latin1.GetString(stream.DecodedData) : Excise.Objects.IO.PdfObjectWriter.Serialize(obj);
            text.Should().NotContain("Second");
        }
        Field(saved).Value.Should().NotBe("2", "it names the option as plainly as its words did");
    }

    private static PdfField Field(PdfDocument document) => document.GetAcroForm()!.FindField("floor")!;

    private static PdfDocument Form(string options, int flags, string look = "/F1 12 Tf 0 g") => PdfDocument.Open(RawPdf.FromObjects([
        $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R] /DR << /Font << /F1 6 0 R >> >> /DA ({look}) >> >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Annots [5 0 R] >>",
        RawPdf.Stream(""),
        $"<< /Type /Annot /Subtype /Widget /FT /Ch /Ff {flags} /T (floor) /V (1) /I [0] /Opt [{options}] /Rect [72 700 300 720] /P 3 0 R >>",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
    ]));
}
