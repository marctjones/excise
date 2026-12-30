using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>
/// Parse + round-trip tests for embedded page thumbnails (/Thumb, ISO 32000-2:2020
/// §12.3.4, issue #331). excise parses and preserves the thumbnail stream on save
/// but deliberately does not decode/render it — that's the renderer's job when a
/// thumbnail strip falls back for pages without one.
/// </summary>
public class PdfPageThumbnailTests
{
    [Fact]
    public void ThumbnailStream_NoThumbEntry_ReturnsNull()
    {
        var pdf = MakePdfWithThumbnail(includeThumb: false);
        using var doc = PdfDocument.Open(pdf);

        doc.GetPage(1).ThumbnailStream.Should().BeNull();
    }

    [Fact]
    public void ThumbnailStream_ThumbPresent_ParsesDictionaryAndBytes()
    {
        var pdf = MakePdfWithThumbnail(includeThumb: true);
        using var doc = PdfDocument.Open(pdf);

        var thumb = doc.GetPage(1).ThumbnailStream;
        thumb.Should().NotBeNull();
        thumb!.GetDirectInt("Width").Should().Be(32);
        thumb.GetDirectInt("Height").Should().Be(24);
        thumb.GetDirectNameOrNull("ColorSpace").Should().Be("DeviceGray");
        thumb.DecodedData.Should().Equal(Encoding.ASCII.GetBytes(ThumbnailPixelData));
    }

    [Fact]
    public void ThumbnailStream_RoundTrip_SurvivesSaveAndReopen()
    {
        var pdf = MakePdfWithThumbnail(includeThumb: true);
        using var doc = PdfDocument.Open(pdf);

        var saved = doc.SaveToBytes();
        using var reopened = PdfDocument.Open(saved);

        var thumb = reopened.GetPage(1).ThumbnailStream;
        thumb.Should().NotBeNull();
        thumb!.GetDirectInt("Width").Should().Be(32);
        thumb.GetDirectInt("Height").Should().Be(24);
        thumb.DecodedData.Should().Equal(Encoding.ASCII.GetBytes(ThumbnailPixelData));
    }

    [Fact]
    public void ThumbnailStream_RoundTrip_DoesNotAppearOnPlainDocument()
    {
        var pdf = MakePdfWithThumbnail(includeThumb: false);
        using var doc = PdfDocument.Open(pdf);

        var saved = doc.SaveToBytes();
        using var reopened = PdfDocument.Open(saved);

        reopened.GetPage(1).ThumbnailStream.Should().BeNull();
    }

    // ─── Helper: PDF builder ───────────────────────────────────────────────

    // 32*24 = 768 one-byte gray pixels; using a short repeating ASCII pattern
    // keeps the fixture readable — content correctness isn't the point, byte
    // preservation across save/reopen is.
    private const string ThumbnailPixelData = "THUMBPIXELDATA-32x24-DEVICEGRAY-PLACEHOLDER-BYTES-0123456789";

    private static byte[] MakePdfWithThumbnail(bool includeThumb)
    {
        var thumbEntry = includeThumb ? " /Thumb 4 0 R" : "";
        List<string> objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792]{thumbEntry} >>",
        ];
        if (includeThumb)
            objects.Add(RawPdf.Stream(ThumbnailPixelData, "/Type /XObject /Subtype /Image /Width 32 /Height 24 "
                + "/ColorSpace /DeviceGray /BitsPerComponent 8"));

        return RawPdf.FromObjects(objects);
    }
}
