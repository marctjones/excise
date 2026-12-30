using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.HiddenContent;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using Excise.Redaction.HiddenContent;
using Excise.TestSupport;
using Xunit;
using static Excise.TestSupport.HiddenPageFixtures;
using static Excise.TestSupport.PdfPieces;

namespace Excise.Redaction.Tests.HiddenContent;

/// <summary>
/// #2688: what is chosen leaves the file, and nothing else does. The saved bytes are searched with
/// <see cref="SavedPdfLeakScanner"/>, which does not use the checks under test.
/// </summary>
public class HiddenContentCleanerTests
{
    private const string Shown = "0 g BT /F1 12 Tf 100 500 Td (Plain words) Tj ET\n";
    private const string Bar = "90 695 200 20 re f\n";
    private const string Box = "/Type /XObject /Subtype /Form /BBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >>";

    private static string Secret(string text = "Quillfeather") => $"BT /F1 12 Tf 100 700 Td ({text}) Tj ET\n";

    [Fact]
    public void CertificateSignatures_AreNotInTheCopy_AndAreCounted()
    {
        const string box = "/Type /Annot /Subtype /Widget /FT /Sig /Rect [50 50 150 70] /F 4";
        var pdf = HiddenFieldFixtures.Pdf("/Fields [10 0 R 11 0 R] /SigFlags 3", ["10 0 R", "11 0 R"],
            Obj($"<< {box} /T (first) /V 12 0 R >>"),
            Obj($"<< {box} /T (second) >>"),
            Obj("<< /Type /Sig /Filter /Adobe.PPKLite /Name (Quillfeather) /ByteRange [0 0 0 0] /Contents <00> >>"));
        Holds(pdf, "Quillfeather").Should().BeTrue();

        var copy = Clean(pdf);

        Holds(copy.Bytes, "Quillfeather").Should().BeFalse();
        copy.SignaturesRemoved.Should().Be(1);
        using var document = PdfDocument.Open(copy.Bytes);
        document.GetAcroForm()!.Fields.Should().HaveCount(2, "an empty box can still be signed");
    }

    // ── Page content ──────────────────────────────────────────────────────

    [Theory]
    [InlineData("1 g ", HiddenContentChoice.BackgroundColoredText)]
    [InlineData("q 3 Tr ", HiddenContentChoice.InvisibleText)]
    [InlineData("q 0 0 50 50 re W n ", HiddenContentChoice.ClippedText)]
    public void HiddenText_LeavesTheFile_AndOnlyWhenChosen(string how, object choice)
    {
        var pdf = Pdf(how + Secret() + (how[0] == 'q' ? "Q " : "") + Shown);

        Clean(pdf, [.. Enum.GetValues<HiddenContentChoice>().Where(c => c != (HiddenContentChoice)choice)])
            .Bytes.Should().Match<byte[]>(b => Holds(b, "Quillfeather"));

        var copy = Clean(pdf, (HiddenContentChoice)choice);
        Holds(copy.Bytes, "Quillfeather").Should().BeFalse();
        Holds(copy.Bytes, "Plain words").Should().BeTrue();
        copy.Removals.Should().Equal(new HiddenContentRemoval((HiddenContentChoice)choice, 1, 0));
        copy.StillThere.Findings.Should().BeEmpty();
        copy.NotRemoved.Should().BeEmpty();
    }

    [Theory]
    [InlineData("(One ) Tj 3 Tr (Quill) Tj 0 Tr (two) Tj")]                  // the pen goes on from the hidden text
    [InlineData("[(One ) -300 (x)] TJ 3 Tr [(Qu) 40 (ill)] TJ 0 Tr (two) Tj")]
    [InlineData("14 TL (One) Tj 3 Tr (Quill) ' 0 Tr (two) Tj")]
    [InlineData("14 TL (One) Tj 3 Tr 5 1 (Quill) \" 0 Tr (two) Tj (three) '")]
    [InlineData("14 TL (One) Tj 3 Tr 5 1 (Quill) \" 0 Tr (two words) ' (three) Tj")] // the spacing stays set
    public void TextAfterRemovedText_StaysWhereItWas(string show)
    {
        var pdf = Pdf($"BT /F1 12 Tf 100 700 Td {show} ET");
        var copy = Clean(pdf, HiddenContentChoice.InvisibleText);

        Holds(copy.Bytes, "Quill").Should().BeFalse();
        Letters(copy.Bytes).Should().Equal(Letters(pdf).Where(l => l.IsShown));
    }

