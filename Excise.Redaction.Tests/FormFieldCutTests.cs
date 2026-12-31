using Excise.Content.Text;
using Excise.Content.Text.Search;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Redaction.Fields;
using Excise.TestSupport;
using Excise.TestSupport.Content;
using System.Text;
using AwesomeAssertions;

namespace Excise.Redaction.Tests;

/// <summary>What a scrub cuts from one form field, by its type and by what is known: the term, or only the area.</summary>
public class FormFieldCutTests
{
    [Fact]
    public void TheTermCut_OfATextField_KeepsTheRestOfItsValues()
    {
        using var form = new Form("/FT /Tx /V (John Kestrel here) /DV (Kestrel) /RV (<p>Kestrel</p>)", "John Kestrel here");

        form.CutTerm("Kestrel").Should().BeTrue();

        form.Text("V").Should().Contain("John").And.Contain("here").And.NotContain("Kestrel");
        form.Text("DV").Should().NotContain("Kestrel");
        form.Field.RawDictionary.ContainsKey("RV").Should().BeFalse("rich text is dropped, not cut");
        form.Drawn().Should().Contain("John").And.NotContain("Kestrel");
    }

    [Fact]
    public void TheTermCut_OfAFieldWithoutTheTerm_ChangesNothing()
    {
        using var form = new Form("/FT /Tx /V (Quite other)", "Quite other");

        form.CutTerm("Kestrel").Should().BeFalse();

        form.Text("V").Should().Be("Quite other");
        form.Drawn().Should().Contain("Quite other");
    }

    [Fact]
    public void TheTermCut_OfAChoice_AlsoForgetsWhichOptionWasChosen()
    {
        using var form = new Form("/FT /Ch /V (KS) /I [0] /Opt [[(KS) (Kestrel Ltd)] [(OT) (Other)]]", "Kestrel Ltd");

        form.CutTerm("Kestrel").Should().BeTrue();

        var field = form.Field.RawDictionary;
        field.ContainsKey("V").Should().BeFalse("KS names the option as plainly as its text did");
        field.ContainsKey("I").Should().BeFalse();
        var options = ((PdfArray)form.Resolve(field.GetOptional("Opt"))).Select(o => (PdfArray)form.Resolve(o)).ToList();
        ((PdfString)options[0][0]).Value.Should().BeEmpty();
        ((PdfString)options[0][1]).Value.Should().Contain("Ltd").And.NotContain("Kestrel");
        ((PdfString)options[1][0]).Value.Should().Be("OT", "the other option does not hold the term");
    }

    [Fact]
    public void TheTermCut_OfAButton_CutsItsCaption_AndLeavesItsState()
    {
        using var form = new Form("/FT /Btn /Ff 65536 /V /Kestrel", "Kestrel press");

        form.CutTerm("Kestrel").Should().BeTrue();

        form.Resolve(form.Field.RawDictionary.GetOptional("V")).Should().BeOfType<PdfName>();
        form.Drawn().Should().Contain("press").And.NotContain("Kestrel");
    }

    [Fact]
    public void TheTermCut_DropsAStoredNumber_ThatThePageShowedFormatted()
    {
        using var form = new Form("/FT /Tx /V (2025550143) /AA << /F << /S /JavaScript /JS (x) >> >>", "555-0143");

        form.CutTerm("555-0143").Should().BeTrue();

        form.Field.RawDictionary.ContainsKey("V").Should().BeFalse();
        form.State.DroppedFormattedValues.Should().Be(1);
    }

    [Theory]
    [InlineData("/FT /Tx /V (a) /DV (b) /RV (c)", "")]
    [InlineData("/FT /Ch /V (a) /DV (b) /Opt [(a) (b)]", "")]
    [InlineData("/FT /Btn /V /On", "V")]
    public void TheAreaCut_TakesEverythingTheTypeStores(string entries, string kept)
    {
        using var form = new Form(entries, "anything");

        new WholeFieldCut(new OrphanCandidates(form.Document)).Cut(form.Field).Should().BeTrue();

        new[] { "V", "DV", "RV", "Opt" }.Where(key => form.Field.RawDictionary.ContainsKey(key))
            .Should().Equal(kept.Length == 0 ? [] : [kept]);
        SavedPdfLeakScanner.FindTerm(form.Document.SaveToBytes(), "anything").Should().BeEmpty();
    }

