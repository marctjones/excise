using System.Collections.Generic;
using System.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.HiddenContent;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;
using static Excise.Core.Tests.Text.Segmentation.FormXObjectRedactionTests;

namespace Excise.Core.Tests.HiddenContent;

/// <summary>#2687, #2697: what a page draws and does not show. Text is 12 pt Helvetica.</summary>
public class HiddenPageContentTests
{
    private const string Secret = "BT /F1 12 Tf 100 700 Td (SECRET WORD) Tj ET\n";
    private const string Bar = "90 695 200 20 re f\n";
    private const string Box = "/Type /XObject /Subtype /Form /BBox [0 0 612 792] ";

    // ── Text ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("0 g " + Bar, "Covered by a black shape.")]
    [InlineData("1 g " + Bar, "Covered by a white shape.")]
    [InlineData("1 0 0 rg " + Bar, "Covered by a colored shape.")]
    [InlineData("20 w 0 G 90 705 m 300 705 l S\n", "Covered by a black shape.")] // a thick line
    [InlineData("q 200 0 0 20 90 695 cm /Im0 Do Q\n", "Covered by a picture.")]
    [InlineData("/Mult gs 0 g " + Bar, "Covered by a black shape.")] // black times anything is black
    public void CoveredText_IsFound_WithWhatCoversIt(string cover, string reason)
    {
        var finding = ScanPage(Secret + cover).Findings.Should().ContainSingle().Subject;

        finding.Kind.Should().Be(HiddenContentKind.CoveredText);
        finding.Group.Should().Be(HiddenContentGroup.Text);
        finding.Text.Should().Be("SECRET WORD");
        finding.Explanation.Should().Be(reason);
        finding.PageNumber.Should().Be(1);
        finding.Area!.Value.Left.Should().BeApproximately(100, 1);
        finding.Area!.Value.Bottom.Should().BeInRange(690, 701);
    }

    [Theory]
    [InlineData("0 g " + Bar + "1 g " + Secret)]                      // white on black
    [InlineData("/Half gs 0 g " + Bar, true)]                          // see-through
    [InlineData("/Mult gs 1 1 0 rg " + Bar, true)]                     // a highlighter
    [InlineData("0 g 90 706 200 1 re f\n", true)]                      // struck through
    [InlineData("0 g 90 695 200 20 re 80 685 220 40 re f*\n", true)]   // a frame around it
    [InlineData("q 0 0 50 50 re W n 0 g " + Bar + "Q\n", true)]        // the bar is clipped away
    [InlineData("q 200 0 0 20 90 695 cm /Masked Do Q\n", true)]        // a picture with holes
    [InlineData("q 200 0 0 20 90 695 cm /Im0 Do Q\n1 g " + Secret)]    // white on a picture: not known
    [InlineData("0.4 g " + Secret)]
    [InlineData("q 7 Tr " + Secret + "0 0 1 rg " + Bar + "Q")]         // letters cut out of a blue bar
    [InlineData("0 G 4 w 1 Tr " + Secret + "1 g 0 Tr " + Secret)]      // white letters with a black outline
    [InlineData("0 G 1 w 90 704 m 300 704 l S 0 g " + Secret)]         // black letters across a black line
    [InlineData("0 g 90 695 m 90 715 l 85 705 l f\n", true)]           // a shape beside it
    public void TextThatShows_IsNotReported(string content, bool secretFirst = false) =>
        ScanPage((secretFirst ? Secret : "") + content).Findings.Should().BeEmpty();

    [Fact]
    public void OnlyTheCoveredWord_IsReported() =>
        ScanPage("BT /F1 12 Tf 100 700 Td (Name: James on file) Tj ET 0 g 137 695 39 20 re f")
            .Findings.Should().ContainSingle().Which.Text.Should().Be("James");

    [Theory]
    [InlineData("1 g " + Secret)]                                      // white on paper
    [InlineData("0.2 g " + Bar + Secret)]
    [InlineData("0 0 0 0 k " + Secret)]
    [InlineData("/Spot cs 0 scn " + Secret)]                           // no ink
    [InlineData("0 g " + Bar + "1 g " + Bar + Secret)]                 // the last thing drawn there is white
    [InlineData("0 g 1 G 1 Tr " + Secret)]                             // a white outline only
    public void TextInTheColorOfItsBackground_IsFound(string content) =>
        ScanPage(content).Findings.Should().ContainSingle().Which.Should()
            .Match<HiddenContentFinding>(f => f.Kind == HiddenContentKind.BackgroundColoredText && f.Text == "SECRET WORD");

