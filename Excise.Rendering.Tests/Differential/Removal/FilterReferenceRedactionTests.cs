using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Filters;
using Excise.Objects.Primitives;
using Excise.Redaction;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Removal;

/// <summary>
/// Text in a stream whose /Filter is an object of its own (ISO 32000-2 §7.3.8.2). Read as unfiltered, the stream
/// showed no text, so redaction left the words in place. mutool reads the saved file, not Excise.
/// </summary>
[Trait("Kind", "Oracle")]
public class FilterReferenceRedactionTests
{
    private const string Term = "SECRETWORD";

    [Theory]
    [InlineData("content", false)]
    [InlineData("content", true)]
    [InlineData("second content", false)]
    [InlineData("second content", true)]
    [InlineData("form", false)]
    [InlineData("form", true)]
    public void TheWordLeavesTheFile(string where, bool byArea)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            var source = Build(where);
            File.WriteAllBytes(path, source);
            MutoolTextExtractor.ExtractPage(path, 1).Should().Contain(Term, "otherwise the test shows nothing");

            using (var document = PdfDocument.Open(source))
            {
                var report = byArea
                    ? document.GetPage(1).RedactAreaWithReport(new PdfRectangle(0, 80, 400, 200), RedactionOptions.Default)
                    : document.RedactText(Term, RedactionOptions.Default);
                File.WriteAllBytes(path, document.SaveToBytes());
                var left = MutoolTextExtractor.ExtractPage(path, 1);
                left.Should().NotContain(Term, $"the report was: {report}");
                left.Should().Contain("Kept", "words that were not marked stay");
            }
        }
        finally { File.Delete(path); }
    }

    /// <summary>The word at the top, and below it, in the same stream or in a plain one, a line to keep.</summary>
    private static byte[] Build(string where)
    {
        const string secret = "BT /F 14 Tf 20 150 Td (Name: " + Term + ") Tj ET\n", kept = "BT /F 14 Tf 20 30 Td (Kept words stay here) Tj ET\n";
        using var document = PdfDocument.CreateNew();
        var page = document.Pages.AddBlank(400, 200);
        var fonts = new PdfDictionary
        {
            ["F"] = new PdfDictionary { ["Type"] = new PdfName("Font"), ["Subtype"] = new PdfName("Type1"), ["BaseFont"] = new PdfName("Helvetica") },
        };
        var resources = new PdfDictionary { ["Font"] = fonts };
        page.Dictionary["Resources"] = resources;
        switch (where)
        {
            case "content":
                page.Dictionary["Contents"] = Packed(secret + kept, new PdfDictionary());
                break;
            case "second content":
                page.Dictionary["Contents"] = new PdfArray(Plain(kept), Packed(secret, new PdfDictionary()));
                break;
            default:
                var form = Packed(secret, new PdfDictionary
                {
                    ["Type"] = new PdfName("XObject"),
                    ["Subtype"] = new PdfName("Form"),
                    ["BBox"] = new PdfArray(new PdfInteger(0), new PdfInteger(0), new PdfInteger(400), new PdfInteger(200)),
                    ["Resources"] = new PdfDictionary { ["Font"] = fonts },
                });
                resources["XObject"] = new PdfDictionary { ["X"] = form };
                page.Dictionary["Contents"] = Plain(kept + "/X Do\n");
                break;
        }
        return document.SaveToBytes();

        PdfReference Plain(string text) => document.AddIndirectObject(new PdfStream(Encoding.ASCII.GetBytes(text)));

        PdfReference Packed(string text, PdfDictionary entries)
        {
            var stream = new PdfStream(entries, BasicStreamFilters.EncodeFlate(Encoding.ASCII.GetBytes(text)));
            stream["Filter"] = document.AddIndirectObject(new PdfName("FlateDecode"));
            return document.AddIndirectObject(stream);
        }
    }
}
