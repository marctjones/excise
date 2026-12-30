using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Operations;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Redaction;

/// <summary>
/// A word cut out of a link address, an internal name or a script can be read back from what is left
/// (<c>irs.gov/your-account</c> becomes <c>irs.gov/-account</c>), so the whole value goes and the report says so.
/// </summary>
public class WholeValueRedactionTests
{
    private const string Term = "Kestrel";

    /// <summary>The scanner compares bytes, and a redaction ignores case, so the lower-case spelling is looked for too.</summary>
    private static List<string> Find(byte[] saved, string text) =>
        [.. SavedPdfLeakScanner.FindTerm(saved, text), .. SavedPdfLeakScanner.FindTerm(saved, text.ToLowerInvariant())];

    public static TheoryData<string, string, string[]> Links => new()
    {
        { "", "/Annots [6 0 R]", ["<< /Type /Annot /Subtype /Link /Rect [72 600 372 620] /A << /S /URI /URI (https://example.org/kestrel-account) >> >>"] },
        { "", "/Annots [6 0 R]", ["<< /Type /Annot /Subtype /Link /Rect [72 600 372 620] /PA << /S /URI /URI (https://example.org/kestrel-account) >> >>"] },
        { "", "/Annots [6 0 R]", ["<< /Type /Annot /Subtype /Link /Rect [72 600 372 620] /A << /S /URI /URI (https://example.org/%4Bestrel-account) >> >>"] },
        { "/URI << /Base (https://example.org/kestrel-account/) >>", "", [] },
        { "/Outlines 6 0 R", "", ["<< /Type /Outlines /First 7 0 R /Last 7 0 R /Count 1 >>", "<< /Title (Account) /Parent 6 0 R /A << /S /URI /URI (https://example.org/kestrel-account) >> >>"] },
    };

    [Theory]
    [MemberData(nameof(Links))]
    public void ALinkAddress_GoesWhole_AndTheReportSaysWhere(string catalog, string page, string[] extra)
    {
        using var document = PdfDocument.Open(CarrierTrapFixtures.WithCatalog(catalog, page, extra));

        var report = document.RedactText(Term, RedactionOptions.Default);

        Find(document.SaveToBytes(), "example.org").Should().BeEmpty();
        report.Removals.Should().ContainSingle(r => r.Feature.Contains("link address")).Which.Count.Should().Be(1);
        report.ToString().Should().NotContain("example.org", "the report must not repeat what was removed");
    }

    [Fact]
    public void AShortTerm_LeavesLinksAlone_UnlessWholeValuesWereAskedFor()
    {
        byte[] Pdf() => CarrierTrapFixtures.WithCatalog("", "/Annots [6 0 R]",
            ["<< /Type /Annot /Subtype /Link /Rect [72 600 372 620] /A << /S /URI /URI (https://company.org/any) >> >>"]);
        using var usual = PdfDocument.Open(Pdf());
        using var asked = PdfDocument.Open(Pdf());

        var report = usual.RedactText("ny", RedactionOptions.Default);
        asked.RedactText("ny", RedactionOptions.Default with
        {
            CarrierPolicy = CarrierScrubPolicy.Default.With(RedactionCarriers.ActionUris, CarrierScrubMode.RemoveWhole),
        });

        Find(usual.SaveToBytes(), "company.org").Should().NotBeEmpty();
        report.Carriers.Should().Contain(c => c.Carrier == "link /A /URI" && c.RefusedReason != null, "it says the link was not looked at");
        Find(asked.SaveToBytes(), "company.org").Should().BeEmpty();
    }

