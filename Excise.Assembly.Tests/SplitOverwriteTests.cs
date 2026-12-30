using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Operations;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Operations;

public class SplitOverwriteTests
{
    [Fact]
    public void Split_DoesNotReplaceAnExistingFileUnlessAsked()
    {
        var folder = Directory.CreateTempSubdirectory("excise-split-").FullName;
        try
        {
            using var document = PdfDocument.Open(new RawPdf().Build());
            var spec = new SplitDocumentSpecification(SplitDocumentMode.Single);
            PdfDocumentAssembly.Split(document, null, spec, folder, "doc", (_, _) => { });
            var again = () => PdfDocumentAssembly.Split(document, null, spec, folder, "doc", (_, _) => { });
            again.Should().Throw<IOException>().WithMessage("*already in this folder*");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
