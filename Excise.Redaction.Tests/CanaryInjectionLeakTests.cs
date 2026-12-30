using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Text.Segmentation;

/// <summary>
/// #1115 — leak score by CANARY INJECTION, not term sampling.
///
/// <para>Sampling a real document's own words to measure leaks cannot work even
/// in principle: leak rate tracked term FREQUENCY (12% rare → 57% frequent),
/// because a common word ("your") lives in JavaScript, field names and other
/// carriers that have nothing to do with the redaction. A unique token removes
/// the confound entirely:</para>
///
/// <list type="bullet">
///   <item>it cannot occur incidentally, so any survival IS a leak;</item>
///   <item>its absence everywhere is a real pass, not a lucky sample.</item>
/// </list>
///
/// <para>One tiny corpus-free fixture per carrier, the token placed in exactly
/// ONE of them; redact the token; then scan EVERY carrier with the
/// carrier-agnostic, decompress-aware <see cref="SavedPdfLeakScanner"/>. The
/// result is a checklist with a definite answer per row, not a probability.
/// This is the measurement #1114 could not make.</para>
/// </summary>
public class CanaryInjectionLeakTests
{
    // Deliberately unique and un-guessable. Long enough to clear the 3-char
    // carrier-scrub floor, and hyphenated so it survives verbatim in dict values.
    private const string Canary = "EXCISE-CANARY-7Q4F";

    public enum Carrier
    {
        PageContent,        // the baseline
        TjSplit,            // canary split across a TJ array — defeats byte matching
        FormXObject,        // #355 / #1040
        AnnotationContents, // #608
        AnnotationSubj,     // /Subj on a markup annotation (Table 170, §12.5.6.2) — never scrubbed before this fix
        RedactOverlayText,  // /OverlayText on a /Redact annotation (Table 192, §12.5.6.23) — never scrubbed before this fix
        AnnotationAppearanceStream, // text drawn in a non-Widget annotation's /AP /N (§12.5.5) — invisible to extraction/redaction before this fix
        AcroFormValue,      // /V — #1038
        AcroFormFieldName,  // /T — #1130 (fixed this session)
        AcroFormTooltip,    // /TU — #1130
        StructActualText,   // /ActualText on a StructElem — #636
        InlineActualText,   // /ActualText inline in a BDC property list — #1182
        InfoTitle,          // /Info — #608
        XmpCatalog,         // catalog /Metadata — #608
        XmpPage,            // page /Metadata — #1129 (fixed this session)
        OutlineTitle,       // #608
        OutlineTitleIndirect, // /Title stored as an indirect string object — #1155
        LinkUri,            // link annotation /A /URI — #1155
        OpenActionUri,      // catalog /OpenAction /URI — #1168
        CatalogAaUri,       // catalog /AA /WC /URI — #1168
        AnnotAaUri,         // annotation /AA /Bl /URI — #1168
        FieldActionUri,     // AcroForm field /A /URI — #1168
        OutlineActionUri,   // outline item /A /URI (not /Title) — #1168
        EmbeddedFile,       // never tested before #1115
        JavaScript,         // never tested before #1115
    }

    // Carriers that CURRENTLY leak — RedactText's document-level scrub does not
    // yet cover them (measured, not assumed: ScrubTerms covers /Info, XMP,
    // /T+/TU, outlines and annotation /Contents, and nothing else). Listed so the
    // checklist stays green while each leak is tracked, exactly as the issue asks
    // ("a carrier checklist with a definite answer per row"). Bidirectionally
    // enforced below: a listed carrier that has become clean FAILS until its
    // entry is deleted, so the checklist can never drift back to claiming
    // coverage it lost. Each MUST carry an issue number. All four are #1151.
    // #1151 CLOSED — all four carriers the #1115 checklist found are now scrubbed
    // by ScrubTerms and stay clean, verified here: StructActualText
    // (ScrubStructTree), AcroFormValue (/V,/DV), JavaScript (ScrubJavaScript),
    // EmbeddedFile (ScrubEmbeddedFiles removes the matching attachment). An entry
    // reappearing here is a regression; the checklist enforces both directions.
    private static readonly Dictionary<Carrier, string> KnownLeaks = new();

    /// <summary>
    /// #1199's machine-readable carrier coverage matrix. Deriving it directly
    /// from the enum means adding a new carrier to the fixture builder also
    /// adds a test row; there is no second hand-maintained attribute list that
    /// can omit it (as InlineActualText previously was).
    /// </summary>
    public static IEnumerable<object[]> CarrierMatrix()
        => Enum.GetValues<Carrier>().Select(carrier => new object[] { carrier });