    [Fact]
    public void AWordOfALine_IsTakenOut_AndTheRestStays()
    {
        // White from "Quill" on: the bar lies under the first half only.
        var pdf = Pdf("0 g 100 695 30 20 re f 1 g BT /F1 12 Tf 100 700 Td (Smith Quill) Tj ET");
        Text(Clean(pdf, HiddenContentChoice.BackgroundColoredText).Bytes).Should().StartWith("Smit").And.NotContain("Quill");
    }

    [Theory]
    [InlineData("1 g " + White + "/Mult gs 0.9 0.6 0 rg 90 695 200 20 re f", 0)] // the blend colors the paper around it
    [InlineData("0 g BT /F1 12 Tf 101 700 Td (Shown words) Tj ET 1 g " + White, 1)] // white letters cut into black ones
    [InlineData("7 Tr " + White, 1)]
    public void TextThatWhatShowsDependsOn_Stays(string content, int listed)
    {
        var copy = Clean(Pdf(content), HiddenContentChoice.BackgroundColoredText, HiddenContentChoice.InvisibleText);
        Holds(copy.Bytes, "Quillfeather").Should().BeTrue();
        copy.NotRemoved.Should().HaveCount(listed);
        copy.StillThere.Findings.Should().HaveCount(listed);
    }

    private const string White = "BT /F1 12 Tf 100 700 Td (Quillfeather) Tj ET ";

    [Fact]
    public void CoveredText_IsNeverRemoved()
    {
        var copy = Clean(Pdf(Secret() + "0 g " + Bar), Enum.GetValues<HiddenContentChoice>());
        Holds(copy.Bytes, "Quillfeather").Should().BeTrue();
        copy.StillThere.Findings.Should().ContainSingle().Which.Kind.Should().Be(HiddenContentKind.CoveredText);
        HiddenContentChoices.For(copy.StillThere.Findings[0]).Should().BeNull();
    }

    [Fact]
    public void AScansText_GoesOnlyWhenChosen()
    {
        var pdf = Pages(2, "q 612 0 0 792 0 0 cm /Im0 Do Q 3 Tr " + Secret());
        Holds(Clean(pdf, HiddenContentChoice.InvisibleText).Bytes, "Quillfeather").Should().BeTrue();
        var copy = Clean(pdf, HiddenContentChoice.ScanTextLayer);
        Holds(copy.Bytes, "Quillfeather").Should().BeFalse();
        copy.StillThere.Findings.Should().BeEmpty();
    }

    [Fact]
    public void ScanTextOnABlankPlace_GoesAlone_OrWithAllOfTheScansText()
    {
        var pdf = Pdf("q 612 0 0 792 0 0 cm /Im0 Do Q 3 Tr " + Secret() + "BT /F1 12 Tf 100 300 Td (Honestword) Tj ET");
        // Print, in upright strokes, only where the second line is.
        static ScanPicture Draw(PdfPage page, CancellationToken cancellationToken) => new(
            [.. Enumerable.Range(0, 612 * 792).Select(i => (byte)(791 - i / 612 is >= 300 and < 309 && i % 612 is >= 100 and < 170 && i % 3 == 0 ? 0 : 255))],
            612, 792, 1, new PdfRectangle(0, 0, 612, 792));

        var copy = HiddenContentCleaner.Clean(pdf, new HashSet<HiddenContentChoice> { HiddenContentChoice.ScanTextOnBlank }, drawPage: Draw);
        copy.Removals.Should().Equal(new HiddenContentRemoval(HiddenContentChoice.ScanTextOnBlank, 1, 0));
        Holds(copy.Bytes, "Quillfeather").Should().BeFalse();
        Holds(copy.Bytes, "Honestword").Should().BeTrue();

        copy = HiddenContentCleaner.Clean(pdf, new HashSet<HiddenContentChoice> { HiddenContentChoice.ScanTextLayer }, drawPage: Draw);
        Holds(copy.Bytes, "Quillfeather").Should().BeFalse();
        Holds(copy.Bytes, "Honestword").Should().BeFalse();
    }

