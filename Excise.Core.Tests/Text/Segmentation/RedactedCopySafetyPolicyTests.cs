using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Text.Segmentation;

public sealed class RedactedCopySafetyPolicyTests
{
    [Fact]
    public void Evaluate_DefaultSafeSharePolicy_ScrubsMetadataAndAttachments()
    {
        using var document = PdfDocument.Open(BuildPdfWithMetadataAndEmbeddedFile(
            title: "Private title",
            embeddedFileName: "source.xml",
            embeddedContent: "<private/>"));

        var report = RedactedCopySafetyPolicy.Evaluate(
            document,
            RedactedCopySafetyRequest.ForAreas(
                Array.Empty<RedactedCopySafetyArea>(), RedactionOptions.Default));

        report.MetadataScrubbed.Should().BeTrue();
        report.InfoFieldsScrubbed.Should().Be(1);
        report.AttachmentsScrubbed.Should().BeTrue();
        report.EmbeddedFileCountBefore.Should().Be(1);
        report.FailedStages.Should().BeEmpty();
        document.Title.Should().BeNull();
        document.GetEmbeddedFiles().Should().BeEmpty();
    }

    [Fact]
    public void Evaluate_AuditOnlyTermPolicy_PreservesUnrelatedDocumentData()
    {
        using var document = PdfDocument.Open(BuildPdfWithMetadataAndEmbeddedFile(
            title: "Public title",
            embeddedFileName: "public.xml",
            embeddedContent: "<public/>"));
        var auditOnly = new RedactedCopySafetyOptions
        {
            ScrubMetadata = false,
            ScrubRequestedTerms = false,
            RunCarrierAudit = true,
            VerifyRequestedTerms = false,
            RunHiddenTextAudit = false,
            RunRasterRedactionAudit = false,
            // The CLI adapter's shape: RedactText already handled attachments (#1572).
            InspectKeptAttachments = false,
        };

        var report = RedactedCopySafetyPolicy.Evaluate(
            document,
            RedactedCopySafetyRequest.ForTerms(
                new[] { "Ng" }, RedactionOptions.Default with { KeepAttachments = true }, auditOnly));

        report.MetadataScrubbed.Should().BeFalse();
        report.AttachmentsScrubbed.Should().BeFalse();
        report.ContentVerificationStatus.Should().Be(
            RedactedContentVerificationStatus.NotChecked);
        report.Warnings.Should().ContainSingle(warning =>
            warning.Contains("shorter than 3 characters", StringComparison.Ordinal));
        document.Title.Should().Be("Public title");
        document.GetEmbeddedFiles().Should().ContainSingle();
    }

    /// <summary>
    /// #1880: the verification searched extracted text with its own whitespace-only
    /// normalization, so a page still drawing <c>O’Brien</c> verified clean for the
    /// term <c>O'Brien</c>, a spelling the page matcher would have removed.
    /// </summary>
    [Theory]
    [InlineData(@"O\222Brien", "O'Brien")]
    [InlineData(@"12\226345", "12-345")]
    [InlineData("Smith   Jones", "Smith Jones")]
    public void Evaluate_ATypographicSpellingLeftOnThePage_IsNotVerified(string drawn, string term)
    {
        var pdf = Excise.Core.Tests.Content.ContentStreamFixture.Build(
            $"BT /F1 12 Tf 72 700 Td ({drawn}) Tj ET",
            fontObject: "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>\nendobj\n");
        using var document = PdfDocument.Open(pdf);

        var report = RedactedCopySafetyPolicy.Evaluate(
            document,
            RedactedCopySafetyRequest.ForTerms(new[] { term }, RedactionOptions.Default, new RedactedCopySafetyOptions
            {
                ScrubMetadata = false,
                ScrubRequestedTerms = false,
                RunCarrierAudit = false,
                VerifyRequestedTerms = true,
                RunHiddenTextAudit = false,
                RunRasterRedactionAudit = false,
                InspectKeptAttachments = false,
            }));

        report.ContentVerificationStatus.Should().Be(RedactedContentVerificationStatus.Warning);
        report.RemainingTermCount.Should().Be(1);
    }