    [Theory]
    [MemberData(nameof(CarrierMatrix))]
    public void RedactingTheCanary_RemovesItFromEveryCarrier(Carrier carrier)
    {
        var pdf = BuildCanaryPdf(carrier);

        // TjSplit lives in the content stream as three kerned fragments, so the
        // contiguous token is NOT in the bytes — a byte scan cannot see it in
        // either direction (the exact confound #1114 hit). Measure it through the
        // extractor, which reassembles the run, instead of the carrier scanner.
        if (carrier == Carrier.TjSplit)
        {
            using (var before = PdfDocument.Open(pdf))
                before.GetPage(1).Text.Replace(" ", "").Should().Contain(Canary,
                    "guard: the extractor must reassemble the split canary before redaction");
            using var doc0 = PdfDocument.Open(pdf);
            doc0.RedactText(Canary, RedactionOptions.Default);
            doc0.GetPage(1).Text.Replace(" ", "").Should().NotContain(Canary,
                "the split canary must be gone from the extracted text after redaction");

            // The extractor must not referee itself (#2034): the scanner joins
            // the strings of the kerned TJ, so the split canary is visible to it.
            SavedPdfLeakScanner.FindTerm(pdf, Canary).Should().NotBeEmpty(
                "guard: the scanner must see the split canary in the fixture");
            using var splitSaved = new MemoryStream();
            doc0.Save(splitSaved);
            SavedPdfLeakScanner.FindTerm(splitSaved.ToArray(), Canary).Should().BeEmpty(
                "the split canary must not be drawn by any saved stream");
            return;
        }

        // GUARD: the fixture must actually put the canary in this carrier, or the
        // assertion below passes on a document that never held it — the exact
        // way three leaks shipped past a green suite (CLAUDE.md).
        SavedPdfLeakScanner.FindTerm(pdf, Canary).Should().NotBeEmpty(
            $"the {carrier} fixture must contain the canary before redaction");

        byte[] saved;
        using (var doc = PdfDocument.Open(pdf))
        {
            doc.RedactText(Canary, RedactionOptions.Default);
            using var ms = new MemoryStream();
            doc.Save(ms);
            saved = ms.ToArray();
        }

        var hits = SavedPdfLeakScanner.FindTerm(saved, Canary);

        if (KnownLeaks.TryGetValue(carrier, out var issue))
        {
            hits.Should().NotBeEmpty(
                $"{carrier} is a KNOWN unscrubbed carrier ({issue}); if it is now clean, " +
                "delete its KnownLeaks entry so the checklist tells the truth");
            return;
        }

        hits.Should().BeEmpty(
            $"redacting the canary must remove it from the {carrier} carrier — a survival " +
            "here is a definite leak (the token cannot occur incidentally)");
    }

    /// <summary>
    /// The differential counterpart to <see cref="RedactingTheCanary_RemovesItFromEveryCarrier"/>:
    /// every assertion there goes through <see cref="SavedPdfLeakScanner"/> --
    /// excise's own carrier-agnostic byte scanner, still excise code reading
    /// excise output. This asks qpdf to decode the saved file's object graph
    /// instead (its own JSON dump, which resolves compressed /ObjStm content
    /// the way qpdf's own decompressor understands it -- a genuinely
    /// independent reader, not a second copy of excise's scan logic), so a
    /// blind spot shared by excise's scrubber and excise's scanner can't
    /// both agree and both be wrong.
    ///
    /// Excludes <see cref="Carrier.TjSplit"/> for the same reason the
    /// existing test does: the canary is split across three kerned TJ
    /// fragments and is not contiguous in ANY byte-level view, qpdf's
    /// included -- only an extractor that reassembles the run can see it,
    /// which is exactly what the existing test's special case already
    /// measures.
    /// </summary>
    [Theory]
    [MemberData(nameof(CarrierMatrix))]
    public void RedactingTheCanary_RemovesItFromEveryCarrier_ConfirmedByQpdf(Carrier carrier)
    {
        if (carrier == Carrier.TjSplit)
            return; // covered by the extractor-based assertion in the sibling test.

        var qpdf = FindQpdf();
        OracleTools.Require(qpdf is not null, "qpdf not on PATH");

        var pdf = BuildCanaryPdf(carrier);

        QpdfContainsCanary(qpdf!, pdf).Should().BeTrue(
            $"guard: qpdf's own object-graph view must independently confirm the canary is present " +
            $"in the {carrier} fixture before redaction, or a clean result afterward would prove nothing");

        byte[] saved;
        using (var doc = PdfDocument.Open(pdf))
        {
            doc.RedactText(Canary, RedactionOptions.Default);
            using var ms = new MemoryStream();
            doc.Save(ms);
            saved = ms.ToArray();
        }

        var stillPresent = QpdfContainsCanary(qpdf!, saved);

        if (KnownLeaks.TryGetValue(carrier, out var issue))
        {
            stillPresent.Should().BeTrue(
                $"{carrier} is a KNOWN unscrubbed carrier ({issue}); if qpdf now independently confirms " +
                "it clean, delete its KnownLeaks entry so the checklist tells the truth");
            return;
        }

        stillPresent.Should().BeFalse(
            $"redacting the canary must remove it from the {carrier} carrier in qpdf's own independent " +
            "view of the saved file -- not merely from excise's own scanner's view of it");
    }