    [Fact]
    public void ATransparentPicture_LeavesTheFile_UnlessItShowsSomewhere()
    {
        const string hidden = "q /Clear gs 20 0 0 20 90 650 cm /Im0 Do Q ";
        var copy = Clean(Pdf(Shown + hidden), HiddenContentChoice.TransparentPictures);
        copy.StillThere.Findings.Should().BeEmpty();
        copy.Removals.Should().Equal(new HiddenContentRemoval(HiddenContentChoice.TransparentPictures, 1, 0));
        Encoding.Latin1.GetString(copy.Bytes).Should().NotContain("/Subtype /Image", "nothing draws the picture any more");
        Content(copy.Bytes).Should().Contain("Plain words");

        copy = Clean(Pdf(Shown + hidden + "q 20 0 0 20 90 50 cm /Im0 Do Q"), HiddenContentChoice.TransparentPictures);
        copy.StillThere.Findings.Should().BeEmpty();
        Encoding.Latin1.GetString(copy.Bytes).Should().Contain("/Subtype /Image", "it still shows in the other place");
    }

    [Fact]
    public void ContentOutsideThePage_GoesByKind()
    {
        const string crop = "/CropBox [0 0 612 600] ";
        var pdf = Pages(1, Shown + Secret() + "0 g " + Bar + "q 20 0 0 20 90 650 cm /Im0 Do Q 0 0 1 rg 10 10 30 30 re f", crop);

        var copy = Clean(pdf, HiddenContentChoice.DrawingsOutsidePage);
        copy.StillThere.Findings.Select(f => f.Kind).Should().BeEquivalentTo(
            [HiddenContentKind.TextOutsidePage, HiddenContentKind.PictureOutsidePage]);
        Content(copy.Bytes).Should().NotContain("200 20 re").And.Contain("30 30 re");

        copy = Clean(pdf, HiddenContentChoice.TextOutsidePage, HiddenContentChoice.PicturesOutsidePage, HiddenContentChoice.DrawingsOutsidePage);
        copy.StillThere.Findings.Should().BeEmpty();
        Holds(copy.Bytes, "Quillfeather").Should().BeFalse();
        Encoding.Latin1.GetString(copy.Bytes).Should().NotContain("/Subtype /Image", "nothing draws the picture any more");
        Content(copy.Bytes).Should().Contain("30 30 re").And.Contain("Plain words");
    }

    [Fact]
    public void AClip_StaysWhenThePathThatSetsIt_IsDrawnOutside()
    {
        var copy = Clean(Pages(1, "0 g 90 695 200 20 re W f " + "0 0 600 600 re f", "/CropBox [0 0 612 600] "),
            HiddenContentChoice.DrawingsOutsidePage);
        Content(copy.Bytes).Should().MatchRegex(@"200 20 re\s+W\s+n");
    }

    // ── Forms, which can be drawn more than once ──────────────────────────

    [Fact]
    public void AFormHiddenEveryTime_LosesItsText()
    {
        var copy = Clean(Pages(2, "q 1 0 0 1 5 0 cm /Fm Do Q " + Shown, form: Stream(Box, "3 Tr " + Secret())), HiddenContentChoice.InvisibleText);
        Holds(copy.Bytes, "Quillfeather").Should().BeFalse();
        copy.StillThere.Findings.Should().BeEmpty();
    }

    [Theory]
    [InlineData("/Fm Do q 1 0 0 1 0 -300 cm /Fm Do Q", "")]
    [InlineData("/Fm Do", "/Annots [<< /Type /Annot /Subtype /Stamp /F 4 /Rect [100 100 300 200] /AP << /N 8 0 R >> >>]")]
    public void AFormThatShowsSomewhereElse_IsLeft_AndThatIsSaid(string content, string page)
    {
        var copy = Clean(Pages(1, content, "/CropBox [0 0 612 600] " + page, Stream(Box, Secret())), HiddenContentChoice.TextOutsidePage);
        Holds(copy.Bytes, "Quillfeather").Should().BeTrue();
        copy.Removals.Should().Equal(new HiddenContentRemoval(HiddenContentChoice.TextOutsidePage, 1, 1));
        if (page.Length > 0)
            copy.NotRemoved.Should().ContainSingle();
    }

    // ── Layers ────────────────────────────────────────────────────────────

