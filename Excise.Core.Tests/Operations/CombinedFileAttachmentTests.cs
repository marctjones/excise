using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Operations;
using Excise.Core.Primitives;
using Xunit;

namespace Excise.Core.Tests.Operations;

/// <summary>
/// #2755: a combined file has the attachments of every file it was made of. Files made of some of the pages
/// have none, and name what they left out.
/// </summary>
public class CombinedFileAttachmentTests
{
    [Fact]
    public void Merge_KeepsTheAttachmentsOfEveryFile_AndNumbersANameThatIsTaken()
    {
        using var invoice = WithFile("factur-x.xml", "<first/>", associated: true);
        using var other = WithFile("factur-x.xml", "<second/>", associated: true);
        using var third = WithFile("terms.txt", "terms", associated: false);

        using var merged = PdfDocumentMerger.Merge([(invoice, [0]), (other, [0]), (third, [0]), (invoice, [0])], out var leftOut);
        using var saved = PdfDocument.Open(merged.SaveToBytes());

        leftOut.Should().BeEmpty();
        Files(saved).Should().Equal(("factur-x (2).xml", "<second/>"), ("factur-x.xml", "<first/>"), ("terms.txt", "terms"));
        (saved.Resolve(saved.Catalog.GetOptional("AF")!) as PdfArray)!.Count.Should().Be(2, "terms.txt was not an associated file");
        Files(other).Should().Equal([("factur-x.xml", "<second/>")], "the source itself must not change");
    }

    [Fact]
    public void Merge_ListsAFileThatOnlyTheCatalogsAssociatedFilesName()
    {
        using var source = WithFile("factur-x.xml", "<first/>", associated: true);
        source.Catalog.Remove("Names");

        using var merged = PdfDocumentMerger.Merge([(source, [0])]);

        Files(merged).Should().Equal(("factur-x.xml", "<first/>"));
    }

    [Fact]
    public void ToFile_ReportsWhatEachOperationLeftOut()
    {
        var folder = Directory.CreateTempSubdirectory("excise-attachments").FullName;
        try
        {
            var source = Path.Combine(folder, "invoice.pdf");
            using (var invoice = WithFile("factur-x.xml", "<first/>", associated: true))
                File.WriteAllBytes(source, invoice.SaveToBytes());

            var merged = PdfDocumentAssembly.Merge([source, source], Path.Combine(folder, "merged.pdf"), (_, _) => { });
            merged.AttachmentsLeftOut.Should().BeEmpty();
            merged.DroppedCatalogEntries.Should().NotContain(["AF", "Names"]);

            using var document = PdfDocument.Open(File.ReadAllBytes(source));
            PdfDocumentAssembly.Split(document, null, new(SplitDocumentMode.Single), folder, "part", (_, _) => { })
                .AttachmentsLeftOut.Should().Equal("factur-x.xml");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    internal static PdfDocument WithFile(string name, string content, bool associated)
    {
        var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(200, 200);
        var data = new PdfDictionary();
        data.SetName("Type", "EmbeddedFile");
        var files = new PdfDictionary { ["F"] = document.AddIndirectObject(new PdfStream(data, Encoding.UTF8.GetBytes(content))) };
        var specification = new PdfDictionary { ["EF"] = files };
        specification.SetName("Type", "Filespec");
        specification.SetString("F", name);
        specification.SetString("UF", name);
        var reference = document.AddIndirectObject(specification);
        var tree = new PdfDictionary { ["Names"] = new PdfArray { (PdfObject)new PdfString(name), (PdfObject)reference } };
        document.Catalog["Names"] = new PdfDictionary { ["EmbeddedFiles"] = document.AddIndirectObject(tree) };
        if (associated)
            document.Catalog["AF"] = new PdfArray { (PdfObject)reference };
        return PdfDocument.Open(document.SaveToBytes());
    }

    private static List<(string, string)> Files(PdfDocument document) =>
        [.. document.GetEmbeddedFiles().Select(f => (f.Name, Encoding.UTF8.GetString(f.Bytes!))).OrderBy(f => f.Name, StringComparer.Ordinal)];
}