    [Theory]
    [InlineData("3 Tr " + Secret, HiddenContentKind.InvisibleText)]
    [InlineData("q 7 Tr " + Secret + "Q 0 0 1 rg 90 600 20 20 re f " + "q 0.9 g " + Bar + "Q", HiddenContentKind.InvisibleText)]
    [InlineData("0.001 0 0 0.001 100 700 cm " + Secret, HiddenContentKind.InvisibleText)]
    [InlineData("/Clear gs " + Secret, HiddenContentKind.InvisibleText)]
    [InlineData("q 0 0 50 50 re W n " + Secret + "Q", HiddenContentKind.ClippedText)]
    public void TextThatDrawsNothing_IsFound(string content, object kind)
    {
        var finding = ScanPage(content).Findings.Should().ContainSingle().Subject;
        finding.Kind.Should().Be((HiddenContentKind)kind);
        finding.Text.Should().Be("SECRET WORD");
    }

    [Fact]
    public void TextInAForm_IsReadLikeThePagesOwn()
    {
        var form = Stream(Box + "/Resources << /Font << /F1 5 0 R >> >>", Secret);
        ScanPage("/Fm Do 0 g " + Bar, form).Findings.Should().ContainSingle()
            .Which.Kind.Should().Be(HiddenContentKind.CoveredText);

        // Covered from inside a form, moved there by its matrix.
        form = Stream(Box + "/Matrix [1 0 0 1 90 695]", "0 g 0 0 200 20 re f");
        ScanPage(Secret + "/Fm Do", form).Findings.Should().ContainSingle()
            .Which.Kind.Should().Be(HiddenContentKind.CoveredText);

        // Cut off by the form's box.
        form = Stream("/Type /XObject /Subtype /Form /BBox [0 0 50 50] /Resources << /Font << /F1 5 0 R >> >>", Secret);
        ScanPage("/Fm Do", form).Findings.Should().ContainSingle()
            .Which.Kind.Should().Be(HiddenContentKind.ClippedText);
    }

    [Fact]
    public void ACommentDrawnOverText_CoversIt_AndASeeThroughOneDoesNot()
    {
        string Rectangle(string content) => "/Annots [<< /Type /Annot /Subtype /Square /F 4 /Rect [90 695 290 715] /AP << /N 8 0 R >> >>]\0" + content;

        ScanPage(Secret, Stream("/Type /XObject /Subtype /Form /BBox [0 0 200 20]", "0 g 0 0 200 20 re f"), Rectangle(""))
            .Findings.Should().ContainSingle().Which.Explanation.Should().Be("Covered by a rectangle.");
        ScanPage(Secret, Stream("/Type /XObject /Subtype /Form /BBox [0 0 200 20]", "0 G 0 0 200 20 re S"), Rectangle(""))
            .Findings.Should().BeEmpty();
    }

    [Fact]
    public void FormCoveredText_IsFoundByTheAuditScan_AndMutoolStillReadsIt()
    {
        var form = Stream(Box + "/Resources << /Font << /F1 5 0 R >> >>", Secret);
        var pdf = Pdf("/Fm Do 0 g " + Bar, form);
        Encoding.Latin1.GetString(pdf).Should().Contain("SECRET WORD");

        using var document = PdfDocument.Open(pdf);
        HiddenTextDetector.Scan(document).Should().ContainSingle()
            .Which.Text.Should().Be("SECRET WORD");

        Excise.TestSupport.OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool is not on PATH");
        MutoolTextOracle.ExtractAllPages(pdf).Should().Contain("SECRET WORD",
            "the word is hidden, not removed: an independent extractor still reads it");
    }

    [Fact]
    public void WhatTheAuditCommandFinds_IsFoundHereToo()
    {
        foreach (var content in (string[])[Secret + "0 g " + Bar, "0 g " + Bar + Secret, "3 Tr " + Secret, Secret + "q 200 0 0 20 90 695 cm /Im0 Do Q"])
        {
            using var document = PdfDocument.Open(Pdf(content));
            HiddenTextDetector.Scan(document).Should().NotBeEmpty();
            HiddenContentScanner.Scan(document).Findings.Should().ContainSingle().Which.Group.Should().Be(HiddenContentGroup.Text);
        }
    }