    /// <summary>
    /// The verification reads the page under the redaction's own match rule: an accented
    /// or ß spelling the redaction should have removed does not verify clean.
    /// </summary>
    [Theory]
    [InlineData(@"caf\351", "cafe", true, 1)]
    [InlineData(@"caf\351", "cafe", false, 0)]
    [InlineData(@"Stra\337e", "STRASSE", true, 1)]
    public void Evaluate_AnAccentOrFoldSpellingLeftOnThePage_IsNotVerified(string drawn, string term, bool ignoreAccents, int remaining)
    {
        var pdf = Excise.Core.Tests.Content.ContentStreamFixture.Build(
            $"BT /F1 12 Tf 72 700 Td ({drawn}) Tj ET",
            fontObject: "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>\nendobj\n");
        using var document = PdfDocument.Open(pdf);

        var report = RedactedCopySafetyPolicy.Evaluate(
            document,
            RedactedCopySafetyRequest.ForTerms(new[] { term }, RedactionOptions.Default with { IgnoreAccents = ignoreAccents },
                new RedactedCopySafetyOptions
                {
                    ScrubMetadata = false,
                    ScrubRequestedTerms = false,
                    RunCarrierAudit = false,
                    VerifyRequestedTerms = true,
                    RunHiddenTextAudit = false,
                    RunRasterRedactionAudit = false,
                    InspectKeptAttachments = false,
                }));

        report.RemainingTermCount.Should().Be(remaining);
    }

    [Fact]
    public void Evaluate_AttachmentOnlyPolicy_DoesNotImplicitlyScrubMetadata()
    {
        using var document = PdfDocument.Open(BuildPdfWithMetadataAndEmbeddedFile(
            title: "Public title",
            embeddedFileName: "private-source.xml",
            embeddedContent: "<private/>"));
        var attachmentOnly = RedactedCopySafetyOptions.Default with
        {
            ScrubMetadata = false,
            ScrubRequestedTerms = false,
            RunCarrierAudit = false,
            VerifyRequestedTerms = false,
            RunHiddenTextAudit = false,
            RunRasterRedactionAudit = false,
        };

        var report = RedactedCopySafetyPolicy.Evaluate(
            document,
            RedactedCopySafetyRequest.ForTerms(Array.Empty<string>(), RedactionOptions.Default, attachmentOnly));

        report.MetadataScrubbed.Should().BeFalse();
        report.AttachmentsScrubbed.Should().BeTrue();
        document.Title.Should().Be("Public title");
        document.GetEmbeddedFiles().Should().BeEmpty();
    }

    [Fact]
    public void Evaluate_PartialRasterAuditFailure_IsTypedAndFailsClosedToWarning()
    {
        using var document = PdfDocument.Open(BuildPdfWithMetadataAndEmbeddedFile(
            title: "Public title",
            embeddedFileName: "public.xml",
            embeddedContent: "<public/>"));
        var mismatchedPageArea = PdfPageRect.FromContentPoints(
            2,
            new PdfRectangle(0, 0, 10, 10));
        var rasterOnly = RedactedCopySafetyOptions.Default with
        {
            ScrubMetadata = false,
            ScrubRequestedTerms = false,
            RunCarrierAudit = false,
            VerifyRequestedTerms = false,
            RunHiddenTextAudit = false,
            RunRasterRedactionAudit = true,
        };

        var report = RedactedCopySafetyPolicy.Evaluate(
            document,
            RedactedCopySafetyRequest.ForAreas(
                new[] { new RedactedCopySafetyArea(1, mismatchedPageArea) },
                RedactionOptions.Default with { KeepAttachments = true },
                options: rasterOnly));

        report.RasterRedactionAuditStatus.Should().Be(
            RedactedContentVerificationStatus.Warning);
        report.FailedStages.Should().ContainSingle()
            .Which.Should().Be(RedactedCopySafetyFailureStage.RasterRedactionAudit);
        report.HasWarnings.Should().BeTrue();
        report.Warnings.Should().ContainSingle(warning =>
            warning.Contains("could not be completed", StringComparison.Ordinal));
    }

