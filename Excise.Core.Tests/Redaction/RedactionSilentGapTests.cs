using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Redaction;

/// <summary>
/// #2655-#2662: places a redaction left something in the saved file and reported success.
/// Every leak assertion reads the saved bytes.
/// </summary>
public class RedactionSilentGapTests
{
    private static readonly PdfRectangle WordArea = new(60, 690, 300, 730);

    // Objects 1 to 5 are the catalog, page tree, page, content and font.
    private static byte[] Build(string[] extra, string catalog = "", string page = "", string pages = "",
        string content = "BT /F1 12 Tf 72 700 Td (KESTREL) Tj 0 -300 Td (Public) Tj ET",
        string resources = "", string trailer = "")
    {
        var objects = new List<string>
        {
            $"<< /Type /Catalog /Pages 2 0 R {catalog} >>",
            $"<< /Type /Pages /Kids [3 0 R] /Count 1 {pages} >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R {(pages.Contains("/Resources") ? "" : $"/Resources << /Font << /F1 5 0 R >> {resources} >>")} {page} >>",
            Stream("", content),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        objects.AddRange(extra);
        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R {trailer} >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(pdf.ToString());
    }

    private static string Stream(string dict, string body) =>
        $"<< {dict} /Length {body.Length} >>\nstream\n{body}\nendstream";

    private static (byte[] Saved, RedactionReport Report) RedactWord(byte[] pdf, RedactionOptions? options = null)
    {
        using var doc = PdfDocument.Open(pdf);
        var report = doc.RedactText("KESTREL", options ?? RedactionOptions.Default);
        return (doc.SaveToBytes(), report);
    }

    private static (byte[] Saved, RedactionReport Report) RedactArea(byte[] pdf, PdfRectangle area)
    {
        using var doc = PdfDocument.Open(pdf);
        var report = doc.GetPage(1).RedactAreaWithReport(area, RedactionOptions.Default);
        return (doc.SaveToBytes(), report);
    }

    [Fact]
    public void AnAttachmentSeveralEntriesPointTo_IsRemovedThroughAllOfThem()
    {
        string Spec(string name) => $"<< /Type /Filespec /F ({name}) /EF << /F 6 0 R >> >>";
        var pdf = Build(
            [Stream("/Type /EmbeddedFile", "PAYLOADSECRET"), Spec("a.bin"), Spec("b.bin"), Spec("c.bin"),
             "<< /Type /StructTreeRoot /K 11 0 R >>",
             "<< /Type /StructElem /S /P /P 10 0 R /AF [8 0 R 9 0 R] >>"],
            catalog: "/Names << /EmbeddedFiles << /Names [(a.bin) 7 0 R] >> >> /StructTreeRoot 10 0 R");

        SavedPdfLeakScanner.FindTerm(RedactWord(pdf).Saved, "PAYLOADSECRET").Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(RedactArea(pdf, WordArea).Saved, "PAYLOADSECRET").Should().BeEmpty();
    }

    private const string ImageDict = "/Type /XObject /Subtype /Image /Width 24 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray";
    private const string Pixels = "PIXELSECRETPIXELSECRET!!";

    [Fact]
    public void AnImageAnAnnotationStillDraws_IsReportedByAnAreaRedaction()
    {
        var pdf = Build(
            [Stream(ImageDict, Pixels),
             "<< /Type /Annot /Subtype /Stamp /Rect [400 100 500 200] /AP << /N 8 0 R >> >>",
             Stream("/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << /XObject << /Im 6 0 R >> >>", "q 100 0 0 100 0 0 cm /Im Do Q")],
            page: "/Annots [7 0 R]", resources: "/XObject << /Im 6 0 R >>",
            content: "q 200 0 0 200 72 500 cm /Im Do Q");
        var area = new PdfRectangle(72, 500, 150, 700);

        var (saved, report) = RedactArea(pdf, area);
        SavedPdfLeakScanner.FindTerm(saved, Pixels).Should().NotBeEmpty("sanity: the stamp still draws the original");
        report.IsCleanSuccess.Should().BeFalse();
        report.Carriers.Should().Contain(c => c.RefusedReason != null && c.Carrier.Contains("image"));

        // The app drops that report and reads the safety report.
        using var doc = PdfDocument.Open(pdf);
        doc.GetPage(1).RedactArea(area, RedactionOptions.Default);
        RedactedCopySafetyPolicy.Evaluate(doc, RedactedCopySafetyRequest.ForAreas([], RedactionOptions.Default))
            .Warnings.Should().Contain(w => w.Contains("image"));
    }

    [Fact]
    public void AFormInheritedFromThePageTree_IsNotKeptInSilence()
    {
        var pdf = Build(
            [Stream("/Type /XObject /Subtype /Form /BBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> /XObject << /Im 7 0 R >> >>",
                "BT /F1 12 Tf 72 700 Td (KESTREL) Tj ET q 200 0 0 20 72 700 cm /Im Do Q"),
             Stream(ImageDict, Pixels)],
            pages: "/Resources << /XObject << /Fx 6 0 R >> >>", content: "/Fx Do");

        foreach (var (saved, report) in new[] { RedactArea(pdf, WordArea), RedactWord(pdf) })
        {
            // Removed, or named in the report: never kept in silence.
            if (SavedPdfLeakScanner.FindTerm(saved, "KESTREL").Concat(SavedPdfLeakScanner.FindTerm(saved, Pixels)).Any())
                report.IsCleanSuccess.Should().BeFalse();
        }
    }

    [Fact]
    public void AnXfaPacketSomethingElseUses_IsNotReportedAsRemoved()
    {
        var pdf = Build([Stream("", "<xdp>KESTREL</xdp>")],
            catalog: "/AcroForm << /Fields [] /XFA 6 0 R >> /OtherApp 6 0 R");

        var (saved, report) = RedactArea(pdf, WordArea);
        SavedPdfLeakScanner.FindTerm(saved, "KESTREL").Should().NotBeEmpty("sanity: the other entry keeps the packet");
        report.Carriers.Should().Contain(c => c.RefusedReason != null && c.Carrier.Contains("XFA"));
    }

    [Fact]
    public void MetadataOfAPage_GoesWithTheDocuments()
    {
        var pdf = Build([Stream("/Type /Metadata /Subtype /XML", "<x:xmpmeta>PAGESECRET</x:xmpmeta>")], page: "/Metadata 6 0 R");

        SavedPdfLeakScanner.FindTerm(RedactArea(pdf, WordArea).Saved, "PAGESECRET").Should().BeEmpty();
    }

    [Fact]
    public void ATermWrittenWithCharacterCodesInXmp_IsCut()
    {
        var pdf = Build([Stream("/Type /Metadata /Subtype /XML", "<x:xmpmeta><a>of KE&#x53;TREL &amp; Co</a></x:xmpmeta>")], page: "/Metadata 6 0 R");

        var (saved, _) = RedactWord(pdf, RedactionOptions.Default with { StripDocumentMetadata = false });
        SavedPdfLeakScanner.FindTerm(saved, "KE&#x53;TREL").Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(saved, "&amp; Co").Should().NotBeEmpty("the rest of the packet stays as it was written");
    }

    [Theory]
    [InlineData("/FT /Ch /Ff 2097152 /Opt [(KESTREL) (Other)] /V [(KESTREL) (Other)]", null)]
    [InlineData("/FT /Tx /V (plain) /RV 7 0 R", "<body><p>KESTREL</p></body>")]
    [InlineData("/FT /Tx /V (plain) /RV (<p>KE&#83;TREL</p>)", null)]
    public void AFieldValueStoredAnotherWay_IsCut(string field, string? stream)
    {
        var pdf = Build(
            [$"<< /Type /Annot /Subtype /Widget /T (f) /Rect [72 100 300 200] {field} >>", Stream("", stream ?? "")],
            catalog: "/AcroForm << /Fields [6 0 R] >>", page: "/Annots [6 0 R]");

        var (saved, _) = RedactWord(pdf);
        SavedPdfLeakScanner.FindTerm(saved, "KESTREL").Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(saved, "KE&#83;TREL").Should().BeEmpty();
    }

    [Fact]
    public void ACommentsRichTextStream_IsCut()
    {
        var pdf = Build(
            ["<< /Type /Annot /Subtype /Text /Rect [500 100 520 120] /Contents (plain) /RC 7 0 R >>", Stream("", "<body><p>KESTREL</p></body>")],
            page: "/Annots [6 0 R]");

        SavedPdfLeakScanner.FindTerm(RedactWord(pdf).Saved, "KESTREL").Should().BeEmpty();
    }

    [Fact]
    public void ReplacementTextLinkedByASingleReference_IsClearedByAnAreaRedaction()
    {
        var pdf = Build(
            ["<< /Type /StructTreeRoot /K 7 0 R >>",
             "<< /Type /StructElem /S /Span /P 6 0 R /Pg 3 0 R /K << /Type /MCR /Pg 3 0 R /MCID 0 >> /Alt (ALTSECRET) >>"],
            catalog: "/MarkInfo << /Marked true >> /StructTreeRoot 6 0 R",
            content: "/Span << /MCID 0 >> BDC BT /F1 12 Tf 72 700 Td (KESTREL) Tj ET EMC");

        SavedPdfLeakScanner.FindTerm(RedactArea(pdf, WordArea).Saved, "ALTSECRET").Should().BeEmpty();
    }

    [Fact]
    public void MarkedContentTextInASeparateObject_IsCut()
    {
        var pdf = Build(["<< /Inner 7 0 R >>", "<< /ActualText (KESTREL) >>"],
            resources: "/Properties << /P1 6 0 R >>",
            content: "/Span /P1 BDC BT /F1 12 Tf 72 700 Td (KESTREL) Tj ET EMC");

        SavedPdfLeakScanner.FindTerm(RedactWord(pdf).Saved, "KESTREL").Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(RedactArea(pdf, WordArea).Saved, "KESTREL").Should().BeEmpty();
    }

    [Fact]
    public void AKeptTextFileInUnmarkedUtf16_IsCut()
    {
        var utf16 = Encoding.Latin1.GetString(Encoding.Unicode.GetBytes("for KESTREL only"));
        var pdf = Build(
            [Stream("/Type /EmbeddedFile", utf16), "<< /Type /Filespec /F (a.txt) /EF << /F 6 0 R >> >>"],
            catalog: "/Names << /EmbeddedFiles << /Names [(a.txt) 7 0 R] >> >>");

        var (saved, report) = RedactWord(pdf, RedactionOptions.Default with { KeepAttachments = true });
        Encoding.Latin1.GetString(saved).Should().NotContain(Encoding.Latin1.GetString(Encoding.Unicode.GetBytes("KESTREL")))
            .And.Contain(Encoding.Latin1.GetString(Encoding.Unicode.GetBytes(" only")), "the rest of the file stays readable");
        report.Attachments.Should().ContainSingle(a => a.Disposition == AttachmentDisposition.KeptTermRemoved);
    }

    [Fact]
    public void AKeptAttachmentsOtherVersion_IsSearchedToo()
    {
        var pdf = Build(
            [Stream("/Type /EmbeddedFile", "harmless"), Stream("/Type /EmbeddedFile", "for KESTREL only"),
             "<< /Type /Filespec /F (a.txt) /EF << /F 6 0 R /Unix 7 0 R >> >>"],
            catalog: "/Names << /EmbeddedFiles << /Names [(a.txt) 8 0 R] >> >>");

        var (saved, _) = RedactWord(pdf, RedactionOptions.Default with { KeepAttachments = true });
        SavedPdfLeakScanner.FindTerm(saved, "KESTREL").Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(saved, "harmless").Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("/RC (<p>note</p>)")]
    [InlineData("/Contents 7 0 R")]
    public void AnAreaRedactionReport_ListsCommentsItDidNotCheck(string text)
    {
        var pdf = Build(
            [$"<< /Type /Annot /Subtype /Text /Rect [500 100 520 120] {text} >>", "(note)"], page: "/Annots [6 0 R]");
        using (var doc = PdfDocument.Open(pdf))
            RedactionCarrierAudit.Inspect(doc).AnnotationsWithTextCount.Should().Be(1);

        var (_, report) = RedactArea(pdf, WordArea);
        report.IsCleanSuccess.Should().BeFalse();
        report.Carriers.Should().Contain(c => c.RefusedReason != null && c.RefusedReason.Contains("annotation"));
    }

    [Fact]
    public void ARedactedCopy_GetsItsOwnFileId()
    {
        var pdf = Build([], trailer: "/ID [<4B45535452454C> <4B45535452454C>]");

        foreach (var saved in new[] { RedactWord(pdf).Saved, RedactArea(pdf, WordArea).Saved })
            Encoding.Latin1.GetString(saved).Should().NotContain("4B45535452454C").And.Contain("/ID");
        using var untouched = PdfDocument.Open(pdf);
        Encoding.Latin1.GetString(untouched.SaveToBytes()).Should().Contain("4B45535452454C", "a plain save keeps the ID");
    }

    /// <summary>The AES-128 key is derived from the ID (§7.6.4.3), so the copy must be keyed from its new one.</summary>
    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes128)]
    [InlineData(PdfEncryptionAlgorithm.Aes256)]
    public void AnEncryptedCopyWithItsNewId_StillOpens(PdfEncryptionAlgorithm algorithm)
    {
        byte[] encrypted;
        using (var plain = PdfDocument.Open(Build([])))
            encrypted = plain.SaveToBytes(new PdfEncryptionOptions
            {
                UserPassword = "pw", OwnerPassword = "pw", Algorithm = algorithm,
            });

        byte[] saved, plainSave;
        using (var document = PdfDocument.Open(encrypted, new PdfOpenOptions { UserPassword = "pw" }))
        {
            document.RedactText("KESTREL", RedactionOptions.Default);
            saved = document.SaveToBytes(document.GetReEncryptionOptions("pw")!);
            plainSave = document.SaveToBytes();
        }

        foreach (var copy in new[] { saved, plainSave })
        {
            using var reopened = PdfDocument.Open(copy, new PdfOpenOptions { UserPassword = "pw" });
            reopened.IsEncrypted.Should().Be(copy == saved);
            reopened.GetPage(1).Text.Should().Contain("Public").And.NotContain("KESTREL");
            if (MutoolTextOracle.IsAvailable)
                MutoolTextOracle.ExtractAllPages(copy, copy == saved ? "pw" : null)
                    .Should().Contain("Public").And.NotContain("KESTREL");
        }
    }
}