    [Theory]
    [InlineData("q 612 0 0 792 0 0 cm /Im0 Do Q 3 Tr {0}")]            // invisible text over the picture
    [InlineData("{0} q 612 0 0 792 0 0 cm /Im0 Do Q")]                 // text behind the picture
    [InlineData("q 612 0 0 400 0 0 cm /Im0 Do Q q 612 0 0 392 0 400 cm /Im0 Do Q 3 Tr {0}")] // in strips
    public void TheTextOfAScan_IsOneFinding_ForAllItsPages(string page)
    {
        var lines = string.Concat(Enumerable.Range(0, 40).Select(i => $"BT /F1 9 Tf 60 {40 + 18 * i} Td (Line {i} of the scan) Tj ET\n"));
        var finding = Scan(Pages(3, page.Replace("{0}", lines))).Findings.Should().ContainSingle().Subject;

        finding.Kind.Should().Be(HiddenContentKind.ScanTextLayer);
        finding.Places.Select(p => p.PageNumber).Should().Equal(1, 2, 3);
    }

    [Fact]
    public void InvisibleTextBesideASmallPicture_IsNotAScan() =>
        ScanPage("q 200 0 0 20 90 695 cm /Im0 Do Q 3 Tr " + Secret).Findings.Should().ContainSingle()
            .Which.Kind.Should().Be(HiddenContentKind.InvisibleText);

    [Fact]
    public void TheSameHiddenWordsOnEveryPage_AreOneFinding()
    {
        var finding = Scan(Pages(3, "1 g " + Secret)).Findings.Should().ContainSingle().Subject;
        finding.Places.Select(p => p.PageNumber).Should().Equal(1, 2, 3);
    }

    [Fact]
    public void TextInTwoPlaces_IsTwoFindings_AndALotIsNotAFlood()
    {
        ScanPage("1 g BT /F1 12 Tf 100 700 Td (ONE) Tj ET BT /F1 12 Tf 100 300 Td (TWO) Tj ET")
            .Findings.Select(f => f.Text).Should().Equal("ONE", "TWO");

        var scattered = string.Concat(Enumerable.Range(0, 400).Select(i =>
            $"BT /F1 4 Tf {20 + i * 137 % 560} {20 + i * 211 % 740} Td (w{i}) Tj ET\n"));
        ScanPage("1 g " + scattered).Findings.Count.Should().BeInRange(2, 51, "the rest is one more");
    }

    // ── Layers ────────────────────────────────────────────────────────────

    private const string LayerOff = "/OCProperties << /OCGs [9 0 R] /D << /OFF [9 0 R] >> >>";

    [Theory]
    [InlineData("/OC /L BDC {0} EMC")]
    [InlineData("/OC /L BDC /Span BMC EMC {0} EMC")]
    [InlineData("/Fm Do")]
    public void ContentInALayerThatIsOff_IsOneFinding_WithItsNameAndPages(string content)
    {
        var finding = Scan(Pages(2, content.Replace("{0}", Secret + Bar), catalog: LayerOff,
            form: Stream(Box + "/OC 9 0 R /Resources << /Font << /F1 5 0 R >> >>", Secret))).Findings.Should().ContainSingle().Subject;

        finding.Kind.Should().Be(HiddenContentKind.LayerNotShown);
        finding.Name.Should().Be("Draft notes");
        finding.Places.Select(p => p.PageNumber).Should().Equal(1, 2);
        finding.Area!.Value.Left.Should().BeInRange(89, 101);
    }

    [Fact]
    public void ALayerThatPrintsOnly_IsItsOwnKind()
    {
        const string usage = "/OCProperties << /OCGs [9 0 R] /D << /OFF [9 0 R] " +
            "/AS [<< /Event /Print /Category [/Print] /OCGs [9 0 R] >>] >> >>";
        var pdf = Pages(1, "/OC /L BDC " + Secret + " EMC", catalog: usage, layer: "/Usage << /Print << /PrintState /ON >> >>");
        Scan(pdf).Findings.Should().ContainSingle().Which.Kind.Should().Be(HiddenContentKind.LayerOnlyPrinted);
    }