    // ── #1830 item 4: the pass runs the caller's FLAGS, never its Profile label ──
    //
    // Evaluate runs on an UNREDACTED document with no area and no term, so the
    // term scrub cannot reach the carrier: only RedactionFeatureStripper, under
    // the options the request carries, can remove it.

    [Theory]
    [InlineData("outline-title", nameof(RedactionOptions.RemoveBookmarks), "document outline (bookmarks)")]
    [InlineData("link-uri", nameof(RedactionOptions.RemoveLinkAnnotations), "link annotation(s)")]
    [InlineData("annotation-author", nameof(RedactionOptions.RemoveMarkupAnnotations), "comment/markup annotation(s)")]
    [InlineData("acroform-tu", nameof(RedactionOptions.RemoveFieldNames), "form field name(s) and tooltip(s)")]
    public void Evaluate_AppliesAMaximumOnlyFlag_UnderTheStandardLabel(string trapId, string flag, string feature)
    {
        var trap = CarrierTrapFixtures.Get(trapId);
        using (var untouched = PdfDocument.Open(trap.Build(false)))
        {
            EvaluateUnredacted(untouched, RedactionOptions.Default);
            SavedPdfLeakScanner.FindTerm(untouched.SaveToBytes(), trap.Token).Should().NotBeEmpty(
                "the planted failure: Standard keeps this carrier");
        }

        var flagged = flag switch
        {
            nameof(RedactionOptions.RemoveBookmarks) => RedactionOptions.Default with { RemoveBookmarks = true },
            nameof(RedactionOptions.RemoveLinkAnnotations) => RedactionOptions.Default with { RemoveLinkAnnotations = true },
            nameof(RedactionOptions.RemoveMarkupAnnotations) => RedactionOptions.Default with { RemoveMarkupAnnotations = true },
            _ => RedactionOptions.Default with { RemoveFieldNames = true },
        };
        using var document = PdfDocument.Open(trap.Build(false));

        var report = EvaluateUnredacted(document, flagged);

        report.Profile.Should().Be(RedactionProfile.Standard, "the label is only a label");
        report.Removals.Should().Contain(r => r.Feature == feature, $"{flag} is set, whatever the label says");
        report.AccessibilityAndInteractivityRemoved.Should().BeTrue();
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), trap.Token).Should().BeEmpty();
    }

    [Fact]
    public void Evaluate_FlattensTheForm_UnderTheStandardLabel()
    {
        var trap = CarrierTrapFixtures.Get("acroform-tu");
        using var untouched = PdfDocument.Open(trap.Build(false));
        using var document = PdfDocument.Open(trap.Build(false));

        EvaluateUnredacted(untouched, RedactionOptions.Default);
        var report = EvaluateUnredacted(document, RedactionOptions.Default with { FlattenInteractiveContent = true });

        untouched.GetPage(1).GetAnnotations().Should().NotBeEmpty("the planted failure: Standard keeps the widget");
        report.Removals.Should().Contain(r => r.Feature == "interactive object(s) flattened into the page");
        report.AccessibilityAndInteractivityRemoved.Should().BeTrue();
        document.GetPage(1).GetAnnotations().Should().BeEmpty();
    }

    [Fact]
    public void Evaluate_KeepsWhatTheFlagsKeep_UnderTheMaximumLabel()
    {
        var trap = CarrierTrapFixtures.Get("outline-title");
        using var document = PdfDocument.Open(trap.Build(false));

        var report = EvaluateUnredacted(document, RedactionOptions.Maximum with { RemoveBookmarks = false });

        report.Profile.Should().Be(RedactionProfile.Maximum);
        report.Removals.Should().NotContain(r => r.Feature == "document outline (bookmarks)",
            "rebuilding the options from the Maximum label would remove the outline the caller kept");
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), trap.Token).Should().NotBeEmpty();
    }

    [Fact]
    public void Evaluate_AMaximumRequest_ReachesTheStripperWhole()
    {
        var trap = CarrierTrapFixtures.Get("outline-title");
        using var document = PdfDocument.Open(trap.Build(false));

        var report = EvaluateUnredacted(document, RedactionOptions.Maximum);

        report.Profile.Should().Be(RedactionProfile.Maximum);
        report.Removals.Should().Contain(r => r.Feature == "document outline (bookmarks)");
        report.Warnings.Should().Contain(w => w.Contains("NO LONGER accessible", StringComparison.Ordinal));
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), trap.Token).Should().BeEmpty();
    }

    [Fact]
    public void Evaluate_TermScrub_UsesTheCallersCarrierPolicy()
    {
        var trap = CarrierTrapFixtures.Get("outline-title");
        using var document = PdfDocument.Open(trap.Build(false));
        var removeWholeOutlines = RedactionOptions.Default with
        {
            CarrierPolicy = Excise.Core.Redaction.CarrierScrubPolicy.Default.With(
                Excise.Core.Redaction.RedactionCarriers.Outlines,
                Excise.Core.Redaction.CarrierScrubMode.RemoveWhole),
        };

        RedactedCopySafetyPolicy.Evaluate(document,
            RedactedCopySafetyRequest.ForTerms(new[] { trap.Token }, removeWholeOutlines));

        var saved = document.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, trap.Token).Should().BeEmpty();
        SavedPdfLeakScanner.AllCarriersText(saved).Should().NotContain("Chapter on",
            "RemoveWhole drops the whole title; Strip would leave the #1169 residue");
    }

    // ── #2246: "term gone" must not depend on page-text word breaks ─────────

    /// <summary>
    /// KEEP SECRET drawn with 0.2 em of TJ tracking between every letter: page
    /// text and MuPDF both read it as spaced letters (#2242's 0.15 em bar), so a
    /// check that matches the term against joined text cannot see it.
    /// </summary>
    private static byte[] TrackedKeepSecret() =>
        Excise.Core.Tests.Content.ContentStreamFixture.Build(
            "BT /F1 24 Tf 72 700 Td [(K)-200(E)-200(E)-200(P)-200(S)-200(E)-200(C)-200(R)-200(E)-200(T)] TJ ET");

    private static readonly RedactedCopySafetyOptions VerifyOnly = new()
    {
        ScrubMetadata = false,
        ScrubRequestedTerms = false,
        RunCarrierAudit = false,
        VerifyRequestedTerms = true,
        RunHiddenTextAudit = false,
        RunRasterRedactionAudit = false,
        InspectKeptAttachments = false,
    };

    [Fact]
    public void Evaluate_ATrackingSpacedSurvivor_IsNotVerified()
    {
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not on PATH");
        var pdf = TrackedKeepSecret();
        using var document = PdfDocument.Open(pdf);

        // The fixture's premise: both readers space the letters out, and the
        // term is there to anyone who ignores the spaces. Without this, a later
        // word-break change would turn the test into a no-op.
        document.GetPage(1).Text.Should().NotContain("SECRET");
        MutoolTextOracle.ExtractAllPages(pdf).Should().NotContain("SECRET");
        MutoolTextOracle.ExtractFolded(pdf).Should().Contain("SECRET");

        var report = RedactedCopySafetyPolicy.Evaluate(document,
            RedactedCopySafetyRequest.ForTerms(new[] { "SECRET" }, RedactionOptions.Default, VerifyOnly));

        report.ContentVerificationStatus.Should().Be(RedactedContentVerificationStatus.Warning,
            "the term is still drawn; only the spaces page text puts between its letters hide it");
        report.RemainingTermCount.Should().Be(1);
    }

    /// <summary>
    /// #2670: the two checks that read every page share one reading, on a document with more
    /// pages than keep their letters. What they say, and in which order, does not depend on that.
    /// </summary>
    [Fact]
    public void Evaluate_ManyPages_NamesEveryLeftover()
    {
        using var document = PdfDocument.Open(SixPages(
            "(Plain) Tj",
            "(The K\\002E\\002STREL flies) Tj",
            "(Plain) Tj",
            "(Plain) Tj",
            "/Span << /ActualText (Harmless) >> BDC (KESTREL) Tj EMC",
            "(Plain) Tj"));

        var report = RedactedCopySafetyPolicy.Evaluate(document,
            RedactedCopySafetyRequest.ForTerms(["KESTREL", "Osprey"], RedactionOptions.Default, VerifyOnly));

        report.Warnings.Should().HaveCount(3);
        report.Warnings[0].Should().StartWith("Carrier content stream 16 0 R that no page uses: ");
        report.Warnings[1].Should().StartWith("Carrier text split by unprintable characters on page 2: ");
        report.Warnings[2].Should().Be("1 requested redaction term(s) still appear in extracted page text.");
        report.CheckedTermCount.Should().Be(2);
        report.RemainingTermCount.Should().Be(1);
        report.FailedStages.Should().BeEmpty();
        Enumerable.Range(1, 6).Select(p => document.GetPage(p).TextWalkCount).Should().AllBeEquivalentTo(1);
    }

    /// <summary>Six pages in Helvetica, and content stream 16 that no page uses, which shows KESTREL.</summary>
    private static byte[] SixPages(params string[] shown)
    {
        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        void Obj(string body)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{offsets.Count} 0 obj\n{body}\nendobj\n");
        }
        void Content(string text)
        {
            var content = $"BT /F1 12 Tf 72 700 Td {text} ET";
            Obj($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        }

        Obj("<< /Type /Catalog /Pages 2 0 R /Extra 16 0 R >>");
        Obj("<< /Type /Pages /Kids [4 0 R 6 0 R 8 0 R 10 0 R 12 0 R 14 0 R] /Count 6 >>");
        Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        foreach (var text in shown)
        {
            Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents {offsets.Count + 2} 0 R " +
                "/Resources << /Font << /F1 3 0 R >> >> >>");
            Content(text);
        }
        Content("(KESTREL) Tj");

        var xref = pdf.Length;
        pdf.Append($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(pdf.ToString());
    }

    [Fact]
    public void Evaluate_ATrackingSpacedTermTrulyRemoved_Verifies()
    {
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not on PATH");
        using var document = PdfDocument.Open(TrackedKeepSecret());

        document.RedactText("SECRET", RedactionOptions.Default);
        var report = RedactedCopySafetyPolicy.Evaluate(document,
            RedactedCopySafetyRequest.ForTerms(new[] { "SECRET" }, RedactionOptions.Default, VerifyOnly));

        var saved = MutoolTextOracle.ExtractFolded(document.SaveToBytes());
        saved.Should().NotContain("SECRET", "MuPDF, spaces ignored, must not read the term");
        saved.Should().Contain("KEEP", "the rest of the line stays, so the check above is not vacuous");
        report.ContentVerificationStatus.Should().Be(RedactedContentVerificationStatus.Verified);
        report.RemainingTermCount.Should().Be(0);
    }

    /// <summary>
    /// The other direction: an area mark's captured text read a tracked word as
    /// spaced letters, and the carriers hold it compact. The scrub must still
    /// take it out of the outline (#1834's term list, #2246).
    /// </summary>
    [Fact]
    public void Evaluate_AnAreaCaptureReadAsSpacedLetters_ScrubsTheCompactWordFromCarriers()
    {
        var trap = CarrierTrapFixtures.Get("outline-title");
        using var document = PdfDocument.Open(trap.Build(false));
        var spaced = string.Join(' ', trap.Token.ToCharArray());

        var report = RedactedCopySafetyPolicy.Evaluate(document,
            RedactedCopySafetyRequest.ForAreas(
                new[] { new RedactedCopySafetyArea(1, PdfPageRect.FromContentPoints(1, new PdfRectangle(0, 0, 10, 10)), spaced) },
                RedactionOptions.Default));

        report.FailedStages.Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), trap.Token).Should().BeEmpty(
            "the outline title holds the word the area removed, whatever spacing the capture read");
    }

    /// <summary>
    /// The counterpart: with spaces ignored, a removed word can re-form across the
    /// words left around it ('le e' in 'single entry'). Measured on mutool text of
    /// two smoke documents, that is most 3-letter words when nothing bounds the hit.
    /// Such a page must still verify clean.
    /// </summary>
    [Fact]
    public void Evaluate_ARemovedWordReformingAcrossTheWordsLeft_StillVerifies()
    {
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not on PATH");
        using var document = PdfDocument.Open(Excise.Core.Tests.Content.ContentStreamFixture.Build(
            "BT /F1 12 Tf 72 700 Td (Ask Lee for a single entry) Tj ET"));

        document.RedactText("Lee", RedactionOptions.Default);
        var report = RedactedCopySafetyPolicy.Evaluate(document,
            RedactedCopySafetyRequest.ForTerms(new[] { "Lee" }, RedactionOptions.Default, VerifyOnly));

        var saved = MutoolTextOracle.ExtractAllPages(document.SaveToBytes());
        saved.Should().NotContain("Lee").And.Contain("single entry");
        report.ContentVerificationStatus.Should().Be(RedactedContentVerificationStatus.Verified);
    }

    /// <summary>The carrier audit reads what survived the same way (#2246).</summary>
    [Fact]
    public void Evaluate_CarrierAudit_SeesTheCompactWordForASpacedCapture()
    {
        var trap = CarrierTrapFixtures.Get("outline-title");
        using var document = PdfDocument.Open(trap.Build(false));
        var spaced = string.Join(' ', trap.Token.ToCharArray());

        var report = RedactedCopySafetyPolicy.Evaluate(document,
            RedactedCopySafetyRequest.ForAreas(
                new[] { new RedactedCopySafetyArea(1, PdfPageRect.FromContentPoints(1, new PdfRectangle(0, 0, 10, 10)), spaced) },
                RedactionOptions.Default,
                options: new RedactedCopySafetyOptions
                {
                    ScrubMetadata = false,
                    ScrubRequestedTerms = false,
                    RunCarrierAudit = true,
                    VerifyRequestedTerms = false,
                    RunHiddenTextAudit = false,
                    RunRasterRedactionAudit = false,
                    InspectKeptAttachments = false,
                }));

        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), trap.Token).Should().NotBeEmpty("nothing scrubbed it");
        report.Warnings.Should().Contain(w => w.Contains("bookmark title", StringComparison.Ordinal),
            "the outline still holds the word the capture spelled with spaces");
    }

    private static RedactedCopySafetyReport EvaluateUnredacted(PdfDocument document, RedactionOptions redaction) =>
        RedactedCopySafetyPolicy.Evaluate(document,
            RedactedCopySafetyRequest.ForAreas(Array.Empty<RedactedCopySafetyArea>(), redaction));

    // ── #1430: refuse a safe-redacted copy over unresolved /Redact marks ─────

    private const string MarkedSecret = "Wollstonecraft";

    [Fact]
    public void Evaluate_WithUnresolvedRedactAnnotations_RefusesToProduceASafeCopy()
    {
        using var document = PdfDocument.Open(BuildPdfWithRedactAnnotation(MarkedSecret));

        var refusal = Assert.Throws<UnresolvedRedactAnnotationsException>(() =>
            RedactedCopySafetyPolicy.Evaluate(
                document,
                RedactedCopySafetyRequest.ForAreas(Array.Empty<RedactedCopySafetyArea>(), RedactionOptions.Default)));

        refusal.AnnotationCount.Should().Be(1);
        refusal.Message.Should().Contain("has NOT been removed",
            "the refusal has to say WHY — a reviewer who reads 'failed' and not " +
            "'the marked content is still present' may just try another export path");
    }

    [Fact]
    public void Evaluate_WhenItRefuses_HasNotAlreadyModifiedTheDocument()
    {
        // The ordering guarantee, and the reason the check is the first thing
        // Evaluate does. Evaluate scrubs metadata and embedded files IN PLACE;
        // a refusal raised after that would leave the caller with a document
        // both "refused" and already stripped. The product policy says refuse
        // RATHER THAN silently applying or deleting, so nothing may have
        // happened yet.
        using var document = PdfDocument.Open(
            BuildPdfWithRedactAnnotation(MarkedSecret, title: "Private title"));

        Assert.Throws<UnresolvedRedactAnnotationsException>(() =>
            RedactedCopySafetyPolicy.Evaluate(
                document,
                RedactedCopySafetyRequest.ForAreas(Array.Empty<RedactedCopySafetyArea>(), RedactionOptions.Default)));

        document.Title.Should().Be("Private title",
            "a refused evaluation must not have scrubbed anything — refusing and " +
            "mutating at the same time is the worst of both outcomes");
    }

    [Fact]
    public void AnUnresolvedRedactMark_LeavesItsMarkedTextFullyIntact()
    {
        // The conservation half, and the point of refusing at all. This proves
        // the annotation genuinely was NOT applied — that the refusal is
        // protecting real, still-present content rather than firing a warning
        // about a mark that had already taken effect. If excise ever silently
        // applied incoming marks, this test goes red and the refusal above
        // becomes pointless rather than wrong.
        using var document = PdfDocument.Open(BuildPdfWithRedactAnnotation(MarkedSecret));

        document.GetPage(1).Text.Should().Contain(MarkedSecret,
            "a /Redact annotation is a PROPOSAL: until applied, the marked content " +
            "is still entirely present, which is exactly why a copy made from this " +
            "document must not be called safely redacted");

        document.GetPage(1).GetAnnotations()
            .Should().ContainSingle(a => a.Subtype == PdfAnnotationSubtype.Redact,
                "and the mark itself must survive — deleting it would destroy the " +
                "reviewer's work just as surely as applying it would destroy content");
    }

    [Fact]
    public void Evaluate_WithoutRedactAnnotations_IsUnaffected()
    {
        // Anti-vacuity for the three above: the refusal must be caused by the
        // ANNOTATION, not by anything else in the fixture shape.
        using var document = PdfDocument.Open(BuildPdfWithMetadataAndEmbeddedFile(
            title: "Private title",
            embeddedFileName: "source.xml",
            embeddedContent: "<private/>"));

        var report = RedactedCopySafetyPolicy.Evaluate(
            document,
            RedactedCopySafetyRequest.ForAreas(Array.Empty<RedactedCopySafetyArea>(), RedactionOptions.Default));

        report.UnresolvedRedactAnnotationCount.Should().Be(0);
        report.FailedStages.Should().NotContain(
            RedactedCopySafetyFailureStage.UnresolvedRedactAnnotationInspection);
        report.MetadataScrubbed.Should().BeTrue(
            "an ordinary document must still go through the normal scrub path");
    }

    [Fact]
    public void Evaluate_WithTheRefusalDisabled_ReportsTheCountInsteadOfThrowing()
    {
        // The deliberate opt-out, for a caller that is NOT claiming its output
        // is safely redacted. It must still SAY how many marks it saw — an
        // opt-out that also hides the count would make the marks invisible.
        using var document = PdfDocument.Open(BuildPdfWithRedactAnnotation(MarkedSecret));

        var report = RedactedCopySafetyPolicy.Evaluate(
            document,
            RedactedCopySafetyRequest.ForAreas(
                Array.Empty<RedactedCopySafetyArea>(),
                RedactionOptions.Default,
                options: new RedactedCopySafetyOptions
                {
                    RefuseOnUnresolvedRedactAnnotations = false,
                }));

        report.UnresolvedRedactAnnotationCount.Should().Be(1);
    }

    /// <summary>
    /// One page carrying <paramref name="markedText"/> and a single
    /// <c>/Redact</c> annotation (§12.5.6.23) over it — a reviewer's unapplied
    /// proposal, with the marked content still fully present.
    /// </summary>
    private static byte[] BuildPdfWithRedactAnnotation(
        string markedText,
        string title = "Draft under review")
    {
        var content = $"BT /F1 12 Tf 72 700 Td ({markedText}) Tj ET";
        var builder = new StringBuilder();
        var offsets = new long[8];
        void Mark(int number) => offsets[number] = builder.Length;

        builder.Append("%PDF-1.7\n");
        Mark(1);
        builder.Append("1 0 obj <</Type/Catalog/Pages 2 0 R>> endobj\n");
        Mark(2);
        builder.Append("2 0 obj <</Type/Pages/Count 1/Kids[3 0 R]>> endobj\n");
        Mark(3);
        builder.Append("3 0 obj <</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]")
            .Append("/Resources<</Font<</F1 6 0 R>>>>/Contents 4 0 R/Annots[5 0 R]>> endobj\n");
        Mark(4);
        builder.Append("4 0 obj <</Length ").Append(content.Length).Append(">>\nstream\n")
            .Append(content).Append("\nendstream endobj\n");
        Mark(5);
        builder.Append("5 0 obj <</Type/Annot/Subtype/Redact/Rect[70 695 200 715]")
            .Append("/F 4/QuadPoints[70 715 200 715 70 695 200 695]>> endobj\n");
        Mark(6);
        builder.Append("6 0 obj <</Type/Font/Subtype/Type1/BaseFont/Helvetica>> endobj\n");
        Mark(7);
        builder.Append($"7 0 obj <</Title({title})>> endobj\n");

        var xref = builder.Length;
        builder.Append("xref\n0 8\n0000000000 65535 f \n");
        for (var i = 1; i <= 7; i++)
            builder.Append(offsets[i].ToString("D10")).Append(" 00000 n \n");
        builder.Append("trailer <</Size 8/Root 1 0 R/Info 7 0 R>>\nstartxref\n")
            .Append(xref)
            .Append("\n%%EOF\n");
        return Encoding.ASCII.GetBytes(builder.ToString());
    }

    private static byte[] BuildPdfWithMetadataAndEmbeddedFile(
        string title,
        string embeddedFileName,
        string embeddedContent)
    {
        var builder = new StringBuilder();
        var offsets = new long[9];
        void Mark(int number) => offsets[number] = builder.Length;

        builder.Append("%PDF-1.7\n");
        Mark(1);
        builder.Append("1 0 obj <</Type/Catalog/Pages 2 0 R/Names 4 0 R>> endobj\n");
        Mark(2);
        builder.Append("2 0 obj <</Type/Pages/Count 1/Kids[3 0 R]>> endobj\n");
        Mark(3);
        builder.Append("3 0 obj <</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/Resources<<>>>> endobj\n");
        Mark(4);
        builder.Append("4 0 obj <</EmbeddedFiles 5 0 R>> endobj\n");
        Mark(5);
        builder.Append($"5 0 obj <</Names[({embeddedFileName}) 6 0 R]>> endobj\n");
        Mark(6);
        builder.Append($"6 0 obj <</Type/Filespec/F({embeddedFileName})/EF<</F 7 0 R>>>> endobj\n");
        Mark(7);
        var fileBytes = Encoding.UTF8.GetBytes(embeddedContent);
        builder.Append("7 0 obj <</Type/EmbeddedFile/Length ")
            .Append(fileBytes.Length)
            .Append(">>\nstream\n")
            .Append(embeddedContent)
            .Append("\nendstream endobj\n");
        Mark(8);
        builder.Append($"8 0 obj <</Title({title})>> endobj\n");

        var xref = builder.Length;
        builder.Append("xref\n0 9\n0000000000 65535 f \n");
        for (var i = 1; i <= 8; i++)
            builder.Append(offsets[i].ToString("D10")).Append(" 00000 n \n");
        builder.Append("trailer <</Size 9/Root 1 0 R/Info 8 0 R>>\nstartxref\n")
            .Append(xref)
            .Append("\n%%EOF\n");
        return Encoding.ASCII.GetBytes(builder.ToString());
    }
}
