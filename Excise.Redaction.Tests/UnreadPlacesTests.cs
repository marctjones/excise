using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.HiddenContent;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Redaction.Recovery;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Redaction;

/// <summary>
/// A place that may hold text and can't be read is named in the report as not checked, and a healthy one isn't.
/// Whether the data is still in the file is read from the saved bytes.
/// </summary>
public class UnreadPlacesTests
{
    private const string Term = "KESTREL";
    private const string Damaged = "KESTREL in data that is not compressed";
    private static readonly PdfRectangle WordArea = new(60, 690, 300, 730);

    // What Standard takes out whole can't be left unread, so it is kept here.
    private static readonly RedactionOptions KeepAll = RedactionOptions.Default with
    {
        RemoveScripts = false, RemovePieceInfo = false, StripDocumentMetadata = false, KeepAttachments = true,
    };

    /// <summary>The place under test is object 6. Objects 1 to 5 are the catalog, page tree, page, content and font.</summary>
    private static byte[] Build(string[] extra, string catalog = "", string page = "", string resources = "", string drawn = "")
    {
        var objects = new List<string>
        {
            $"<< /Type /Catalog /Pages 2 0 R {catalog} >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> {resources} >> {page} >>",
            RawPdf.Stream($"BT /F1 12 Tf 72 700 Td (KESTREL) Tj 0 -300 Td (Public) Tj ET {drawn}"),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        objects.AddRange(extra);
        return RawPdf.FromObjects(objects);
    }

    private const string Form = "/Type /XObject /Subtype /Form /BBox [0 0 9 9]";

    private static byte[] FileWith(string place, bool damaged)
    {
        string Data(string entries = "", string text = "Nothing here") =>
            damaged ? RawPdf.Stream(Damaged, $"{entries} /Filter /FlateDecode") : RawPdf.Stream(text, entries);
        return place switch
        {
            "comment" => Build([Data(), "<< /Type /Annot /Subtype /Text /Rect [500 100 520 120] /RC 6 0 R >>"], page: "/Annots [7 0 R]"),
            "script" => Build([Data()], catalog: "/OpenAction << /S /JavaScript /JS 6 0 R >>"),
            "metadata" => Build([Data("/Type /Metadata /Subtype /XML", "<a>b</a>")], catalog: "/Metadata 6 0 R"),
            "page metadata" => Build([Data("/Type /Metadata /Subtype /XML", "<a>b</a>")], page: "/Metadata 6 0 R"),
            "program data" => Build([Data()], page: "/PieceInfo << /App << /Private 6 0 R >> >>"),
            "tag" => Build([Data(), "<< /Type /StructTreeRoot /K 8 0 R >>", "<< /Type /StructElem /S /P /P 7 0 R /A 6 0 R >>"],
                catalog: "/StructTreeRoot 7 0 R"),
            "form field" => Build([Data(), "<< /Type /Annot /Subtype /Widget /FT /Tx /T (a) /V 6 0 R /Rect [500 100 520 120] >>"],
                page: "/Annots [7 0 R]", catalog: "/AcroForm << /Fields [7 0 R] >>"),
            "attachment" => Build([Data("/Type /EmbeddedFile"), "<< /Type /Filespec /F (a.txt) /EF << /F 6 0 R >> >>"],
                catalog: "/Names << /EmbeddedFiles << /Names [(a.txt) 7 0 R] >> >>"),
            "pattern" => Build([Data("/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 9 9] /XStep 9 /YStep 9 /Resources << >>", "0 0 5 5 re f")],
                resources: "/Pattern << /P 6 0 R >>"),
            "drawn form" => Build([Data(Form, "0 0 5 5 re f")], resources: "/XObject << /X 6 0 R >>", drawn: "/X Do"),
            "unknown entry" => Build([Data()], catalog: "/Mystery 6 0 R"),
            _ => throw new ArgumentOutOfRangeException(nameof(place)),
        };
    }

    public static TheoryData<string, string> Places => new()
    {
        { "comment", "a comment or link on page 1 (object 6)" },
        { "script", "a script (object 6)" },
        { "program data", "private data of another program on page 1 (object 6)" },
        { "tag", "a tag for screen readers (object 6)" },
        { "form field", "a form field on page 1 (object 6)" },
        { "attachment", "an attachment (object 6)" },
        { "pattern", "another part of the file on page 1 (object 6)" },
        { "drawn form", "another part of the file on page 1 (object 6)" },
        { "unknown entry", "another part of the file (object 6)" },
    };

    [Theory]
    [MemberData(nameof(Places))]
    public void ADamagedPlace_IsNamedByARedaction(string place, string name)
    {
        foreach (var redactArea in new[] { false, true })
        {
            using var document = PdfDocument.Open(FileWith(place, damaged: true));
            var report = redactArea
                ? document.GetPage(1).RedactAreaWithReport(WordArea, KeepAll)
                : document.RedactText(Term, KeepAll);

            Encoding.Latin1.GetString(document.SaveToBytes()).Should().Contain(Damaged, "the place is still in the file");
            report.IsCleanSuccess.Should().BeFalse();
            report.Carriers.Should().ContainSingle(c => c.Carrier == name).Which.RefusedReason.Should().Contain("couldn't be checked");
        }
    }

    /// <summary>The metadata scrub takes out a packet it can't read. Where one stays, it is named.</summary>
    [Theory]
    [InlineData("metadata")]
    [InlineData("page metadata")]
    public void DamagedMetadata_IsRemovedOrNamed(string place)
    {
        foreach (var redactArea in new[] { false, true })
        {
            using var document = PdfDocument.Open(FileWith(place, damaged: true));
            var report = redactArea
                ? document.GetPage(1).RedactAreaWithReport(WordArea, KeepAll)
                : document.RedactText(Term, KeepAll);

            var stays = Encoding.Latin1.GetString(document.SaveToBytes()).Contains(Damaged, StringComparison.Ordinal);
            report.Carriers.Any(c => c.Carrier.StartsWith("XMP metadata", StringComparison.Ordinal)
                                     && c.Carrier.EndsWith("(object 6)", StringComparison.Ordinal)).Should().Be(stays);
        }
    }

    [Theory]
    [MemberData(nameof(Places))]
    public void AHealthyPlace_StaysQuiet(string place, string name)
    {
        using var document = PdfDocument.Open(FileWith(place, damaged: false));

        var report = document.RedactText(Term, KeepAll);

        report.Carriers.Where(c => c.RefusedReason != null).Should().BeEmpty($"{name} was read");
        RedactionCarrierAudit.Inspect(document).Unread.Should().BeEmpty();
    }

    [Fact]
    public void PicturesAndEmptyData_AreNotCalledUnread()
    {
        var pdf = Build([RawPdf.Stream("not a real JPEG", "/Filter /DCTDecode"), RawPdf.Stream("", "/Filter /FlateDecode")],
            catalog: "/Mystery [6 0 R 7 0 R]");
        using var document = PdfDocument.Open(pdf);

        RedactedCopyWholeFileCheck.UnreadRows(document).Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARedactedCopysReport_NamesTheDamagedPlace(bool withTerm)
    {
        using var document = PdfDocument.Open(FileWith("unknown entry", damaged: true));
        document.RedactText(Term, RedactionOptions.Default);
        var request = RedactedCopySafetyRequest.ForTerms(withTerm ? [Term] : [], RedactionOptions.Default);

        const string expected = "Excise could not check 1 place for the redacted text, because its data is damaged or in a form " +
            "Excise can't read: another part of the file (object 6).";
        RedactedCopySafetyPolicy.Evaluate(document, request).Warnings.Should().Contain(expected);

        var path = Path.Combine(Path.GetTempPath(), $"excise-unread-{Guid.NewGuid():N}.pdf");
        try
        {
            File.WriteAllBytes(path, document.SaveToBytes());
            RedactedCopyWholeFileCheck.OfSavedFile(path, null, request).Should().ContainSingle()
                .Which.Should().StartWith("Excise could not check 1 place");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AnUnreadableComment_IsNotCountedAsOneWithText()
    {
        using var document = PdfDocument.Open(FileWith("comment", damaged: true));

        var audit = RedactionCarrierAudit.Inspect(document);

        audit.AnnotationsWithTextCount.Should().Be(0);
        audit.HasUnexaminedCarriers.Should().BeTrue();
        audit.Describe().Should().ContainSingle().Which.Should().StartWith("the text of an annotation on page 1 could not be read");
    }

    [Fact]
    public void Unredact_NamesWhatItCouldNotRead()
    {
        var marks = new List<string>();
        using (var document = PdfDocument.Open(FileWith("drawn form", damaged: true)))
            RedactionMarkDetector.Detect(document, beforePage: null, marks.Add);
        marks.Should().ContainSingle().Which.Should().Contain("on page 1 could not be read");

        const string picture = "/Type /XObject /Subtype /Image /Width 20 /Height 20 /BitsPerComponent 8 /ColorSpace /DeviceGray";
        var pdf = Build([RawPdf.Stream(new string('a', 400), $"{picture} /SMask 7 0 R"), RawPdf.Stream(Damaged, $"{picture} /Filter /FlateDecode")],
            resources: "/XObject << /X 6 0 R >>", drawn: "/X Do");
        var masks = new List<string>();
        using (var document = PdfDocument.Open(pdf))
            ImageLayerRecovery.Scan(document, masks.Add).Should().BeEmpty();
        masks.Should().ContainSingle().Which.Should().Contain("mask of image object 6");

        var report = RecoveryScanner.Scan(Build([RawPdf.Stream(Damaged, "/Filter /FlateDecode"), RawPdf.Stream(Damaged, "/Filter /FlateDecode")],
            catalog: "/Mystery [6 0 R 7 0 R]"));
        report.ChannelsSkipped["Text outside the pages (partial)"].Should().Contain("(object 6)").And.Contain("(object 7)");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HiddenContent_SaysWhenTheDetailsOrAScriptCouldNotBeRead(bool damaged)
    {
        using (var document = PdfDocument.Open(FileWith("metadata", damaged)))
            HiddenContentScanner.Scan(document).IsFileFullyChecked.Should().Be(!damaged);
        using (var document = PdfDocument.Open(FileWith("script", damaged)))
            HiddenContentScanner.Scan(document).Findings.Should().ContainSingle(f => f.Kind == HiddenContentKind.Script)
                .Which.Text.Should().Be(damaged ? "a script whose data could not be read" : "Nothing here");
    }

    [Fact]
    public void AFontThatCannotBeRead_IsNotCalledFreeOfHiddenText()
    {
        var pdf = Build(
            ["<< /Type /Font /Subtype /TrueType /BaseFont /Odd /Encoding /WinAnsiEncoding /FirstChar 32 /LastChar 32 /Widths [500] /FontDescriptor 7 0 R >>",
             "<< /Type /FontDescriptor /FontName /Odd /Flags 4 /FontFile2 8 0 R >>", RawPdf.Stream("not a font", "/Length1 10")],
            resources: "/Font << /F1 5 0 R /F2 6 0 R >>", drawn: "BT /F2 12 Tf 72 300 Td (Other) Tj ET");
        using var document = PdfDocument.Open(pdf);

        var report = RedactedCopySafetyPolicy.Evaluate(document, RedactedCopySafetyRequest.ForTerms([Term], RedactionOptions.Default));

        report.Warnings.Should().Contain("Excise could not read the font Odd on page 1, so it couldn't check that font for hidden text.");
    }
}