    [Fact]
    public void DestinationNames_GoWhole_StayApart_AndLinksStillFindThem()
    {
        using var document = PdfDocument.Open(CarrierTrapFixtures.WithCatalog(
            "/Names << /Dests << /Names [(kestrel-first) [3 0 R /XYZ 0 100 0] (kestrel-second) [3 0 R /XYZ 0 200 0]] >> >>",
            "/Annots [6 0 R 7 0 R]",
            "<< /Type /Annot /Subtype /Link /Rect [72 600 372 620] /Dest (kestrel-second) >>",
            "<< /Type /Annot /Subtype /Link /Rect [72 500 372 520] /A << /S /GoTo /D (kestrel-first) >> >>"));

        var report = document.RedactText(Term, RedactionOptions.Default);

        using var saved = PdfDocument.Open(document.SaveToBytes());
        var destinations = saved.GetNamedDestinations();
        destinations.Should().HaveCount(2);
        destinations.Keys.Should().OnlyContain(name => !name.Contains("first") && !name.Contains("second"));
        var annotations = (PdfArray)saved.Resolve(saved.GetPage(1).Dictionary["Annots"]);
        var direct = (PdfDictionary)saved.Resolve(annotations[0]);
        var action = (PdfDictionary)saved.Resolve(((PdfDictionary)saved.Resolve(annotations[1]))["A"]);
        destinations[((PdfString)saved.Resolve(direct["Dest"])).Value].Y.Should().Be(200);
        destinations[((PdfString)saved.Resolve(action["D"])).Value].Y.Should().Be(100);
        report.Removals.Should().ContainSingle(r => r.Feature.Contains("destination")).Which.Count.Should().Be(2);
    }

    [Fact]
    public void FieldNames_GoWhole_StayApart_AndActionsStillNameTheirFields_WhileTheTooltipLosesOnlyTheWord()
    {
        using var document = PdfDocument.Open(CarrierTrapFixtures.WithCatalog(
            "/AcroForm << /Fields [6 0 R 9 0 R] >>", "/Annots [7 0 R 8 0 R 9 0 R]",
            "<< /T (applicant_kestrel) /Kids [7 0 R 8 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /Parent 6 0 R /FT /Tx /T (kestrel_first) /TU (Name of the Kestrel owner) /TM (export_kestrel) /Rect [72 600 372 620] >>",
            "<< /Type /Annot /Subtype /Widget /Parent 6 0 R /FT /Tx /T (kestrel_last) /Rect [72 500 372 520] >>",
            "<< /Type /Annot /Subtype /Widget /FT /Btn /Ff 65536 /T (clear) /Rect [72 400 172 420] " +
            "/A << /S /ResetForm /Fields [(applicant_kestrel.kestrel_last)] /Next << /S /Hide /T (applicant_kestrel.kestrel_first) >> >> >>"));

        var report = document.RedactText(Term, RedactionOptions.Default);

        var bytes = document.SaveToBytes();
        foreach (var gone in new[] { Term, "applicant_", "_first", "_last", "export_" })
            Find(bytes, gone).Should().BeEmpty($"'{gone}' would show the word");
        using var saved = PdfDocument.Open(bytes);
        PdfDictionary At(int number) => (PdfDictionary)saved.GetObject(number);
        string Name(int number) => ((PdfString)saved.Resolve(At(number)["T"])).Value;
        new[] { Name(6), Name(7), Name(8), Name(9) }.Should().OnlyHaveUniqueItems();
        ((PdfString)saved.Resolve(At(7)["TU"])).Value.Should().StartWith("Name of the").And.EndWith("owner");
        var reset = (PdfDictionary)saved.Resolve(At(9)["A"]);
        ((PdfString)((PdfArray)saved.Resolve(reset["Fields"]))[0]).Value.Should().Be($"{Name(6)}.{Name(8)}");
        ((PdfString)((PdfDictionary)saved.Resolve(reset["Next"]))["T"]).Value.Should().Be($"{Name(6)}.{Name(7)}");
        report.Removals.Should().ContainSingle(r => r.Feature.Contains("field name")).Which.Count.Should().Be(4);
    }

    [Fact]
    public void AnActionWhoseKindIsAnObjectOfItsOwn_NamesTheFieldByItsNewName()
    {
        using var document = PdfDocument.Open(CarrierTrapFixtures.WithCatalog(
            "/AcroForm << /Fields [6 0 R 7 0 R] >>", "/Annots [6 0 R 7 0 R]",
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (kestrel_first) /Rect [72 600 372 620] >>",
            "<< /Type /Annot /Subtype /Widget /FT /Btn /Ff 65536 /T (clear) /Rect [72 400 172 420] /A << /S 8 0 R /T (kestrel_first) >> >>",
            "/Hide"));

        document.RedactText(Term, RedactionOptions.Default);

        var bytes = document.SaveToBytes();
        Find(bytes, Term).Should().BeEmpty();
        using var saved = PdfDocument.Open(bytes);
        PdfDictionary At(int number) => (PdfDictionary)saved.GetObject(number);
        var action = (PdfDictionary)saved.Resolve(At(7)["A"]);
        ((PdfString)action["T"]).Value.Should().Be(((PdfString)At(6)["T"]).Value);
    }

