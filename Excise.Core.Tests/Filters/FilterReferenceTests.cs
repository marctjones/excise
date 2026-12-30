using System.Text;
using AwesomeAssertions;
using Excise.Assembly;
using Excise.Core.Document;
using Excise.Objects.Filters;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.Core.Tests.Filters;

/// <summary>A stream's /Filter and /DecodeParms may be objects of their own (ISO 32000-2 §7.3.8.2).</summary>
public class FilterReferenceTests
{
    private const string Content = "BT /F 12 Tf 10 50 Td (Reachable words that are long enough to pack) Tj ET";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PageContentIsRead_AndReducingTheSizeKeepsIt(bool inArray)
    {
        using var document = PdfDocument.CreateNew();
        var page = document.Pages.AddBlank(400, 100);
        page.Dictionary["Resources"] = new PdfDictionary
        {
            ["Font"] = new PdfDictionary
            {
                ["F"] = new PdfDictionary { ["Type"] = new PdfName("Font"), ["Subtype"] = new PdfName("Type1"), ["BaseFont"] = new PdfName("Helvetica") },
            },
        };
        var stream = new PdfStream(new PdfDictionary(), BasicStreamFilters.EncodeFlate(Encoding.ASCII.GetBytes(Content)));
        var filter = document.AddIndirectObject(new PdfName("FlateDecode"));
        stream["Filter"] = inArray ? new PdfArray(filter) : filter;
        page.Dictionary["Contents"] = document.AddIndirectObject(stream);
        var saved = document.SaveToBytes();

        using (var opened = PdfDocument.Open(saved))
            opened.GetPage(1).Text.Should().Contain("Reachable words");

        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            PdfDocumentOptimizer.SaveOptimizedCopy(saved, path, PdfOptimizationOptions.ForPreset(PdfOptimizationPreset.Lossless));
            using var reduced = PdfDocument.Open(File.ReadAllBytes(path));
            reduced.GetPage(1).Text.Should().Contain("Reachable words");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void AStreamWhoseFilterIsItself_DoesNotRecurse()
    {
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(100, 100);
        var stream = new PdfStream(new PdfDictionary(), [1, 2, 3]);
        var reference = document.AddIndirectObject(stream);
        stream["Filter"] = reference;
        document.Catalog["Odd"] = reference;

        using var opened = PdfDocument.Open(document.SaveToBytes());

        opened.Resolve(opened.Catalog.GetOptional("Odd")!).Should().BeOfType<PdfStream>();
    }
}