    [Fact]
    public void ALayerThatIsOff_GoesWithItsName_AndOneThatPrintsStays()
    {
        const string content = "/OC /L BDC 0 g BT /F1 12 Tf 100 700 Td (Quillfeather) Tj ET EMC ";
        var off = Pages(1, content + Shown, catalog: "/OCProperties << /OCGs [9 0 R] /D << /OFF [9 0 R] >> >>");
        var copy = Clean(off, HiddenContentChoice.HiddenLayers);
        Holds(copy.Bytes, "Quillfeather").Should().BeFalse();
        Holds(copy.Bytes, "Draft notes").Should().BeFalse();
        Holds(copy.Bytes, "Plain words").Should().BeTrue();

        var prints = Pages(1, content, layer: "/Usage << /Print << /PrintState /ON >> >>",
            catalog: "/OCProperties << /OCGs [9 0 R] /D << /OFF [9 0 R] /AS [<< /Event /Print /Category [/Print] /OCGs [9 0 R] >>] >> >>");
        copy = Clean(prints, HiddenContentChoice.HiddenLayers);
        Holds(copy.Bytes, "Quillfeather").Should().BeTrue();
        copy.Removals.Should().BeEmpty();
        Holds(Clean(prints, HiddenContentChoice.PrintOnlyLayers).Bytes, "Quillfeather").Should().BeFalse();
    }

    [Fact]
    public void ContentThatShowsBecauseALayerIsOff_StillShows()
    {
        const string groups = "/OCProperties << /OCGs [9 0 R] /D << /OFF [9 0 R] >> >>";
        var pdf = Pages(1, "/OC /L BDC " + Secret() + "EMC /OC /N BDC " + Shown + "EMC", catalog: groups,
            form: Obj("<< /Type /OCMD /OCGs [9 0 R] /P /AllOff >>"), properties: "/N 8 0 R");
        var copy = Clean(pdf, HiddenContentChoice.HiddenLayers);
        Holds(copy.Bytes, "Quillfeather").Should().BeFalse();
        copy.StillThere.Findings.Should().BeEmpty("the other text is as visible as it was");
        Text(copy.Bytes).Should().Contain("Plain words");
    }

    [Fact]
    public void ExtendedLayerContent_CanGoAlone()
    {
        var copy = Clean(UnbalancedFormMarkedContentFixtures.StrayEmc(), HiddenContentChoice.ExtendedLayerContent);
        copy.Removals.Should().Equal(new HiddenContentRemoval(HiddenContentChoice.ExtendedLayerContent, 1, 0));
    }

    // ── Tags ──────────────────────────────────────────────────────────────

    [Fact]
    public void TagsThatSayRemovedText_GoWithIt()
    {
        const string content = "/P << /MCID 0 /ActualText (Quillfeather) >> BDC 3 Tr BT /F1 12 Tf 100 700 Td (abc) Tj ET EMC " +
            "/P << /MCID 1 /ActualText (Visible) >> BDC 0 Tr BT /F1 12 Tf 100 500 Td (def) Tj ET EMC";
        var pdf = Pages(1, content, form: Obj("<< /Type /StructTreeRoot /K [<< /Type /StructElem /S /P /P 8 0 R /Pg 10 0 R /K 0 /Alt (Quillfeather) >> " +
            "<< /Type /StructElem /S /P /P 8 0 R /Pg 10 0 R /K 1 /Alt (Described) >>] >>"), catalog: "/StructTreeRoot 8 0 R");
        var copy = Clean(pdf, HiddenContentChoice.InvisibleText);
        Holds(copy.Bytes, "Quillfeather").Should().BeFalse();
        Holds(copy.Bytes, "Visible").Should().BeTrue();
        Holds(copy.Bytes, "Described").Should().BeTrue();
    }

    // ── Fields and comments ───────────────────────────────────────────────

    private const string Widget = "/Type /Annot /Subtype /Widget /FT /Tx /Rect [50 50 150 70]";

    [Fact]
    public void HiddenFieldsAndComments_Go_AndPrintOnlyOnesStay()
    {
        var pdf = Form(
            $"<< {Widget} /T (salary) /V (Quillfeather) /F 2 >>",
            $"<< {Widget} /T (paper) /V (Printed) /F 36 >>",
            $"<< {Widget} /T (name) /V (Shown) /F 4 >>",
            "<< /Type /Annot /Subtype /Text /Contents (Zanzibar) /Rect [200 200 220 220] /F 2 /Popup 14 0 R >>",
            "<< /Type /Annot /Subtype /Popup /Rect [300 200 400 220] /Parent 13 0 R >>",
            "<< /Type /Annot /Subtype /Text /Contents (An answer to Zanzibar) /IRT 13 0 R /Rect [200 200 220 220] /F 2 >>");

        var copy = Clean(pdf, HiddenContentChoice.HiddenFields, HiddenContentChoice.HiddenComments);

        foreach (var gone in (string[])["salary", "Quillfeather", "Zanzibar"])
            Holds(copy.Bytes, gone).Should().BeFalse(gone);
        using var document = PdfDocument.Open(copy.Bytes);
        document.GetAcroForm()!.Fields.Select(f => f.FullName).Should().Equal("paper", "name");
        document.GetPage(1).GetAnnotations().Should().HaveCount(2);
        copy.StillThere.Findings.Should().ContainSingle().Which.Reason.Should().Be(HiddenItemReason.PrintOnly);
        Holds(Clean(pdf, HiddenContentChoice.PrintOnlyFields).Bytes, "Printed").Should().BeFalse();
    }