    private static string? FindQpdf()
    {
        var envPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in envPath.Split(Path.PathSeparator))
        {
            var candidate = Path.Combine(dir, "qpdf");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>Whether the canary appears anywhere in qpdf's own
    /// decompressed QDF-mode dump of <paramref name="pdfBytes"/> -- unlike
    /// <c>--json=1 --json-key=objects</c> (dictionary metadata only, stream
    /// BODIES omitted -- confirmed empirically: it cannot see a canary
    /// planted in a content stream or an embedded-file payload at all, a
    /// false negative caught by this method's own first draft failing on
    /// carrier PageContent, the simplest possible case), <c>--qdf
    /// --object-streams=disable</c> decompresses every stream, including
    /// content streams and attachment payloads, into readable text.</summary>
    private static bool QpdfContainsCanary(string qpdfPath, byte[] pdfBytes)
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"excise-canary-qpdf-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(tempFile, pdfBytes);
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(qpdfPath)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("--qdf");
            psi.ArgumentList.Add("--object-streams=disable");
            psi.ArgumentList.Add(tempFile);
            psi.ArgumentList.Add("-");

            using var proc = System.Diagnostics.Process.Start(psi)!;
            var stdout = proc.StandardOutput.ReadToEnd();
            proc.StandardError.ReadToEnd();
            proc.WaitForExit(30_000);

            return stdout.Contains(Canary, StringComparison.Ordinal);
        }
        finally
        {
            try { File.Delete(tempFile); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void SavedByteOracle_RejectsAnIntentionalCanarySurvivalMutation()
    {
        // #1199: demonstrate the detector, rather than merely trusting a
        // passing production output. Appending post-EOF bytes is a deliberate
        // saved-file leak mutation: readers ignore it, but an attacker can
        // recover it, and the carrier-agnostic scanner must still fail.
        var input = BuildCanaryPdf(Carrier.PageContent);
        byte[] saved;
        using (var doc = PdfDocument.Open(input))
        {
            doc.RedactText(Canary, RedactionOptions.Default);
            using var stream = new MemoryStream();
            doc.Save(stream);
            saved = stream.ToArray();
        }

        SavedPdfLeakScanner.FindTerm(saved, Canary).Should().BeEmpty(
            "guard: the unmutated output must be clean before testing the oracle");

        var mutated = saved.Concat(Encoding.Latin1.GetBytes($"\n% leaked {Canary}\n")).ToArray();
        SavedPdfLeakScanner.FindTerm(mutated, Canary).Should().NotBeEmpty(
            "the saved-byte oracle must reject a deliberately reintroduced canary (#1199)");
    }

    [Fact]
    public void AnnotationFileAttachment_IsDiscoveredByGetEmbeddedFiles()
    {
        // #1428: a /FileAttachment annotation's own /FS was invisible to
        // GetEmbeddedFiles() entirely -- not registered in
        // /Catalog/Names/EmbeddedFiles or /AF, the only two places the parser
        // looked before this fix. No document-level attachment registration
        // anywhere in this fixture.
        var content = "BT /F1 14 Tf 72 700 Td (Body text) Tj ET\n";
        var body = Encoding.Latin1.GetBytes(content);
        var payload = "attachment payload\n";
        var pdf = Encoding.Latin1.GetBytes(
            "%PDF-1.7\n" +
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n" +
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n" +
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R " +
            "/Resources << /Font << /F1 5 0 R >> >> /Annots [6 0 R] >>\nendobj\n" +
            $"4 0 obj\n<< /Length {body.Length} >>\nstream\n{content}endstream\nendobj\n" +
            "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n" +
            "6 0 obj\n<< /Type /Annot /Subtype /FileAttachment /Rect [72 600 92 620] " +
            "/FS 7 0 R >>\nendobj\n" +
            "7 0 obj\n<< /Type /Filespec /F (secret.txt) /Desc (attachment description) " +
            "/EF << /F 8 0 R >> >>\nendobj\n" +
            $"8 0 obj\n<< /Type /EmbeddedFile /Length {payload.Length} >>\nstream\n{payload}endstream\nendobj\n" +
            "trailer\n<< /Root 1 0 R /Size 9 >>\n%%EOF\n");

        using var doc = PdfDocument.Open(pdf);

        doc.HasEmbeddedFiles.Should().BeTrue();
        var files = doc.GetEmbeddedFiles();
        files.Should().ContainSingle(f => f.FileName == "secret.txt" && f.Description == "attachment description");
    }

    [Fact]
    public void RedactText_RemovesAnnotationFileAttachment_WhenPayloadContainsTheTerm()
    {
        // #1428: the security consequence of the discovery gap above --
        // RedactText's document-level scrub only ever walked
        // /Catalog/Names/EmbeddedFiles and /AF, so an annotation-only
        // attachment's description, filename and payload all survived
        // redaction undetected, and the annotation itself was never removed.
        var content = "BT /F1 14 Tf 72 700 Td (Body text) Tj ET\n";
        var body = Encoding.Latin1.GetBytes(content);
        var payload = $"note: {Canary}\n";
        var pdf = Encoding.Latin1.GetBytes(
            "%PDF-1.7\n" +
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n" +
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n" +
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R " +
            "/Resources << /Font << /F1 5 0 R >> >> /Annots [6 0 R] >>\nendobj\n" +
            $"4 0 obj\n<< /Length {body.Length} >>\nstream\n{content}endstream\nendobj\n" +
            "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n" +
            "6 0 obj\n<< /Type /Annot /Subtype /FileAttachment /Rect [72 600 92 620] " +
            "/FS 7 0 R >>\nendobj\n" +
            "7 0 obj\n<< /Type /Filespec /F (secret.txt) /EF << /F 8 0 R >> >>\nendobj\n" +
            $"8 0 obj\n<< /Type /EmbeddedFile /Length {payload.Length} >>\nstream\n{payload}endstream\nendobj\n" +
            "trailer\n<< /Root 1 0 R /Size 9 >>\n%%EOF\n");

        SavedPdfLeakScanner.FindTerm(pdf, Canary).Should().NotBeEmpty(
            "guard: the fixture must contain the canary before redaction");

        byte[] saved;
        using (var doc = PdfDocument.Open(pdf))
        {
            doc.RedactText(Canary, RedactionOptions.Default);
            using var ms = new MemoryStream();
            doc.Save(ms);
            saved = ms.ToArray();
        }

        SavedPdfLeakScanner.FindTerm(saved, Canary).Should().BeEmpty(
            "the annotation-only attachment carrying the term must be removed");
        using var reopened = PdfDocument.Open(saved);
        reopened.GetEmbeddedFiles().Should().BeEmpty();
    }

    [Fact]
    public void RedactText_RemovesEmbeddedFile_WhenOnlyDescriptionContainsTheTerm()
    {
        // #1428: ScrubEmbeddedFiles previously matched ONLY on the decoded
        // payload bytes -- an attachment whose /Desc carries the term but
        // whose payload doesn't was never flagged for removal at all.
        var content = "BT /F1 14 Tf 72 700 Td (Body text) Tj ET\n";
        var body = Encoding.Latin1.GetBytes(content);
        var payload = "unrelated payload content\n";
        var pdf = Encoding.Latin1.GetBytes(
            "%PDF-1.7\n" +
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles 6 0 R >> >>\nendobj\n" +
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n" +
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R " +
            "/Resources << /Font << /F1 5 0 R >> >> >>\nendobj\n" +
            $"4 0 obj\n<< /Length {body.Length} >>\nstream\n{content}endstream\nendobj\n" +
            "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n" +
            "6 0 obj\n<< /Names [(secret.txt) 7 0 R] >>\nendobj\n" +
            $"7 0 obj\n<< /Type /Filespec /F (secret.txt) /Desc ({Canary}) /EF << /F 8 0 R >> >>\nendobj\n" +
            $"8 0 obj\n<< /Type /EmbeddedFile /Length {payload.Length} >>\nstream\n{payload}endstream\nendobj\n" +
            "trailer\n<< /Root 1 0 R /Size 9 >>\n%%EOF\n");

        SavedPdfLeakScanner.FindTerm(pdf, Canary).Should().NotBeEmpty(
            "guard: the fixture must contain the canary before redaction");

        byte[] saved;
        using (var doc = PdfDocument.Open(pdf))
        {
            doc.RedactText(Canary, RedactionOptions.Default);
            using var ms = new MemoryStream();
            doc.Save(ms);
            saved = ms.ToArray();
        }

        SavedPdfLeakScanner.FindTerm(saved, Canary).Should().BeEmpty(
            "the attachment whose /Desc (not payload) carries the term must still be removed");
        using var reopened = PdfDocument.Open(saved);
        reopened.GetEmbeddedFiles().Should().BeEmpty();
    }

    [Fact]
    public void EmbeddedFileScrub_RemovesTheAttachmentWithTheTerm_KeepsUnrelatedOnes()
    {
        // #1151 — selective, not wholesale: an attachment containing the term is
        // removed; an UNRELATED attachment must survive (over-removal is
        // collateral). Two attachments, one carries the canary.
        // Since #1572 (Marc, 2026-09-17) redaction removes EVERY attachment by
        // default, so the selective contract belongs to KeepAttachments.
        var content = "BT /F1 14 Tf 72 700 Td (Body text) Tj ET\n";
        var body = Encoding.Latin1.GetBytes(content);
        var secret = $"note: {Canary}\n";
        var keep = "unrelated attachment content\n";
        var pdf = Encoding.Latin1.GetBytes(
            "%PDF-1.7\n" +
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles 6 0 R >> >>\nendobj\n" +
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n" +
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R " +
            "/Resources << /Font << /F1 5 0 R >> >> >>\nendobj\n" +
            $"4 0 obj\n<< /Length {body.Length} >>\nstream\n{content}endstream\nendobj\n" +
            "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n" +
            "6 0 obj\n<< /Names [(secret.txt) 7 0 R (keep.txt) 8 0 R] >>\nendobj\n" +
            "7 0 obj\n<< /Type /Filespec /F (secret.txt) /EF << /F 9 0 R >> >>\nendobj\n" +
            "8 0 obj\n<< /Type /Filespec /F (keep.txt) /EF << /F 10 0 R >> >>\nendobj\n" +
            $"9 0 obj\n<< /Type /EmbeddedFile /Length {secret.Length} >>\nstream\n{secret}endstream\nendobj\n" +
            $"10 0 obj\n<< /Type /EmbeddedFile /Length {keep.Length} >>\nstream\n{keep}endstream\nendobj\n" +
            "trailer\n<< /Root 1 0 R /Size 11 >>\n%%EOF\n");

        byte[] saved;
        using (var doc = PdfDocument.Open(pdf))
        {
            doc.RedactText(Canary, new RedactionOptions { KeepAttachments = true });
            using var ms = new MemoryStream();
            doc.Save(ms);
            saved = ms.ToArray();
        }

        SavedPdfLeakScanner.FindTerm(saved, Canary).Should().BeEmpty(
            "the attachment carrying the term must be removed");
        using var re = PdfDocument.Open(saved);
        re.GetEmbeddedFiles().Should().ContainSingle(f => f.FileName == "keep.txt",
            "the unrelated attachment must survive — removal is selective, not wholesale");
    }

    [Fact]
    public void RedactText_RemovesAnnotationFileAttachment_WhenCatalogLevelAttachmentAlsoPresent()
    {
        // #1428 regression guard: ParseEmbeddedFiles originally had
        // `if (result.Count > 0) return result;` after the catalog-level walk,
        // which silently skipped the annotation-level /FileAttachment walk
        // whenever the document ALSO had a /Catalog/Names/EmbeddedFiles entry
        // -- the common case a real document mixes both in. None of the other
        // #1428 tests exercise catalog-level and annotation-level attachments
        // coexisting on the same document, so this scenario had no direct pin
        // beyond the code-reading that caught it. Run with KeepAttachments:
        // the default (#1572) removes every attachment, which cannot show
        // whether the annotation walk ran.
        var content = "BT /F1 14 Tf 72 700 Td (Body text) Tj ET\n";
        var body = Encoding.Latin1.GetBytes(content);
        var keep = "unrelated catalog-level attachment\n";
        var secret = $"note: {Canary}\n";
        var pdf = Encoding.Latin1.GetBytes(
            "%PDF-1.7\n" +
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles 6 0 R >> >>\nendobj\n" +
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n" +
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R " +
            "/Resources << /Font << /F1 5 0 R >> >> /Annots [11 0 R] >>\nendobj\n" +
            $"4 0 obj\n<< /Length {body.Length} >>\nstream\n{content}endstream\nendobj\n" +
            "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n" +
            "6 0 obj\n<< /Names [(keep.txt) 7 0 R] >>\nendobj\n" +
            "7 0 obj\n<< /Type /Filespec /F (keep.txt) /EF << /F 8 0 R >> >>\nendobj\n" +
            $"8 0 obj\n<< /Type /EmbeddedFile /Length {keep.Length} >>\nstream\n{keep}endstream\nendobj\n" +
            "11 0 obj\n<< /Type /Annot /Subtype /FileAttachment /Rect [72 600 92 620] " +
            "/FS 12 0 R >>\nendobj\n" +
            "12 0 obj\n<< /Type /Filespec /F (secret.txt) /EF << /F 13 0 R >> >>\nendobj\n" +
            $"13 0 obj\n<< /Type /EmbeddedFile /Length {secret.Length} >>\nstream\n{secret}endstream\nendobj\n" +
            "trailer\n<< /Root 1 0 R /Size 14 >>\n%%EOF\n");

        using (var probe = PdfDocument.Open(pdf))
        {
            probe.GetEmbeddedFiles().Should().HaveCount(2,
                "guard: both the catalog-level and annotation-level attachments must be discovered before redaction");
        }
        SavedPdfLeakScanner.FindTerm(pdf, Canary).Should().NotBeEmpty(
            "guard: the fixture must contain the canary before redaction");

        byte[] saved;
        using (var doc = PdfDocument.Open(pdf))
        {
            doc.RedactText(Canary, new RedactionOptions { KeepAttachments = true });
            using var ms = new MemoryStream();
            doc.Save(ms);
            saved = ms.ToArray();
        }

        SavedPdfLeakScanner.FindTerm(saved, Canary).Should().BeEmpty(
            "the annotation-level attachment carrying the term must be removed even when a catalog-level attachment also exists");
        using var reopened = PdfDocument.Open(saved);
        reopened.GetEmbeddedFiles().Should().ContainSingle(f => f.FileName == "keep.txt",
            "the unrelated catalog-level attachment must survive — removal is selective, not wholesale");
    }

    // ── fixture assembly ────────────────────────────────────────────────────

    /// <summary>
    /// A one-page PDF with the canary in exactly <paramref name="carrier"/>. The
    /// page always carries innocent body text so it is a valid page whichever
    /// carrier is exercised; RedactText scrubs document-level carriers even when
    /// no glyph on the page matches (#896).
    /// </summary>
    private static byte[] BuildCanaryPdf(Carrier carrier)
    {
        string PageText() => carrier switch
        {
            Carrier.PageContent => $"BT /F1 14 Tf 72 700 Td (Body {Canary} text) Tj ET\n",
            Carrier.TjSplit =>
                // Canary split across TJ elements with kerning — the non-contiguous
                // case that defeats a raw byte scan of the content stream.
                "BT /F1 14 Tf 72 700 Td [(EXCISE-) -30 (CANARY-) -30 (7Q4F)] TJ ET\n",
            // The XObject must actually be DRAWN, or its canary is never rendered,
            // never extracted, never matched — a fixture that proves nothing.
            Carrier.FormXObject => "q 1 0 0 1 100 600 cm /Fm0 Do Q\n",
            Carrier.InlineActualText =>
                // #1182 — the canary in an inline marked-content /ActualText, the
                // form glyph removal passed through verbatim. Visible glyphs carry
                // it too (that is what /ActualText substitutes for), so RedactText
                // triggers the area scrub that must also strip the property list.
                $"/Span << /ActualText ({Canary}) >> BDC\n" +
                $"BT /F1 14 Tf 72 700 Td ({Canary}) Tj ET\n" +
                "EMC\n",
            _ => "BT /F1 14 Tf 72 700 Td (Body text only) Tj ET\n",
        };

        var content = Encoding.Latin1.GetBytes(PageText());

        var catalogExtras = new StringBuilder();
        var pageExtras = new StringBuilder();
        var extraObjects = new List<string>();   // object bodies for obj 6..N
        int nextObj = 6;
        int Reserve() => nextObj++;

        switch (carrier)
        {
            case Carrier.FormXObject:
                {
                    int xo = Reserve();
                    pageExtras.Append($" /Resources << /Font << /F1 5 0 R >> /XObject << /Fm0 {xo} 0 R >> >>");
                    var xoContent = $"BT /F1 12 Tf 5 20 Td ({Canary}) Tj ET\n";
                    extraObjects.Add($"{xo} 0 obj\n<< /Type /XObject /Subtype /Form /BBox [0 0 300 60] " +
                        $"/Resources << /Font << /F1 5 0 R >> >> /Length {xoContent.Length} >>\nstream\n{xoContent}endstream\nendobj\n");
                    break;
                }
            case Carrier.AnnotationContents:
                {
                    int an = Reserve();
                    pageExtras.Append($" /Annots [{an} 0 R]");
                    extraObjects.Add($"{an} 0 obj\n<< /Type /Annot /Subtype /Text /Rect [72 700 92 720] " +
                        $"/Contents ({Canary}) >>\nendobj\n");
                    break;
                }
            case Carrier.AnnotationSubj:
                {
                    // /Contents deliberately unrelated so this row isolates /Subj —
                    // a survival here can't be explained by the (already-scrubbed)
                    // /Contents carrier accidentally covering for it.
                    int an = Reserve();
                    pageExtras.Append($" /Annots [{an} 0 R]");
                    extraObjects.Add($"{an} 0 obj\n<< /Type /Annot /Subtype /Highlight /Rect [72 700 92 720] " +
                        $"/Contents (unrelated) /Subj ({Canary}) /QuadPoints [72 720 92 720 72 700 92 700] >>\nendobj\n");
                    break;
                }
            case Carrier.RedactOverlayText:
                {
                    int an = Reserve();
                    pageExtras.Append($" /Annots [{an} 0 R]");
                    extraObjects.Add($"{an} 0 obj\n<< /Type /Annot /Subtype /Redact /Rect [72 700 92 720] " +
                        $"/QuadPoints [72 720 92 720 72 700 92 700] /OverlayText ({Canary}) >>\nendobj\n");
                    break;
                }
            case Carrier.AnnotationAppearanceStream:
                {
                    // The measured real-world shape (#1428): a Stamp annotation
                    // with no /Contents at all, whose /AP /N draws the canary as
                    // real glyphs -- exactly how a stamp's face text, a watermark,
                    // or a Screen/Line caption is actually authored.
                    int an = Reserve();
                    int ap = Reserve();
                    pageExtras.Append($" /Annots [{an} 0 R]");
                    var apContent = $"BT /F1 12 Tf 2 2 Td ({Canary}) Tj ET\n";
                    extraObjects.Add($"{an} 0 obj\n<< /Type /Annot /Subtype /Stamp /Rect [72 700 172 720] " +
                        $"/AP << /N {ap} 0 R >> >>\nendobj\n");
                    extraObjects.Add($"{ap} 0 obj\n<< /Type /XObject /Subtype /Form /BBox [0 0 100 20] " +
                        $"/Resources << /Font << /F1 5 0 R >> >> /Length {apContent.Length} >>\nstream\n{apContent}endstream\nendobj\n");
                    break;
                }
            case Carrier.AcroFormValue:
            case Carrier.AcroFormFieldName:
            case Carrier.AcroFormTooltip:
                {
                    int fld = Reserve();
                    catalogExtras.Append($" /AcroForm << /Fields [{fld} 0 R] >>");
                    var t = carrier == Carrier.AcroFormFieldName ? Canary : "field1";
                    var tu = carrier == Carrier.AcroFormTooltip ? Canary : "Enter a value";
                    var v = carrier == Carrier.AcroFormValue ? Canary : "unrelated";
                    extraObjects.Add($"{fld} 0 obj\n<< /FT /Tx /T ({t}) /TU ({tu}) /V ({v}) >>\nendobj\n");
                    break;
                }
            case Carrier.StructActualText:
                {
                    int st = Reserve(); int el = Reserve();
                    catalogExtras.Append($" /StructTreeRoot {st} 0 R");
                    extraObjects.Add($"{st} 0 obj\n<< /Type /StructTreeRoot /K {el} 0 R >>\nendobj\n");
                    extraObjects.Add($"{el} 0 obj\n<< /Type /StructElem /S /P /ActualText ({Canary}) >>\nendobj\n");
                    break;
                }
            case Carrier.InfoTitle:
                // /Info is wired through the trailer below.
                break;
            case Carrier.XmpCatalog:
                {
                    int md = Reserve();
                    catalogExtras.Append($" /Metadata {md} 0 R");
                    extraObjects.Add(XmpObject(md));
                    break;
                }
            case Carrier.XmpPage:
                {
                    int md = Reserve();
                    pageExtras.Append($" /Metadata {md} 0 R");
                    extraObjects.Add(XmpObject(md));
                    break;
                }
            case Carrier.OutlineTitle:
                {
                    int ol = Reserve(); int item = Reserve();
                    catalogExtras.Append($" /Outlines {ol} 0 R");
                    extraObjects.Add($"{ol} 0 obj\n<< /Type /Outlines /First {item} 0 R /Last {item} 0 R /Count 1 >>\nendobj\n");
                    extraObjects.Add($"{item} 0 obj\n<< /Title ({Canary}) /Parent {ol} 0 R >>\nendobj\n");
                    break;
                }
            case Carrier.OutlineTitleIndirect:
                {
                    // #1155: the corpus (foss-primer) stores every bookmark title as
                    // an INDIRECT string object — /Title N 0 R, not /Title (literal).
                    // GetDirectStringOrNull returns null on that shape, so ScrubOutlines
                    // walked past the carrier while the direct-literal OutlineTitle
                    // fixture above stayed green. This is the fixture that reproduces
                    // the leak the suite missed.
                    int ol = Reserve(); int item = Reserve(); int titleStr = Reserve();
                    catalogExtras.Append($" /Outlines {ol} 0 R");
                    extraObjects.Add($"{ol} 0 obj\n<< /Type /Outlines /First {item} 0 R /Last {item} 0 R /Count 1 >>\nendobj\n");
                    extraObjects.Add($"{item} 0 obj\n<< /Title {titleStr} 0 R /Parent {ol} 0 R >>\nendobj\n");
                    extraObjects.Add($"{titleStr} 0 obj\n({Canary})\nendobj\n");
                    break;
                }
            case Carrier.LinkUri:
                {
                    // #1155: irs-1040-instructions restated the redacted term in a
                    // link annotation's URI action (/A /S /URI /URI (…term…)). The
                    // annotation /Contents loop scrubbed /Contents and left /A /URI —
                    // an intra-annotation asymmetry.
                    int an = Reserve();
                    pageExtras.Append($" /Annots [{an} 0 R]");
                    extraObjects.Add($"{an} 0 obj\n<< /Type /Annot /Subtype /Link /Rect [72 700 200 720] " +
                        $"/A << /S /URI /URI (https://example.com/{Canary}/page) >> >>\nendobj\n");
                    break;
                }
            case Carrier.OpenActionUri:
                {
                    // #1168: the document-open action (§12.6) can be a URI action.
                    catalogExtras.Append($" /OpenAction << /S /URI /URI (https://example.com/{Canary}/open) >>");
                    break;
                }
            case Carrier.CatalogAaUri:
                {
                    // #1168: catalog /AA (§12.6.3) — /WC (will-close) URI action.
                    catalogExtras.Append($" /AA << /WC << /S /URI /URI (https://example.com/{Canary}/wc) >> >>");
                    break;
                }
            case Carrier.AnnotAaUri:
                {
                    // #1168: a widget/link annotation's additional actions — /Bl on
                    // blur — carry a URI action reached by neither /Contents nor /A.
                    int an = Reserve();
                    pageExtras.Append($" /Annots [{an} 0 R]");
                    extraObjects.Add($"{an} 0 obj\n<< /Type /Annot /Subtype /Link /Rect [72 700 200 720] " +
                        $"/AA << /Bl << /S /URI /URI (https://example.com/{Canary}/bl) >> >> >>\nendobj\n");
                    break;
                }
            case Carrier.FieldActionUri:
                {
                    // #1168: an AcroForm field's /A URI action.
                    int fld = Reserve();
                    catalogExtras.Append($" /AcroForm << /Fields [{fld} 0 R] >>");
                    extraObjects.Add($"{fld} 0 obj\n<< /FT /Btn /T (btn1) " +
                        $"/A << /S /URI /URI (https://example.com/{Canary}/field) >> >>\nendobj\n");
                    break;
                }
            case Carrier.OutlineActionUri:
                {
                    // #1168: a bookmark whose action is a URI (/A /S /URI), distinct
                    // from the /Title carrier ScrubOutlines already handles.
                    int ol = Reserve(); int item = Reserve();
                    catalogExtras.Append($" /Outlines {ol} 0 R");
                    extraObjects.Add($"{ol} 0 obj\n<< /Type /Outlines /First {item} 0 R /Last {item} 0 R /Count 1 >>\nendobj\n");
                    extraObjects.Add($"{item} 0 obj\n<< /Title (Bookmark) /Parent {ol} 0 R " +
                        $"/A << /S /URI /URI (https://example.com/{Canary}/outline) >> >>\nendobj\n");
                    break;
                }
            case Carrier.EmbeddedFile:
                {
                    int names = Reserve(); int ef = Reserve(); int fs = Reserve();
                    catalogExtras.Append($" /Names << /EmbeddedFiles {names} 0 R >>");
                    extraObjects.Add($"{names} 0 obj\n<< /Names [(attachment.txt) {fs} 0 R] >>\nendobj\n");
                    extraObjects.Add($"{fs} 0 obj\n<< /Type /Filespec /F (attachment.txt) /EF << /F {ef} 0 R >> >>\nendobj\n");
                    var efData = $"secret note: {Canary}\n";
                    extraObjects.Add($"{ef} 0 obj\n<< /Type /EmbeddedFile /Length {efData.Length} >>\nstream\n{efData}endstream\nendobj\n");
                    break;
                }
            case Carrier.JavaScript:
                {
                    int names = Reserve(); int act = Reserve();
                    catalogExtras.Append($" /Names << /JavaScript {names} 0 R >>");
                    extraObjects.Add($"{names} 0 obj\n<< /Names [(canaryScript) {act} 0 R] >>\nendobj\n");
                    extraObjects.Add($"{act} 0 obj\n<< /S /JavaScript /JS (var note = \"{Canary}\";) >>\nendobj\n");
                    break;
                }
        }

        var infoValue = carrier == Carrier.InfoTitle ? Canary : "Untitled";

        // Assemble with a real xref so PdfDocument opens it cleanly.
        var sb = new StringBuilder();
        var offsets = new List<long>();
        void Obj(string body)
        {
            offsets.Add(Encoding.Latin1.GetByteCount(sb.ToString()));
            sb.Append(body);
        }

        sb.Append("%PDF-1.7\n");
        Obj($"1 0 obj\n<< /Type /Catalog /Pages 2 0 R{catalogExtras} >>\nendobj\n");
        Obj("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        var resources = pageExtras.ToString().Contains("/Resources")
            ? ""
            : " /Resources << /Font << /F1 5 0 R >> >>";
        Obj($"3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R{resources}{pageExtras} >>\nendobj\n");
        offsets.Add(Encoding.Latin1.GetByteCount(sb.ToString()));
        sb.Append($"4 0 obj\n<< /Length {content.Length} >>\nstream\n");
        sb.Append(Encoding.Latin1.GetString(content));
        sb.Append("\nendstream\nendobj\n");
        Obj("5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        foreach (var o in extraObjects) Obj(o);
        int infoNum = nextObj;
        Obj($"{infoNum} 0 obj\n<< /Title ({infoValue}) /Author (excise) >>\nendobj\n");

        // No cross-reference table needed — PdfDocument reconstructs from object
        // scanning, and every fixture here is small. The trailer names the Info.
        sb.Append($"trailer\n<< /Root 1 0 R /Info {infoNum} 0 R /Size {infoNum + 1} >>\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    private static string XmpObject(int num)
    {
        var xmp =
            "<?xpacket begin='' id='W5M0MpCehiHzreSzNTczkc9d'?>" +
            "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF " +
            "xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'>" +
            "<rdf:Description xmlns:dc='http://purl.org/dc/elements/1.1/'>" +
            $"<dc:title>{Canary}</dc:title></rdf:Description></rdf:RDF>" +
            "</x:xmpmeta><?xpacket end='w'?>";
        return $"{num} 0 obj\n<< /Type /Metadata /Subtype /XML /Length {xmp.Length} >>\nstream\n{xmp}\nendstream\nendobj\n";
    }
}