    [Fact]
    public void AnEmptyOrVisibleLayer_IsNotReported()
    {
        Scan(Pages(1, "/OC /L BDC EMC", catalog: LayerOff)).Findings.Should().BeEmpty();
        Scan(Pages(1, "/OC /L BDC " + Secret + " EMC", catalog: "/OCProperties << /OCGs [9 0 R] /D << >> >>")).Findings.Should().BeEmpty();
    }

    [Fact]
    public void ALayerThatIsOff_CoversNothing() =>
        Scan(Pages(1, Secret + "/OC /L BDC 0 g " + Bar + " EMC", catalog: LayerOff)).Findings.Should().ContainSingle()
            .Which.Group.Should().Be(HiddenContentGroup.Layers);

    [Fact]
    public void ExtendedLayerContent_IsReportedWhereTheViewChangesAnything()
    {
        Kinds(UnbalancedFormMarkedContentFixtures.StrayEmc()).Should()
            .BeEquivalentTo([HiddenContentKind.LayerNotShown, HiddenContentKind.ExtendedLayerContent]);
        Kinds(UnbalancedFormMarkedContentFixtures.GroupCrossing()).Should()
            .BeEquivalentTo([HiddenContentKind.LayerNotShown, HiddenContentKind.ExtendedLayerContent]);
        // Hidden in every viewer; and a form that draws itself ends.
        Kinds(UnbalancedFormMarkedContentFixtures.UnclosedHiddenSpan()).Should().Equal(HiddenContentKind.LayerNotShown);
        Kinds(UnbalancedFormMarkedContentFixtures.SelfInvokingFormInHiddenContent()).Should().BeEmpty();

        static IEnumerable<HiddenContentKind> Kinds(byte[] pdf) => Scan(pdf).Findings.Select(f => f.Kind);
    }

    // ── Outside the page ──────────────────────────────────────────────────

    private const string Crop = "/CropBox [0 0 612 600] ";

    [Fact]
    public void ContentOutsideTheVisiblePage_IsReportedByKind()
    {
        var findings = ScanPage(Secret + "0 g " + Bar + "q 20 0 0 20 90 650 cm /Im0 Do Q", page: Crop).Findings;

        findings.Select(f => f.Kind).Should().BeEquivalentTo(
            [HiddenContentKind.TextOutsidePage, HiddenContentKind.DrawingOutsidePage, HiddenContentKind.PictureOutsidePage]);
        findings.Should().OnlyContain(f => f.Group == HiddenContentGroup.OutsidePage && f.PageNumber == 1);
        findings.Single(f => f.Kind == HiddenContentKind.TextOutsidePage).Text.Should().Be("SECRET WORD");
    }

    [Fact]
    public void ContentPartlyOutside_IsVisible() =>
        ScanPage("0 g 90 590 200 60 re f BT /F1 40 Tf 100 590 Td (EDGE) Tj ET 1 g", page: Crop).Findings
            .Should().NotContain(f => f.Group == HiddenContentGroup.OutsidePage);

    [Fact]
    public void ContentOutside_IsFoundInsideForms() =>
        ScanPage("/Fm Do", Stream(Box + "/Resources << /Font << /F1 5 0 R >> >>", Secret), page: Crop).Findings
            .Should().ContainSingle().Which.Kind.Should().Be(HiddenContentKind.TextOutsidePage);

    [Fact]
    public void PrintersMarks_AreOneFindingForTheDocument()
    {
        var marks = string.Concat(Enumerable.Range(0, 30).Select(i => $"{10 + i * 20} 610 m {10 + i * 20} 640 l S\n"));
        var findings = Scan(Pages(3, marks + "BT /F1 8 Tf 20 650 Td (book.indd {page}) Tj ET", page: Crop + "/TrimBox [20 20 592 580] ")).Findings;

        findings.Select(f => f.Kind).Should().BeEquivalentTo([HiddenContentKind.PrinterMarks, HiddenContentKind.TextOutsidePage]);
        findings.Should().OnlyContain(f => f.Places.Count == 3, "the line beside every page differs in its number only");
    }

    // ── Fonts with odd measurements (#2739) ───────────────────────────────