    [Fact]
    public void OnlyTheHiddenBoxOfAField_Goes()
    {
        var pdf = Form(["10 0 R"], ["11 0 R", "12 0 R"],
            "<< /FT /Tx /T (name) /V (Ann) /Kids [11 0 R 12 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /Parent 10 0 R /Rect [50 50 150 70] /F 4 >>",
            "<< /Type /Annot /Subtype /Widget /Parent 10 0 R /Rect [50 90 150 110] /F 2 >>");
        var copy = Clean(pdf, HiddenContentChoice.HiddenFields);
        using var document = PdfDocument.Open(copy.Bytes);
        document.GetAcroForm()!.Fields.Should().ContainSingle().Which.Value.Should().Be("Ann");
        document.GetPage(1).GetAnnotations().Should().ContainSingle();
        copy.StillThere.Findings.Should().BeEmpty();
    }

    [Fact]
    public void AParentFieldWithoutBoxes_GoesWithItsValue()
    {
        var pdf = Form(["10 0 R"], ["11 0 R"],
            "<< /FT /Tx /T (salary) /V (Quillfeather) /Kids [11 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /Parent 10 0 R /Rect [50 90 150 110] /F 2 >>");
        Holds(Clean(pdf, HiddenContentChoice.HiddenFields).Bytes, "Quillfeather").Should().BeFalse();
        Holds(Clean(Form(["10 0 R"], [], "<< /FT /Tx /T (salary) /V (Quillfeather) >>"), HiddenContentChoice.HiddenFields).Bytes, "Quillfeather")
            .Should().BeFalse();
    }

    [Fact]
    public void ADynamicXfaForm_KeepsItsHiddenFields_AndSaysSo()
    {
        var pdf = XfaTestForms.BuildPdf(XfaTestForms.Template(
            "<field name=\"Shown\" w=\"2in\" h=\"0.3in\"><ui><textEdit/></ui></field>" +
            "<field name=\"Gone\" presence=\"hidden\" w=\"2in\" h=\"0.3in\"><ui><textEdit/></ui><value><text>Quillfeather</text></value></field>"));
        var copy = Clean(pdf, HiddenContentChoice.HiddenFields);
        copy.Removals.Should().Equal(new HiddenContentRemoval(HiddenContentChoice.HiddenFields, 1, 1));
        copy.NotRemoved.Should().ContainSingle().Which.Carrier.Should().Be("XFA form");
    }

    // ── In the file ───────────────────────────────────────────────────────

    [Fact]
    public void AttachmentsScriptsAndDetails_GoOneByOne()
    {
        byte[] pdf;
        using (var document = PdfDocument.Open(Form(
            "<< /Type /Annot /Subtype /FileAttachment /Rect [50 50 70 70] /FS << /Type /Filespec /F (costs.xlsx) /EF << /F 12 0 R >> >> >>",
            "<< /Type /Annot /Subtype /Link /Rect [90 50 170 70] /A << /S /JavaScript /JS (app.beep\\(\\)) >> >>")))
        {
            document.SetAuthor("Ann Example");
            pdf = document.SaveToBytes();
        }

        Dictionary<HiddenContentChoice, string> all = new()
        {
            [HiddenContentChoice.Scripts] = "app.beep", [HiddenContentChoice.DocumentDetails] = "Ann Example",
            [HiddenContentChoice.Attachments] = "costs.xlsx",
        };
        foreach (var (choice, term) in all)
        {
            var copy = Clean(pdf, choice);
            copy.Removals.Should().Equal(new HiddenContentRemoval(choice, 1, 0));
            Holds(copy.Bytes, term).Should().BeFalse();
            foreach (var other in all.Where(o => o.Key != choice))
                Holds(copy.Bytes, other.Value).Should().BeTrue($"{other.Key} was not chosen");
        }
    }

    // ── The copy ──────────────────────────────────────────────────────────

