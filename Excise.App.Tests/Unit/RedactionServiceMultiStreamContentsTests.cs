using System.Linq;
using System.Text;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// #1450: the GUI's click-to-redact area path
/// (<see cref="RedactionService.RedactArea"/>) used to
/// append its visual black-box marker through an untracked
/// <c>page.GetContentStream()</c> / <c>page.SetContentStream(new
/// ContentStream(ops))</c> — no <c>SourceBytes</c>, so the append
/// re-serialized the WHOLE page a second time even though
/// <c>PdfPageRedactionExtensions.RedactArea</c> just did the #1093/#1449
/// hardened splice a few lines earlier. Core's <c>RedactArea</c> now draws
/// the box itself (#1834).
///
/// <para>These tests pin the property that duplicate existed to violate: on a
/// multi-stream <c>/Contents</c> array, a GUI area redaction of one stream's
/// text must not silently delete the OTHER array elements (the pre-#1449
/// behaviour every untracked re-serialize still falls back to), and the
/// redacted term must be gone from the SAVED bytes, not merely from
/// <c>page.Text</c> — CLAUDE.md's standing rule that a redaction test may
/// never rely on <c>ExtractAllText</c> alone.</para>
/// </summary>
public class RedactionServiceMultiStreamContentsTests
{
    private static string StreamText(string body, int y) =>
        $"BT\n/F1 12 Tf\n72 {y} Td\n({body}) Tj\nET\n";

    /// <summary>
    /// A one-page PDF whose <c>/Contents</c> is an ARRAY of streams (ISO
    /// 32000-2 §7.7.3.3), mirroring
    /// <c>Excise.Core.Tests.Content.MultiStreamContentsArrayTests.BuildMultiStreamPdf</c>.
    /// </summary>
    private static byte[] BuildMultiStreamPdf(params string[] streamContents)
    {
        var bodies = streamContents.Select(Encoding.Latin1.GetBytes).ToArray();
        List<string> objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        ];

        const int firstStreamObj = 4;
        var fontObj = firstStreamObj + bodies.Length;
        var streamRefs = string.Join(" ",
            System.Linq.Enumerable.Range(0, bodies.Length).Select(i => $"{firstStreamObj + i} 0 R"));
        objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents [{streamRefs}] /Resources << "
            + $"/Font << /F1 {fontObj} 0 R >> >> >>");
        for (int i = 0; i < bodies.Length; i++)
        {
            objects.Add(RawPdf.Stream(bodies[i]));
        }
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");

        return RawPdf.FromObjects(objects);
    }

    [Fact]
    public void RedactArea_OnFirstStream_KeepsTheSecondStreamAsASeparateArrayElement()
    {
        var stream0 = StreamText("SECRET", 720);
        var stream1 = StreamText("Innocuous", 500);
        var sourceBytes = BuildMultiStreamPdf(stream0, stream1);
        // #1769: the missing input-side control. Without it the FindTerm
        // assertion at the end is equally consistent with a scanner that
        // cannot read this hand-built file at all.
        SavedPdfLeakScanner.FindTerm(sourceBytes, "SECRET").Should().NotBeEmpty(
            "input-side control: the term must be findable in the source before the redaction");

        using var doc = PdfDocument.Open(sourceBytes);
        var page = doc.GetPage(1);

        var service = new RedactionService(
            NullLogger<RedactionService>.Instance, new NullLoggerFactory());

        // PdfPageRect.FromContentPoints takes content-stream (bottom-left
        // origin) coordinates directly — a rect over ONLY the first (y=720)
        // line's text, well clear of the second (y=500).
        service.RedactArea(page, PdfPageRect.FromContentPoints(
            page.PageNumber, new PdfRectangle(60, 710, 180, 740)), RedactionOptions.Default);

        var array = doc.Resolve(page.Dictionary["Contents"]) as PdfArray;
        array.Should().NotBeNull();
        array!.Count.Should().Be(2,
            "the GUI area-redaction path must not collapse an untouched multi-stream " +
            "/Contents array to one element — the exact defect #1450 fixes");

        var second = doc.Resolve(array[1]) as PdfStream;
        second.Should().NotBeNull();
        Encoding.Latin1.GetString(second!.DecodedData).Should().StartWith(stream1,
            "the second stream's own operators were never in the redaction area and must " +
            "keep their exact original bytes, not be silently deleted by a fallback collapse");

        // CLAUDE.md: a redaction test may not rely on page.Text/ExtractAllText
        // alone. Carrier-agnostic scan of the SAVED bytes.
        var saved = doc.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, "SECRET").Should().BeEmpty(
            "the redacted term must be gone from every carrier in the saved file");
    }
}