    // The letter is 6 by 7 points. The font's matrix makes its cell 120 points tall.
    private const string TallFont = "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 60 70] /FontMatrix [0.01 0 0 0.01 0 0] " +
        "/FirstChar 65 /LastChar 65 /Widths [60] /Encoding << /Differences [65 /A] >> /CharProcs << /A 8 0 R >> >>";
    private static readonly byte[] Letter = Stream("", "60 0 0 0 60 70 d1 0 0 50 70 re f");

    [Theory]
    [InlineData("q 90 695 200 20 re W n BT /T3 12 Tf 100 700 Td (AAA) Tj ET Q", false)]
    [InlineData("q 90 760 200 20 re W n BT /T3 12 Tf 100 700 Td (AAA) Tj ET Q", true)] // only the cell of the font reaches the area
    [InlineData("q 90 300 200 20 re W n BT /T3 12 Tf 100 700 Td (AAA) Tj ET Q", true)]
    public void TextInAFontThatClaimsToBeTall_IsCutOffOnlyWhenItIs(string content, bool isCutOff) =>
        ScanPage(content, Letter, font: TallFont).Findings.Select(f => f.Kind).Should()
            .Equal(isCutOff ? [HiddenContentKind.ClippedText] : []);

    // ── Text that is not checked (#2740) ──────────────────────────────────

    private const string Words = "BT /F1 12 Tf 10 10 Td (SECRET) Tj ET";
    private const string Lines = "0 0 5 5 re f";
    private const string Tiling = "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 100 50] /XStep 100 /YStep 50 /Resources << /Font << /F1 5 0 R >> >>";
    private const string Group = Box + "/Group << /S /Transparency /CS /DeviceGray >> /Resources << /Font << /F1 5 0 R >> >>";

    [Theory]
    [InlineData("/Pattern cs /P scn 0 0 300 300 re f", Tiling, Words, true)]
    [InlineData("/Pattern CS /P SCN 0 0 300 300 re S", Tiling, Words, true)]
    [InlineData("/Pattern cs /P scn 0 0 300 300 re f", Tiling, Lines, false)]
    [InlineData("/Pattern cs /P scn 0 g 0 0 300 300 re f", Tiling, Words, false)] // chosen and not used
    [InlineData("/Masked gs 0 0 300 300 re f", Group, Words, true)]
    [InlineData("/Masked gs " + Secret, Group, Words, true)]
    [InlineData("/Masked gs 0 0 300 300 re f", Group, Lines, false)]
    [InlineData("BT /T3 12 Tf 100 700 Td (A) Tj ET", "", "60 0 d0 " + Words, true)]
    [InlineData("BT /T3 12 Tf 100 700 Td (A) Tj ET", "", "60 0 d0 " + Lines, false)]
    public void TextInAPatternAMaskOrADrawnFont_IsSaidToBeUnchecked(string content, string dictionary, string drawn, bool isSaid)
    {
        var report = ScanPage(content, Stream(dictionary, drawn), font: TallFont.Replace("/CharProcs", "/Resources << /Font << /F1 5 0 R >> >> /CharProcs"));

        report.UncheckedDrawing.Should().Equal(isSaid ? [1] : []);
        report.PagesNotFullyChecked.Should().BeEmpty();
    }

    // ── The scan itself ───────────────────────────────────────────────────

    [Fact]
    public void AnOrdinaryPage_HasNoFindings() =>
        ScanPage("0.9 g 0 0 612 792 re f 0 g " + Secret + "0 0 1 rg 50 50 100 100 re f").Should()
            .BeEquivalentTo(new HiddenContentReport([], [], true));

    [Fact]
    public void AFormThatCannotBeRead_IsSaid() =>
        ScanPage("/Fm Do", Stream(Box + "/Filter /NoSuchFilter", "x")).PagesNotFullyChecked.Should().Equal(1);

    [Fact]
    public void ADamagedFile_IsCheckedAsFarAsItCanBe()
    {
        var pdf = Encoding.Latin1.GetString(Pages(2, "1 g " + Secret)).Replace("12 0 R ] >>", "99 0 R ] >>");
        var report = Scan(Encoding.Latin1.GetBytes(pdf));
        report.Findings.Should().ContainSingle();
        report.PagesNotFullyChecked.Should().Equal(2);
        report.IsFileFullyChecked.Should().BeFalse();
    }

