using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Operations;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Redaction;

/// <summary>The document structure's internal names go whole, everywhere they are used, and the structure still works.</summary>
public class StructureNameRedactionTests
{
    private const string Term = "Kestrel";

    /// <summary>The scanner compares bytes, and a redaction ignores case, so the lower-case spelling is looked for too.</summary>
    private static List<string> Find(byte[] saved, string text) =>
        [.. SavedPdfLeakScanner.FindTerm(saved, text), .. SavedPdfLeakScanner.FindTerm(saved, text.ToLowerInvariant())];

    /// <summary>A heading cell (7) and a cell that names it (8), under a tag of the file's own (6).</summary>
    private static byte[] Tagged(string s = "KestrelTable", string root = "", string cell = "", string content = "") => RawPdf.FromObjects([
        "<< /Type /Catalog /Pages 2 0 R /MarkInfo << /Marked true >> /StructTreeRoot 5 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << >> /Contents 4 0 R /StructParents 0 >>",
        RawPdf.Stream(content + "/KestrelTable << /MCID 0 >> BDC EMC\n"),
        $"<< /Type /StructTreeRoot /K 6 0 R /RoleMap << /KestrelTable /KestrelGrid /KestrelGrid /Table /Other /P >> /ParentTree << /Nums [0 [6 0 R]] >> {root} >>",
        $"<< /Type /StructElem /S /{s} /P 5 0 R /Pg 3 0 R /K [0 7 0 R 8 0 R] >>",
        "<< /Type /StructElem /S /TH /P 6 0 R /ID (kestrel_head) >>",
        $"<< /Type /StructElem /S /TD /P 6 0 R /ID (plain) {cell} >>",
    ]);

    private static (byte[] Bytes, RedactionReport Report) Redact(byte[] pdf, RedactionOptions? options = null)
    {
        using var document = PdfDocument.Open(pdf);
        var report = document.RedactText(Term, options ?? RedactionOptions.Default);
        return (document.SaveToBytes(), report);
    }

    private static PdfDictionary At(PdfDocument document, int number) => (PdfDictionary)document.GetObject(number);

    [Fact]
    public void ATagsName_IsReplacedInTheTreeTheRoleMapAndThePage_AndStillLeadsToItsStandardType()
    {
        var (bytes, report) = Redact(Tagged());

        foreach (var gone in new[] { Term, "KESTREL", "Grid" })
            Find(bytes, gone).Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(bytes, Term).Should().BeEmpty();
        using var saved = PdfDocument.Open(bytes);
        var roles = (PdfDictionary)saved.Resolve(At(saved, 5)["RoleMap"]);
        var tag = ((PdfName)At(saved, 6)["S"]).Value;
        var next = ((PdfName)roles[tag]).Value;
        next.Should().NotBe(tag);
        ((PdfName)roles[next]).Value.Should().Be("Table");
        ((PdfName)roles["Other"]).Value.Should().Be("P");
        ((PdfName)saved.GetPage(1).GetContentStream().Operators.Single(op => op.Name == "BDC").Operands[0]).Value.Should().Be(tag);
        saved.GetPage(1).GetContentStream().Operators.Single(op => op.Name == "BDC").MarkedContentProperties.Should().NotBeNull();
        report.Removals.Should().ContainSingle(r => r.Feature.Contains("structure"));
        report.Removals.Should().NotContain(r => r.Detail != null && r.Detail.Contains(Term, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AnElementsId_IsReplacedInItsTreeAndInTheCellsThatNameIt()
    {
        var (bytes, _) = Redact(Tagged(
            root: "/IDTree << /Kids [<< /Limits [(kestrel_head) (plain)] /Names [(kestrel_head) 7 0 R (plain) 8 0 R] >>] >>",
            cell: "/A << /O /Table /Headers [(kestrel_head)] /Summary (What the Kestrel owns) >>"));

        Find(bytes, Term).Should().BeEmpty();
        Find(bytes, "_head").Should().BeEmpty();
        using var saved = PdfDocument.Open(bytes);
        var id = ((PdfString)At(saved, 7)["ID"]).Value;
        ((PdfString)At(saved, 8)["ID"]).Value.Should().Be("plain");
        var attributes = (PdfDictionary)saved.Resolve(At(saved, 8)["A"]);
        ((PdfString)((PdfArray)saved.Resolve(attributes["Headers"]))[0]).Value.Should().Be(id);
        ((PdfString)attributes["Summary"]).Value.Should().StartWith("What the").And.EndWith("owns");
        var names = (PdfArray)saved.Resolve(((PdfDictionary)saved.Resolve(At(saved, 5)["IDTree"]))["Names"]);
        var keys = Enumerable.Range(0, names.Count / 2).Select(i => ((PdfString)names[2 * i]).Value).ToList();
        keys.Should().BeEquivalentTo(id, "plain").And.BeInAscendingOrder(StringComparer.Ordinal);
        saved.Resolve(names[2 * keys.IndexOf(id) + 1]).Should().BeSameAs(saved.GetObject(7));
    }

    [Fact]
    public void AClassKeepsItsAttributes_AndNamespacesAndUserPropertiesLoseTheirNames()
    {
        var (bytes, _) = Redact(Tagged(
            root: "/ClassMap << /kestrel-cell << /O /Layout /Placement /Block >> >> " +
                  "/Namespaces [<< /Type /Namespace /NS (https://kestrel.example/tags) /RoleMapNS << /KestrelNote [/Note << /Type /Namespace /NS (http://iso.org/pdf2/ssn) >>] >> >>]",
            cell: "/C [/kestrel-cell 0] /Phoneme (kestrel) /A << /O /UserProperties /P [<< /N (Kestrel number) /V 7 >> << /N (Owner) /V (The Kestrel team) >>] >>"));

        Find(bytes, Term).Should().BeEmpty();
        foreach (var gone in new[] { "-cell", ".example", "number" })
            Find(bytes, gone).Should().BeEmpty();
        using var saved = PdfDocument.Open(bytes);
        var used = ((PdfName)((PdfArray)saved.Resolve(At(saved, 8)["C"]))[0]).Value;
        var classes = (PdfDictionary)saved.Resolve(At(saved, 5)["ClassMap"]);
        ((PdfDictionary)saved.Resolve(classes[used])).ContainsKey("Placement").Should().BeTrue();
        Find(bytes, "Owner").Should().NotBeEmpty();
        Find(bytes, "iso.org/pdf2/ssn").Should().NotBeEmpty("a standard namespace says nothing");
    }

    [Fact]
    public void AStandardTagIsAKeyword_AndStays()
    {
        using var document = PdfDocument.Open(Tagged(s: "Table"));
        document.RedactText("Table", RedactionOptions.Default);

        using var saved = PdfDocument.Open(document.SaveToBytes());
        ((PdfName)At(saved, 6)["S"]).Value.Should().Be("Table");
        var roles = (PdfDictionary)saved.Resolve(At(saved, 5)["RoleMap"]);
        roles.Keys.Select(k => ((PdfName)roles[k.Value]).Value).Should().Contain("Table");
        roles.ContainsKey("KestrelTable").Should().BeFalse("the file's own name holds the word");
    }

    [Fact]
    public void ReportOnly_ChangesNothing()
    {
        var (bytes, report) = Redact(Tagged(), RedactionOptions.Default with
        {
            CarrierPolicy = CarrierScrubPolicy.Default.With(RedactionCarriers.StructTree, CarrierScrubMode.ReportOnly),
        });

        Find(bytes, "KestrelTable").Should().NotBeEmpty();
        report.IsCleanSuccess.Should().BeFalse();
    }
}