    [Fact]
    public void ACommentsInternalName_GoesWhole_WhileItsTextLosesOnlyTheWord()
    {
        using var document = PdfDocument.Open(CarrierTrapFixtures.WithCatalog("", "/Annots [6 0 R]",
            "<< /Type /Annot /Subtype /Text /NM (note-kestrel-7) /Contents (Ask the Kestrel team) /Rect [72 600 92 620] >>"));

        var report = document.RedactText(Term, RedactionOptions.Default);

        var bytes = document.SaveToBytes();
        Find(bytes, Term).Should().BeEmpty();
        Find(bytes, "note-").Should().BeEmpty();
        Find(bytes, "Ask the").Should().NotBeEmpty();
        report.Removals.Should().ContainSingle(r => r.Feature.Contains("internal name"));
    }

    [Fact]
    public void AButtonsStates_AreRenamedTogether_AndTheUsualOffStays()
    {
        const string drawing = "<< /Type /XObject /Subtype /Form /BBox [0 0 1 1] /Length 0 >>\nstream\n\nendstream";
        using var document = PdfDocument.Open(CarrierTrapFixtures.WithCatalog("/AcroForm << /Fields [6 0 R] >>", "/Annots [6 0 R]",
            "<< /Type /Annot /Subtype /Widget /FT /Btn /T (a) /V /kestrel_yes /AS /kestrel_yes /Rect [72 600 82 610] " +
            "/AP << /N << /kestrel_yes 7 0 R /Off 8 0 R >> /D << /kestrel_yes 7 0 R >> >> >>", drawing, drawing));

        document.RedactText(Term, RedactionOptions.Default);

        using var saved = PdfDocument.Open(document.SaveToBytes());
        var box = (PdfDictionary)saved.GetObject(6);
        var on = ((PdfName)box["AS"]).Value;
        on.Should().NotContain("yes");
        ((PdfName)box["V"]).Value.Should().Be(on);
        var appearances = (PdfDictionary)saved.Resolve(box["AP"]);
        ((PdfDictionary)appearances["N"]).Keys.Select(k => k.Value).Should().BeEquivalentTo(on, "Off");
        ((PdfDictionary)appearances["D"]).Keys.Select(k => k.Value).Should().Equal(on);
    }

    [Theory]
    [InlineData("(function kestrelTotal\\(\\) { return 1; })")]
    [InlineData("8 0 R")]
    public void AScriptThatIsKept_GoesWhole(string source)
    {
        const string script = "function kestrelTotal() { return 1; }";
        byte[] Pdf() => CarrierTrapFixtures.WithCatalog($"/Names << /JavaScript << /Names [(a) 6 0 R] >> >>", "/Annots [7 0 R]",
            $"<< /S /JavaScript /JS {source} >>",
            $"<< /Type /Annot /Subtype /Widget /FT /Tx /T (a) /Rect [72 600 372 620] /AA << /K << /S /JavaScript /JS {source} >> >> >>",
            $"<< /Length {script.Length} >>\nstream\n{script}\nendstream");
        using var document = PdfDocument.Open(Pdf());

        var report = document.RedactText(Term, RedactionOptions.Default with { RemoveScripts = false });

        Find(document.SaveToBytes(), "Total").Should().BeEmpty();
        report.Removals.Should().ContainSingle(r => r.Feature.Contains("script")).Which.Count.Should().Be(2);
    }

    [Fact]
    public void ARedactedCopy_ListsTheValuesToo()
    {
        using var document = PdfDocument.Open(CarrierTrapFixtures.WithCatalog("", "/Annots [6 0 R]",
            ["<< /Type /Annot /Subtype /Link /Rect [72 600 372 620] /A << /S /URI /URI (https://example.org/kestrel-account) >> >>"]));

        var report = RedactedCopySafetyPolicy.Evaluate(document, RedactedCopySafetyRequest.ForTerms([Term], RedactionOptions.Default));

        Find(document.SaveToBytes(), "example.org").Should().BeEmpty();
        report.Removals.Should().ContainSingle(r => r.Feature.Contains("link address")).Which.Detail.Should().Contain("page 1");
    }
}
