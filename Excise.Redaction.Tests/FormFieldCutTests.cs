using Excise.Core.Text;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Tests.Content;

namespace Excise.Core.Tests.Redaction;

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

        new[] { "V", "DV", "RV", "Opt", "AP" }.Where(key => form.Field.RawDictionary.ContainsKey(key))
            .Should().Equal(kept.Length == 0 ? [] : [kept]);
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