    [Fact]
    public void TheDocument_IsNotChanged_AndNothingChosenRemovesNothing()
    {
        var pdf = Pdf("1 g " + Secret() + Shown);
        var before = pdf.ToArray();
        Holds(Clean(pdf).Bytes, "Quillfeather").Should().BeTrue();
        Clean(pdf, Enum.GetValues<HiddenContentChoice>());
        pdf.Should().Equal(before);
    }

    [Fact]
    public void AnEncryptedDocument_StaysEncrypted()
    {
        var copy = HiddenContentCleaner.Clean(Pdf("1 g " + Secret() + Shown),
            new HashSet<HiddenContentChoice> { HiddenContentChoice.BackgroundColoredText }, new PdfEncryptionOptions { UserPassword = "pw", OwnerPassword = "pw" });
        using var document = PdfDocument.Open(copy.Bytes, new PdfOpenOptions { UserPassword = "pw" });
        document.IsEncrypted.Should().BeTrue();
        document.GetPage(1).Text.Should().NotContain("Quillfeather").And.Contain("Plain words");
    }

    [Fact]
    public void Clean_ReportsProgress_AndStopsWhenCancelled()
    {
        using var cancel = new CancellationTokenSource();
        var pdf = Pages(3, "1 g " + Secret());
        var seen = new Seen(null);
        HiddenContentCleaner.Clean(pdf, new HashSet<HiddenContentChoice> { HiddenContentChoice.BackgroundColoredText }, progress: seen);
        seen.Done.Should().Equal(Enumerable.Range(1, 9));

        var stop = () => HiddenContentCleaner.Clean(pdf, new HashSet<HiddenContentChoice>(), null, new Seen(cancel), cancel.Token);
        stop.Should().Throw<OperationCanceledException>();
    }

    private sealed class Seen(CancellationTokenSource? cancel) : IProgress<HiddenContentProgress>
    {
        public List<int> Done { get; } = [];

        public void Report(HiddenContentProgress value)
        {
            value.PageCount.Should().Be(9);
            Done.Add(value.PagesDone);
            cancel?.Cancel();
        }
    }

    [Fact]
    public void WhatIsMeantForPaper_AndAScansText_AreNotTickedAtFirst() =>
        Enum.GetValues<HiddenContentChoice>().Where(c => !HiddenContentChoices.IsTickedAtFirst(c)).Should().BeEquivalentTo(
            [HiddenContentChoice.ScanTextLayer, HiddenContentChoice.ScanTextOnBlank, HiddenContentChoice.PrintOnlyFields, HiddenContentChoice.PrintOnlyComments,
             HiddenContentChoice.PrintOnlyLayers, HiddenContentChoice.PrinterMarks]);

    // ── Helpers ───────────────────────────────────────────────────────────

    private static CleanedCopy Clean(byte[] pdf, params HiddenContentChoice[] choices) =>
        HiddenContentCleaner.Clean(pdf, choices.ToHashSet());

    private static bool Holds(byte[] pdf, string term) => SavedPdfLeakScanner.FindTerm(pdf, term).Count > 0;

    private static string Text(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return document.GetPage(1).Text;
    }

    private static string Content(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return Encoding.Latin1.GetString(document.GetPage(1).GetContentStreamBytes());
    }

    private static List<(string Value, double X, double Y, bool IsShown)> Letters(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return [.. document.GetPage(1).Letters.Select(l => (l.Value, Math.Round(l.StartX, 1), Math.Round(l.StartY, 1), !l.IsInvisible))];
    }

    private static byte[] Form(params string[] annotations)
    {
        var numbers = annotations.Select((_, i) => $"{10 + i} 0 R").ToArray();
        return Form([.. numbers.Where((_, i) => annotations[i].Contains("/Widget"))], numbers,
            annotations[0].Contains("/EF") ? [.. annotations, ""] : annotations);
    }

    /// <summary>One page with these objects from number 10 on; an empty one is an embedded file.</summary>
    private static byte[] Form(string[] fields, string[] annotations, params string[] objects) => Build(
    [
        Obj($"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [{string.Join(' ', fields)}] >> >>"),
        Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
        Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Annots [{string.Join(' ', annotations)}] >>"),
        Stream("", ""),
        .. Enumerable.Repeat(Obj("null"), 5),
        .. objects.Select(o => o.Length == 0 ? Stream("/Type /EmbeddedFile", "abc") : Obj(o)),
    ]);
}