    [Fact]
    public void Scan_ReportsEveryPage_AndStopsWhenCancelled()
    {
        using var document = PdfDocument.Open(Pages(3, Secret));
        var seen = new Recorder(null);
        HiddenContentScanner.Scan(document, seen);
        seen.Pages.Should().Equal(1, 2, 3);

        using var cancel = new CancellationTokenSource();
        var stopped = new Recorder(cancel);
        var scan = () => HiddenContentScanner.Scan(document, stopped, cancel.Token);
        scan.Should().Throw<OperationCanceledException>();
        stopped.Pages.Should().Equal(1);
    }

    private sealed class Recorder(CancellationTokenSource? cancel) : IProgress<HiddenContentProgress>
    {
        public List<int> Pages { get; } = [];

        public void Report(HiddenContentProgress value)
        {
            value.PageCount.Should().Be(3);
            Pages.Add(value.PagesDone);
            cancel?.Cancel();
        }
    }

    [Fact]
    public void Scan_SeesUnsavedChanges_AndChangesNothing()
    {
        using var document = PdfDocument.Open(Pdf(Secret));
        HiddenContentScanner.Scan(document).Findings.Should().BeEmpty();
        document.GetPage(1).Dictionary["CropBox"] = new PdfArray([new PdfInteger(0), new PdfInteger(0), new PdfInteger(612), new PdfInteger(600)]);

        var before = Saved();
        HiddenContentScanner.Scan(document).Findings.Should().ContainSingle();
        Saved().Should().Be(before);

        // Every save writes a new /ID at the end.
        string Saved()
        {
            var bytes = Encoding.Latin1.GetString(document.SaveToBytes());
            return bytes[..bytes.LastIndexOf("/ID", StringComparison.Ordinal)];
        }
    }

    // ── Fixtures ──────────────────────────────────────────────────────────

    private static HiddenContentReport ScanPage(string content, byte[]? form = null, string page = "", string font = "null") =>
        Scan(Pages(1, content, page.TrimEnd('\0'), form, font: font));

    private static HiddenContentReport Scan(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return HiddenContentScanner.Scan(document);
    }

    internal static byte[] Pdf(string content, byte[]? form = null, string page = "") => Pages(1, content, page.TrimEnd('\0'), form);

    internal static byte[] Pages(int count, string content, string page = "", byte[]? form = null, string catalog = "",
        string layer = "", string properties = "", string font = "null")
    {
        const int first = 10;
        var objects = new List<byte[]>
        {
            Obj($"<< /Type /Catalog /Pages 2 0 R {catalog} >>"),
            Obj($"<< /Type /Pages /Count {count} /Kids [{string.Concat(Enumerable.Range(0, count).Select(i => $"{first + 2 * i} 0 R "))}] >>"),
            Obj("<< /Type /ExtGState /ca 0 /CA 0 >>"),
            Obj("<< /Type /ExtGState /ca 0.5 >>"),
            Obj(HelveticaFont),
            Stream("/Type /XObject /Subtype /Image /Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray", "x"),
            Stream("/Type /XObject /Subtype /Image /Width 8 /Height 1 /BitsPerComponent 1 /ImageMask true", "x"),
            form ?? Obj("null"),
            Obj($"<< /Type /OCG /Name (Draft notes) {layer} >>"),
        };
        for (var i = 0; i < count; i++)
        {
            objects.Add(Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] {page} /Contents {first + 2 * i + 1} 0 R /Resources << " +
                $"/Font << /F1 5 0 R /T3 {font} >> {(font == "null" ? "" : "/Pattern << /P 8 0 R >>")} /XObject << /Im0 6 0 R /Masked 7 0 R /Fm 8 0 R >> /Properties << /L 9 0 R {properties} >> " +
                $"/ExtGState << /Clear 3 0 R /Half 4 0 R /Mult << /BM /Multiply >> {(font == "null" ? "" : "/Masked << /SMask << /S /Luminosity /G 8 0 R >> >>")} >> " +
                "/ColorSpace << /Spot [/Separation /Gold /DeviceCMYK << /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 0.2 0.8 0.1] /N 1 >>] >> >> >>"));
            objects.Add(Stream("", content.Replace("{page}", (i + 1).ToString())));
        }
        return Build([.. objects]);
    }
}
