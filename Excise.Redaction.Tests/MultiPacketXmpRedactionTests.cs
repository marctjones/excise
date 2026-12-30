using System.IO;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Operations;
using Excise.Core.Redaction;
using Xunit;

namespace Excise.Core.Tests.Text.Segmentation;

/// <summary>
/// #1129 — a redacted term surviving in a PAGE-level XMP packet.
///
/// <para>§14.3.2 permits a <c>/Metadata</c> stream on any object, not only the
/// catalog. <c>ScrubXmpMetadata</c> used to read only
/// <c>Catalog["Metadata"]</c>, so on a real CDC PDF the term was scrubbed from
/// the catalog packet and left intact in a page packet — mutool read clean,
/// the bytes did not. Found by the redaction benchmark.</para>
/// </summary>
public class MultiPacketXmpRedactionTests
{
    private const string Secret = "Farrar";

    /// <summary>
    /// One page carrying its OWN <c>/Metadata</c> packet with the secret in
    /// <c>dc:title</c>. The catalog has no metadata at all, so a catalog-only
    /// scrub would miss this entirely.
    /// </summary>
    private static byte[] BuildPageLevelXmpPdf()
    {
        var xmp =
            "<?xpacket begin='' id='W5M0MpCehiHzreSzNTczkc9d'?>" +
            "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF " +
            "xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'>" +
            $"<rdf:Description dc:title='{Secret} report' " +
            "xmlns:dc='http://purl.org/dc/elements/1.1/'/></rdf:RDF>" +
            "</x:xmpmeta><?xpacket end='w'?>";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            // The page carries /Metadata 6 0 R -- NOT the catalog.
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Metadata 6 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> /Contents 4 0 R >>",
            "<< /Length 40 >>\nstream\nBT /F1 24 Tf 100 700 Td (public) Tj ET\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            RawPdf.Stream(xmp, "/Type /Metadata /Subtype /XML"),
        ]);
    }

    private static byte[] Save(PdfDocument d)
    {
        using var ms = new MemoryStream();
        d.Save(ms);
        return ms.ToArray();
    }

    [Fact]
    public void Guard_TheSecretIsInThePageLevelPacketToBeginWith()
    {
        var saved = BuildPageLevelXmpPdf();
        SavedPdfLeakScanner.FindTerm(saved, Secret).Should().NotBeEmpty(
            "the fixture must actually place the secret in a page-level packet, " +
            "or this test proves nothing");
    }

    [Fact]
    public void PageLevelXmpPacket_IsScrubbed()
    {
        using var doc = PdfDocument.Open(BuildPageLevelXmpPdf());
        PdfDocumentSanitizer.ScrubTerms(doc, new[] { Secret });

        // Carrier-agnostic, decompressing: if the term survives in ANY packet,
        // catalog or page, this fails.
        SavedPdfLeakScanner.FindTerm(Save(doc), Secret).Should().BeEmpty(
            "§14.3.2 allows /Metadata on any object; the scrub must reach page- " +
            "and XObject-level packets, not just the catalog's (#1129)");
    }
}
