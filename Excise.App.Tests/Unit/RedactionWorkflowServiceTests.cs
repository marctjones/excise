using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.ViewModels;
using Excise.App.Tests.Utilities;
using Excise.Attachments;
using Excise.Authoring.Editing;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;
using Excise.Redaction.Matching;
using Excise.Redaction;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

public sealed class RedactionWorkflowServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        $"excise-redaction-workflow-{Guid.NewGuid():N}");

    public RedactionWorkflowServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void CaptureMark_ExtractsPreviewWithoutOwningPendingUiState()
    {
        var sourcePath = Path.Combine(_tempDir, "preview.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(sourcePath, "PREVIEWSECRET1288");
        var pageArea = PdfPageRect.FromContentPoints(
            1,
            new PdfRectangle(0, 0, 612, 792));

        using var source = PdfDocument.Open(sourcePath);
        var result = CreateWorkflow().CaptureMark(new RedactionMarkRequest(source, pageArea));

        result.PageArea.Should().Be(pageArea);
        Assert.Contains("PREVIEWSECRET1288", result.PreviewText);
    }

    /// <summary>
    /// #1490: a mark on page 2 previews page 2's text. The page comes from the
    /// rectangle, so nothing the viewer is showing can redirect it.
    /// </summary>
    [Fact]
    public void CaptureMark_ReadsThePreviewFromTheRectanglesOwnPage()
    {
        var sourcePath = Path.Combine(_tempDir, "two-pages.pdf");
        TestPdfGenerator.CreateMultiPagePdf(sourcePath, pageCount: 2);
        var pageTwo = PdfPageRect.FromContentPoints(2, new PdfRectangle(0, 0, 612, 792));

        using var source = PdfDocument.Open(sourcePath);
        var result = CreateWorkflow().CaptureMark(new RedactionMarkRequest(source, pageTwo));

        result.PageArea.Should().Be(pageTwo);
        result.PreviewText.Should().Contain("Secret on Page 2");
        result.PreviewText.Should().NotContain("Page 1");
    }

    /// <summary>#2562: the words come from the open document, not from its file.</summary>
    [Fact]
    public void CaptureMark_AfterAnUnsavedPageRemoval_ReadsThePageNowThere()
    {
        var sourcePath = Path.Combine(_tempDir, "removed-page.pdf");
        TestPdfGenerator.CreateMultiPagePdf(sourcePath, pageCount: 3);
        using var document = PdfDocument.Open(sourcePath);
        document.Pages.RemoveAt(0);

        var result = CreateWorkflow().CaptureMark(new RedactionMarkRequest(
            document, PdfPageRect.FromContentPoints(1, new PdfRectangle(0, 0, 612, 792))));

        result.PreviewText.Should().Contain("Secret on Page 2").And.NotContain("Page 1");
    }

    /// <summary>#2562: the page's text was read before the field was filled in.</summary>
    [Fact]
    public void CaptureMark_AfterAFieldIsFilledIn_ReadsTheNewValue()
    {
        using var document = PdfDocument.CreateNew();
        var page = document.Pages.AddBlank(300, 400);
        var field = document.AddTextField(1, new PdfRectangle(20, 300, 220, 330), "name");
        field.SetValue("OLDVALUE");
        page.Text.Should().Contain("OLDVALUE");
        field.SetValue("NEWVALUE");

        var result = CreateWorkflow().CaptureMark(new RedactionMarkRequest(
            document, PdfPageRect.FromContentPoints(1, new PdfRectangle(0, 0, 300, 400))));

        result.PreviewText.Should().Contain("NEWVALUE").And.NotContain("OLDVALUE");
    }

    /// <summary>
    /// #1834: the preview is the carrier-scrub term list, so it must be the
    /// text the viewer's selection engine reads for the same area, under the
    /// overlap rule the engine removes by. The area clips under half of the
    /// rightmost glyph; the Arabic line is painted in visual order; the Latin
    /// line is letter-spaced (4 pt Tc at 24 pt). Each term also sits in an
    /// outline title and an off-box comment, which only the term scrub reaches.
    /// </summary>
    [Theory]
    [InlineData("سلام", 700)]
    [InlineData("KESTREL", 600)]
    public void CaptureMark_PreviewIsTheViewerSelection_AndItsTermLeavesEveryCarrier(string term, int baseline)
    {
        var sourcePath = Path.Combine(_tempDir, "carriers.pdf");
        File.WriteAllBytes(sourcePath, RtlAndLetterSpacedFixture());

        PdfRectangle area;
        string viewerText;
        using (var source = PdfDocument.Open(sourcePath))
        {
            var letters = source.GetPage(1).Letters;
            var line = letters
                .Where(l => l.GlyphRectangle.Bottom < baseline + 12 && l.GlyphRectangle.Top > baseline)
                .OrderBy(l => l.GlyphRectangle.Left)
                .ToList();
            line.Should().HaveCount(term.Length, "sanity: the line holds the term and nothing else");
            var last = line[^1].GlyphRectangle;
            area = new PdfRectangle(
                line[0].GlyphRectangle.Left - 1,
                line.Min(l => l.GlyphRectangle.Bottom) - 1,
                last.Left + 0.3 * (last.Right - last.Left),
                line.Max(l => l.GlyphRectangle.Top) + 1);

            var reading = TextSelectionEngine.SortReadingOrder(letters);
            var midY = (area.Bottom + area.Top) / 2;
            viewerText = TextSelectionEngine.BuildSelection(
                reading,
                letters,
                TextSelectionEngine.HitTest(letters, area.Left, midY)!,
                TextSelectionEngine.HitTest(letters, area.Right, midY)!,
                TextSelectionEngine.EstimateColumnGap(reading)).Text;
        }
        viewerText.Should().Be(term, "sanity: a drag across the area selects the whole term");
        var before = RemoteCarriers(sourcePath);
        before.Comment.Should().Contain(term, "input-side control: qpdf reads the term in the comment");
        before.Titles.Should().Contain(term, "input-side control: the outline title carries the term");

        var pageArea = PdfPageRect.FromContentPoints(1, area);
        using var marked = PdfDocument.Open(sourcePath);
        var mark = CreateWorkflow().CaptureMark(new RedactionMarkRequest(marked, pageArea));

        mark.PreviewText.Should().Be(viewerText,
            "the preview must read the area the way the viewer's selection engine reads it");

        var outputPath = Path.Combine(_tempDir, "carriers-redacted.pdf");
        using (var document = PdfDocument.Open(sourcePath))
        {
            CreateWorkflow().CreateRedactedCopy(new RedactedCopyRequest(
                new RedactionApplicationRequest(
                    document,
                    new[] { new RedactionAreaTransaction(1, pageArea, mark.PreviewText) },
                    Array.Empty<PdfTypewriterTextOperation>(),
                    RedactionOptions.Default),
                outputPath,
                EncryptionOptions: null));
        }

        SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(outputPath), term).Should().BeEmpty(
            "no raw or inflated carrier keeps the term");
        var pageText = MutoolTextExtractor.ExtractPage(outputPath, 1);
        pageText.Should().NotBeNull("mutool is the independent reader of the redacted page");
        pageText!.Should().NotContainAny(term.Select(c => c.ToString()),
            "no glyph of the term survives on the page; letters, not the word, because mutool's RTL order differs by platform");
        var after = RemoteCarriers(outputPath);
        after.Comment.Should().NotContain(term, "the comment is scrubbed with the preview text")
            .And.Contain("and", "the scrub is surgical, so the term's absence is the preview's doing");
        after.Titles.Should().NotContain(term, "the outline title is scrubbed with the preview text")
            .And.Contain("chapter").And.Contain("briefing");
    }

    /// <summary>
    /// The comment as qpdf decodes it, and the outline titles: each carrier
    /// read on its own, so the surgical-scrub assertions can name it.
    /// </summary>
    private static (string Comment, string Titles) RemoteCarriers(string path)
    {
        var annotations = QpdfReferenceTool.ListAnnotations(path);
        annotations.Should().NotBeNull("qpdf is the independent reader of the comment");
        using var document = PdfDocument.Open(path);
        return (
            annotations!.Single(a => a.Subtype == "Text").Contents ?? string.Empty,
            string.Join(" | ", PdfOutlineParser.Parse(document).Select(o => o.Title)));
    }

    /// <summary>
    /// One page: سلام through a /ToUnicode font, painted left to right in
    /// visual order (codes DCBA), and KESTREL with 4 pt letter spacing. The
    /// outline and a comment away from both lines carry both terms.
    /// </summary>
    private static byte[] RtlAndLetterSpacedFixture()
    {
        const string content =
            "BT /F1 24 Tf 100 700 Td (DCBA) Tj ET\n" +
            "BT /F2 24 Tf 4 Tc 100 600 Td (KESTREL) Tj ET";
        const string cmap =
            "/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n" +
            "/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n" +
            "/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n" +
            "1 begincodespacerange\n<00> <FF>\nendcodespacerange\n" +
            "4 beginbfchar\n<41> <0633>\n<42> <0644>\n<43> <0627>\n<44> <0645>\nendbfchar\n" +
            "endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend";
        static string Utf16(string s) =>
            "<FEFF" + Convert.ToHexString(System.Text.Encoding.BigEndianUnicode.GetBytes(s)) + ">";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R /Outlines 7 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Annots [10 0 R] " +
                "/Resources << /Font << /F1 5 0 R /F2 6 0 R >> >> >>",
            RawPdf.Stream(content),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /ToUnicode 11 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /Outlines /First 8 0 R /Last 9 0 R /Count 2 >>",
            $"<< /Title {Utf16("سلام chapter")} /Parent 7 0 R /Next 9 0 R >>",
            "<< /Title (KESTREL briefing) /Parent 7 0 R /Prev 8 0 R >>",
            $"<< /Type /Annot /Subtype /Text /Rect [100 100 120 120] /Contents {Utf16("KESTREL and سلام")} >>",
            RawPdf.Stream(cmap)
        ]);
    }

    [Fact]
    public void RequestCapture_CopiesMutablePendingState()
    {
        var pending = new PendingRedaction
        {
            PageNumber = 1,
            PageArea = PdfPageRect.FromContentPoints(1, new PdfRectangle(10, 20, 30, 40)),
            PreviewText = "original"
        };

        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank();
        var request = RedactionApplicationRequest.Capture(
            document,
            new[] { pending },
            Array.Empty<PdfTypewriterTextOperation>(),
            RedactionOptions.Default);
        pending.PageNumber = 2;
        pending.PreviewText = "changed";

        var transaction = request.Redactions.Single();
        transaction.PageNumber.Should().Be(1);
        Assert.Equal("original", transaction.PreviewText);
    }

    /// <summary>#2569: three "Smith" on one line, with two other names between them.</summary>
    private static readonly string SearchedLine = "Alpha Smith beta Jones gamma Smith delta Brown omega Smith end";

    private static PdfDocument OpenSearchedLine() =>
        PdfDocument.Open(TestPdfGenerator.CreatePdfWithTextAtPosition(SearchedLine, 72, 700));

    private static RedactionWorkflowManager MarksOf(PdfDocument document, RedactionOptions options, string[] areas, params int[] matches)
    {
        var marks = new RedactionWorkflowManager();
        foreach (var text in areas)
            marks.MarkArea(
                PdfPageRect.FromContentPoints(1, document.FindTextMatches(text, options).Matches[0].Boxes[0]), text);
        var found = document.FindTextMatches("Smith", options).Matches;
        marks.MarkMatches(new Excise.App.Models.SearchTerm("Smith"), matches.Select(i => found[i]));
        return marks;
    }

    /// <summary>The first page of the saved document as mutool reads it, not excise.</summary>
    private string MutoolReads(PdfDocument document)
    {
        var saved = Path.Combine(_tempDir, $"{Guid.NewGuid():N}.pdf");
        document.Save(saved);
        var text = MutoolTextExtractor.ExtractPage(saved, 1);
        text.Should().NotBeNull("mutool is the independent reader of the saved page");
        return text!;
    }

    private static RedactionApplicationResult Apply(
        PdfDocument document, RedactionWorkflowManager marks, RedactionOptions options, params PdfTypewriterTextOperation[] typed) =>
        CreateWorkflow().ApplyToDocument(
            RedactionApplicationRequest.Capture(document, marks.PendingRedactions, typed, options));

    [Theory]
    [InlineData("529,87", "<i><t>529.87</t><n>Smith</n></i>", "<i><t></t><n></n></i>")]
    [InlineData("M&S", "<i><t>M&amp;S</t><n>Smith</n></i>", "<i><t></t><n></n></i>")]
    [InlineData("Jones", "Paid by Smith and Jones.", "Paid by  and .")]
    [InlineData("Jones", null, "")] // a PDF
    public void ApplyToDocument_AKeptAttachment_FollowsSearchedMarksAndAreas(string area, string? content, string expected)
    {
        static byte[] Pdf(string text) => TestPdfGenerator.CreatePdfWithTextAtPosition(text, 72, 700);
        using var document = PdfDocument.Open(Pdf("Smith owes 529,87 to Jones and M&S today"));
        document.AddEmbeddedFile(content == null ? "file.pdf" : content[0] == '<' ? "file.xml" : "file.txt",
            content == null ? Pdf("Smith Jones") : System.Text.Encoding.UTF8.GetBytes(content));
        var options = RedactionOptions.Default with { KeepAttachments = true };

        var result = Apply(document, MarksOf(document, options, [area], 0), options);

        using var saved = PdfDocument.Open(document.SaveToBytes());
        var kept = saved.GetEmbeddedFiles().Should().ContainSingle("the user asked to keep it").Subject.Bytes!;
        if (content == null)
        {
            using var inner = PdfDocument.Open(kept);
            inner.GetPage(1).Text.Trim().Should().Be(expected);
        }
        else
        {
            System.Text.Encoding.UTF8.GetString(kept).Should().Be(expected);
        }
        result.SafetyReport.AttachmentResults.Should().ContainSingle()
            .Which.Disposition.Should().Be(AttachmentDisposition.KeptTermRemoved);
    }

    [Fact]
    public void ApplyToDocument_AMatchNotMarked_StaysAndIsReportedAsLeft()
    {
        using var document = OpenSearchedLine();
        var marks = MarksOf(document, RedactionOptions.Default, ["Jones"], 0, 2);

        var result = Apply(document, marks, RedactionOptions.Default);

        var text = MutoolReads(document);
        text.Should().Contain("gamma Smith delta").And.NotContain("Alpha Smith").And.NotContain("omega Smith").And.NotContain("Jones");
        var outcome = result.SafetyReport.ReviewedTerms.Should().ContainSingle().Subject;
        outcome.Removed.Should().Be(2);
        outcome.LeftPages.Should().Equal(1);
        outcome.FailedPages.Should().BeEmpty();

        var report = new RedactedCopyDialogFormatter().Format("/tmp/a.pdf", result.SafetyReport, "/tmp/b.pdf");
        report.Should().Contain("Removed 2 matches of “Smith”.")
            .And.Contain("You left 1 match, on page 1.")
            .And.Contain("still contains everything")
            .And.NotContain("Could not remove")
            .And.NotContain("no longer finds");
    }

    [Fact]
    public void ApplyToDocument_RemovingOneMarkOfAGroup_LeavesThatMatch()
    {
        using var document = OpenSearchedLine();
        var marks = MarksOf(document, RedactionOptions.Default, [], 0, 1, 2);
        marks.RemovePending(marks.PendingRedactions[1].Id);

        Apply(document, marks, RedactionOptions.Default);

        MutoolReads(document).Should().Contain("gamma Smith delta").And.NotContain("Alpha Smith");
    }

    [Theory]
    [InlineData(WidthPolicy.CloseGap)]
    [InlineData(WidthPolicy.FixedMarker)]
    [InlineData(WidthPolicy.QuantizeGap)]
    public void ApplyToDocument_AreasAndMatchesOnALineThatCloses_AllGo(WidthPolicy width)
    {
        using var document = OpenSearchedLine();
        var options = RedactionOptions.Default with { Width = width };
        var marks = MarksOf(document, options, ["Jones", "Brown"], 0, 1, 2);

        var result = Apply(document, marks, options);

        var text = MutoolReads(document);
        foreach (var gone in new[] { "Smith", "Jones", "Brown" }) text.Should().NotContain(gone);
        foreach (var kept in new[] { "Alpha", "beta", "gamma", "delta", "omega", "end" }) text.Should().Contain(kept);
        result.SafetyReport.ReviewedTerms.Single().Removed.Should().Be(3);
    }

    [Theory]
    [InlineData(WidthPolicy.CloseGap)]
    [InlineData(WidthPolicy.FixedMarker)]
    [InlineData(WidthPolicy.QuantizeGap)]
    public void ApplyToDocument_AMatchLeftOnALineThatAnAreaCloses_Stays(WidthPolicy width)
    {
        using var document = OpenSearchedLine();
        var options = RedactionOptions.Default with { Width = width };
        var marks = MarksOf(document, options, ["Jones", "Brown"], 0, 2);

        var result = Apply(document, marks, options);

        var text = MutoolReads(document);
        text.Split("Smith").Should().HaveCount(2, "only the match that was left stays");
        text.IndexOf("Smith", StringComparison.Ordinal).Should().BeInRange(
            text.IndexOf("gamma", StringComparison.Ordinal), text.IndexOf("delta", StringComparison.Ordinal));
        var outcome = result.SafetyReport.ReviewedTerms.Single();
        outcome.LeftPages.Should().Equal(1);
        outcome.LostPages.Should().BeEmpty();
    }

    [Fact]
    public void ApplyToDocument_AnAreaOverPartOfAMarkedMatch_CutsNothingBeyondTheTwo()
    {
        using var document = OpenSearchedLine();
        var options = RedactionOptions.Default with { Width = WidthPolicy.CloseGap };
        var marks = MarksOf(document, options, [], 0, 2);
        var last = document.FindTextMatches("Smith", options).Matches[2].Boxes[0];
        marks.MarkArea(PdfPageRect.FromContentPoints(
            1, new PdfRectangle(last.Left - 20, last.Bottom, last.Left + 8, last.Top)), "ga S");

        Apply(document, marks, options);

        MutoolReads(document).Should().Contain("end").And.Contain("gamma Smith delta").And.NotContain("omega");
    }

    /// <summary>The word before a drawn area ends up against the match after it, which must go all the same.</summary>
    [Fact]
    public void ApplyToDocument_AnAreaBesideAMarkedMatch_WithTheGapClosed_LeavesNoneOfTheMatch()
    {
        using var document = OpenSearchedLine();
        var options = RedactionOptions.Default with { Width = WidthPolicy.CloseGap };
        var marks = MarksOf(document, options, [], 0, 1, 2);
        var match = document.FindTextMatches("Smith", options).Matches[1].Boxes[0];
        var before = document.FindTextMatches("gamma", options).Matches[0].Boxes[0];
        marks.MarkArea(PdfPageRect.FromContentPoints(
            1, new PdfRectangle(before.Right - 8, before.Bottom, match.Left - 0.5, before.Top)), "a ");

        Apply(document, marks, options);

        MutoolReads(document).Should().NotContain("mith").And.Contain("gam").And.Contain("delta");
    }

    [Fact]
    public void ApplyToDocument_TypedTextThatHoldsTheTerm_IsNamed_NotCountedAsAFailedRemoval()
    {
        using var document = OpenSearchedLine();
        var marks = MarksOf(document, RedactionOptions.Default, [], 0, 1, 2);
        var typed = PdfTypewriterTextOperation.Create(1, new PdfRectangle(72, 500, 300, 520), "Smith agreed");

        var result = Apply(document, marks, RedactionOptions.Default, typed);

        var outcome = result.SafetyReport.ReviewedTerms.Single();
        outcome.Removed.Should().Be(3);
        outcome.FailedPages.Should().BeEmpty();
        result.SafetyReport.Warnings.Should().Contain(w => w.Contains("Text you added on page 1 holds “Smith”"));
    }

    [Fact]
    public void ApplyToDocument_AMarkWhoseMatchIsGone_IsReported_AndNothingElseIsCut()
    {
        using var reviewed = OpenSearchedLine();
        var marks = MarksOf(reviewed, RedactionOptions.Default, [], 0);
        using var changed = PdfDocument.Open(TestPdfGenerator.CreatePdfWithTextAtPosition("Now Smith is here", 72, 300));

        var result = Apply(changed, marks, RedactionOptions.Default);

        changed.GetPage(1).Text.Should().Contain("Smith", "nobody marked this one");
        var saved = Path.Combine(_tempDir, "match-gone.pdf");
        changed.Save(saved);
        MutoolTextExtractor.ExtractPage(saved, 1).Should().Contain("Now Smith is here", "mutool reads the whole line still");
        result.SafetyReport.Warnings.Should().Contain(w => w.Contains("1 marked match of “Smith”"));
    }

    [Fact]
    public void ApplyToDocument_ReportsInvalidPagesInsteadOfIndexingOutsideDocument()
    {
        var sourcePath = Path.Combine(_tempDir, "invalid-page.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(sourcePath, "SURVIVES");
        using var document = PdfDocument.Open(sourcePath);
        var invalid = new RedactionAreaTransaction(
            99,
            PdfPageRect.FromContentPoints(99, new PdfRectangle(0, 0, 100, 100)),
            "missing page");

        var result = CreateWorkflow().ApplyToDocument(
            new RedactionApplicationRequest(
                document,
                new[] { invalid },
                Array.Empty<PdfTypewriterTextOperation>(),
                RedactionOptions.Default));

        result.AppliedRedactionCount.Should().Be(0);
        result.SkippedRedactionCount.Should().Be(1);
        result.SafetyReport.Warnings.Should().ContainSingle(
            warning => warning.Contains("skipped", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// #1834: the user's width policy reaches the area pass, and the engine
    /// draws the box, not the App: under CloseGap it draws none.
    /// </summary>
    [Theory]
    [InlineData(WidthPolicy.CollapsePreserveLayout, 1)]
    [InlineData(WidthPolicy.CloseGap, 0)]
    public void ApplyToDocument_RunsTheAreaPassUnderTheWidthPolicy(WidthPolicy width, int boxes)
    {
        var sourcePath = Path.Combine(_tempDir, "width.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(sourcePath, "WIDTHSECRET1834");
        using var document = PdfDocument.Open(sourcePath);
        int Rectangles() => document.GetPage(1).GetContentStream().Operators.Count(op => op.Name == "re");
        var before = Rectangles();
        var area = PdfPageRect.FromContentPoints(1, new PdfRectangle(0, 0, 612, 792));

        CreateWorkflow().ApplyToDocument(new RedactionApplicationRequest(
            document,
            new[] { new RedactionAreaTransaction(1, area, "WIDTHSECRET1834") },
            Array.Empty<PdfTypewriterTextOperation>(),
            RedactionOptions.Default with { Width = width }));

        Rectangles().Should().Be(before + boxes);
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "WIDTHSECRET1834").Should().BeEmpty();
    }

    [Fact]
    public void CreateRedactedCopy_AppliesAreasAndPendingTypewriterBeforeSafeSave()
    {
        var sourcePath = Path.Combine(_tempDir, "source.pdf");
        var outputPath = Path.Combine(_tempDir, "redacted.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(sourcePath, "REMOVESECRET1288");
        using var document = PdfDocument.Open(sourcePath);
        var redaction = new RedactionAreaTransaction(
            1,
            PdfPageRect.FromContentPoints(1, new PdfRectangle(0, 0, 612, 792)),
            "REMOVESECRET1288");
        var typewriter = PdfTypewriterTextOperation.Create(
            1,
            new PdfRectangle(72, 620, 300, 660),
            "TYPEWRITER1288");

        var result = CreateWorkflow().CreateRedactedCopy(
            new RedactedCopyRequest(
                new RedactionApplicationRequest(
                    document,
                    new[] { redaction },
                    new[] { typewriter },
                    RedactionOptions.Default),
                outputPath,
                EncryptionOptions: null));

        result.Application.AppliedRedactionCount.Should().Be(1);
        result.Application.SkippedRedactionCount.Should().Be(0);
        result.Application.AppliedTypewriterOperationCount.Should().Be(1);
        File.Exists(outputPath).Should().BeTrue();
        SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(sourcePath), "REMOVESECRET1288")
            .Should().NotBeEmpty("the independent scanner's negative control must detect the source secret");
        SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(outputPath), "REMOVESECRET1288")
            .Should().BeEmpty("no saved carrier may retain the redacted secret");
        using var reopened = PdfDocument.Open(outputPath);
        reopened.GetPage(1).Text.Should().NotContain("REMOVESECRET1288");
        reopened.GetPage(1).Text.Should().Contain("TYPEWRITER1288");
    }

    /// <summary>A place no scrub knows. The report the user sees names it, whether the file is written or handed on.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARedactedCopy_SaysWhereTheTextStillIs(bool writesTheFile)
    {
        var sourcePath = Path.Combine(_tempDir, "left-source.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(sourcePath, "PREVIEWSECRET1288");
        using var document = PdfDocument.Open(sourcePath);
        document.Catalog["Acme_Client"] = document.AddIndirectObject(new PdfString("for PREVIEWSECRET1288"));
        var request = new RedactionApplicationRequest(
            document,
            [new RedactionAreaTransaction(1, PdfPageRect.FromContentPoints(1, new PdfRectangle(0, 0, 612, 792)), "PREVIEWSECRET1288")],
            [],
            RedactionOptions.Default);

        var report = writesTheFile
            ? CreateWorkflow().CreateRedactedCopy(new RedactedCopyRequest(
                request, Path.Combine(_tempDir, "left-copy.pdf"), EncryptionOptions: null)).Application.SafetyReport
            : CreateWorkflow().ApplyToDocument(request).SafetyReport;

        report.Warnings.Should().ContainSingle(w => w.Contains("whole file", StringComparison.Ordinal))
            .Which.Should().Contain("another part of the file").And.NotContain("PREVIEWSECRET1288");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    private static RedactionWorkflowService CreateWorkflow()
    {
        var loggerFactory = NullLoggerFactory.Instance;
        return new RedactionWorkflowService(
            new RedactionService(NullLogger<RedactionService>.Instance, loggerFactory),
            NullLogger<RedactionWorkflowService>.Instance);
    }
}