    [Theory]
    [InlineData("/FT /Tx /V (a) /MK << /BC [0 0 1] /BG [1 1 0] >>", "q 0 0 1 RG 1 w 0.5 0.5 199 19 re S Q\n")]
    [InlineData("/FT /Tx /V (a) /MK << /BC [0] >> /BS << /W 2 /S /U >>", "q 0 G 2 w 0 1 m 200 1 l S Q\n")]
    [InlineData("/FT /Btn /Ff 65536 /MK << /BC [0] /CA (a) >>", "q 0 G 1 w 0.5 0.5 199 19 re S Q\n")]
    [InlineData("/FT /Tx /V (a) /MK << /BG [1 1 0] >>", "")]
    [InlineData("/FT /Btn /V /On /MK << /BC [0] >>", null)]
    public void TheAreaCut_LeavesTheBorder_ExceptOfACheckbox(string entries, string? drawn)
    {
        using var form = new Form(entries, "anything");

        new WholeFieldCut(new OrphanCandidates(form.Document)).Cut(form.Field).Should().BeTrue();

        var appearance = form.Resolve(form.Field.RawDictionary.GetOptional("AP")) as PdfDictionary;
        var normal = form.Resolve(appearance?.GetOptional("N")) as PdfStream;
        (normal == null ? null : Encoding.Latin1.GetString(normal.DecodedData)).Should().Be(drawn);
    }

    /// <summary>A button's captions (/MK) are its text, whether it has a drawing or a reader draws the caption.</summary>
    [Theory]
    [InlineData("", true)]
    [InlineData("", false)]
    [InlineData("/AP << /N 8 0 R >>", true)]
    [InlineData("/AP << /N 8 0 R >>", false)]
    public void AButtonsCaptions_AreCutByWordAndByArea(string drawing, bool byWord)
    {
        var pdf = new Excise.TestSupport.RawPdf { Version = "1.4" };
        pdf.Set(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [7 0 R] /DA (/F1 12 Tf 0 g) /DR << /Font << /F1 6 0 R >> >> >> >>");
        pdf.Set(3, Excise.TestSupport.RawPdf.Page("/Annots [7 0 R]"));
        pdf.Set(7, "<< /Type /Annot /Subtype /Widget /FT /Btn /Ff 65536 /T (b) /F 4 /Rect [100 600 300 620] "
            + $"/MK << /CA (Kestrel press) /AC (Kestrel down) /RC (Kestrel over) /BC [0] >> {drawing} >>");
        pdf.SetStream(8, "/Type /XObject /Subtype /Form /BBox [0 0 200 20] /Resources << /Font << /F1 6 0 R >> >>",
            "BT /F1 12 Tf 2 4 Td (Kestrel press) Tj ET");
        using var document = PdfDocument.Open(pdf.Build());

        if (byWord)
        {
            var report = document.RedactText("Kestrel", RedactionOptions.Default);
            report.Survived.Should().Be(0);
            report.VerifiedRemovals.Should().Be(1);
        }
        else
        {
            document.GetPage(1).RedactArea(new PdfRectangle(90, 590, 310, 630), RedactionOptions.Default);
        }

        // Version 1.4 has no object streams, so the bytes show every string.
        var saved = Encoding.Latin1.GetString(document.SaveToBytes());
        saved.Should().NotContain("Kestrel").And.Contain("/BC");
        saved.Contains(" press", StringComparison.Ordinal).Should().Be(byWord);
    }

    /// <summary>A page with one field that is its own widget and draws <c>drawn</c>.</summary>
    private sealed class Form : IDisposable
    {
        public Form(string entries, string drawn)
        {
            var content = $"/Tx BMC q BT /F1 12 Tf 2 4 Td ({drawn}) Tj ET Q EMC";
            Document = PdfDocument.Open(ContentStreamFixture.Build("",
                extraPageEntries: "/Annots [6 0 R]",
                catalogEntries: "/AcroForm << /Fields [6 0 R] >>",
                extraObjects:
                    $"6 0 obj\n<< /Type /Annot /Subtype /Widget /T (f) {entries} /P 3 0 R /Rect [100 700 300 720] /AP << /N 7 0 R >> >>\nendobj\n" +
                    "7 0 obj\n<< /Type /XObject /Subtype /Form /BBox [0 0 200 20] /Resources << /Font << /F1 5 0 R >> >> " +
                    $"/Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n"));
            Field = Document.GetPage(1).GetFormFieldsWithWidgetsOnPage().Single();
        }

        public PdfDocument Document { get; }
        public PdfField Field { get; }
        internal TermScrubState State { get; } = new();

        public bool CutTerm(string term) => new TermFieldCut(
            Document.GetPage(1), new TermQuery(term, new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact)), State, new OrphanCandidates(Document),
            new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance) { Field.RawDictionary }).Cut(Field);

        public PdfObject Resolve(PdfObject? value) => Document.Resolve(value ?? PdfNull.Instance);

        public string Text(string key) => ((PdfString)Resolve(Field.RawDictionary.GetOptional(key))).Value;

        public string Drawn()
        {
            var appearance = (PdfDictionary)Resolve(Field.RawDictionary.GetOptional("AP"));
            return Encoding.Latin1.GetString(((PdfStream)Resolve(appearance.GetOptional("N"))).DecodedData);
        }

        public void Dispose() => Document.Dispose();
    }
}
