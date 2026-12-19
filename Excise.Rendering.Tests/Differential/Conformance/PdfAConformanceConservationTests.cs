using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Operations;
using Excise.Core.Encryption;
using Excise.Core.Text.Segmentation;
using Excise.Rendering.Differential;
using Xunit;
using Excise.TestSupport;

namespace Excise.Rendering.Tests.Differential.Conformance;

/// <summary>
/// A document that arrives claiming PDF/A conformance must not lose it by
/// passing through excise.
///
/// <para><b>The first gate here judged by something other than excise or a
/// renderer.</b> Every other differential in this repo asks "does excise draw
/// what other engines draw" or "did excise remove what it said it removed".
/// This asks a question with an external, published answer: veraPDF is the PDF
/// Association's reference validator, and it either accepts the output or it
/// does not.</para>
///
/// <para><b>On PDF 2.0.</b> There is no validator for ISO 32000-2, because it
/// is a format specification rather than a conformance profile — "PDF 2.0
/// conformant" is not a checkable claim. PDF/A-4 IS built on PDF 2.0, so a
/// file that veraPDF accepts as PDF/A-4 is the nearest externally-checkable
/// statement available. Narrower than "excise is PDF 2.0 conformant", and worth
/// more, because somebody other than excise is saying it.</para>
///
/// <para><b>Conservation, not validation.</b> The assertion is that the verdict
/// does not get WORSE — same flavour, still passing. excise is not asked to
/// make a non-conforming file conform, and a file that arrives failing may
/// leave failing. That is the "judge the delta, not the state" rule (#944/#945)
/// with an external oracle on both sides.</para>
///
/// <para>This found #1056 on its first use: <c>excise merge</c> strips XMP
/// <c>pdfaid</c>, so a valid PDF/A-4 document came out conforming to nothing.
/// The file still opened, rendered identically, and passed
/// <c>qpdf --check</c> — no existing gate saw it.</para>
/// </summary>
[Trait("Kind", "Oracle")]
public class PdfAConformanceConservationTests
{
    private const string CorpusRoot =
        "test-pdfs/verapdf-corpus/veraPDF-corpus-master";

    /// <summary>
    /// A bounded set of PDF/A files the validator already accepts. Bounded on
    /// purpose: veraPDF is a JVM tool at roughly a second per call and this runs
    /// it twice per fixture. The point is a regression tripwire on the writer,
    /// not a survey.
    /// </summary>
    public static TheoryData<string> Fixtures()
    {
        var d = new TheoryData<string>();
        foreach (var rel in new[]
                 {
                     "PDF_A-4/6.9 Embedded files/veraPDF test suite 6-9-t03-pass-a.pdf",
                     "PDF_A-4/6.10 Optional content/veraPDF test suite 6-10-t01-pass-a.pdf",
                     "PDF_A-4/6.10 Optional content/veraPDF test suite 6-10-t02-pass-a.pdf",
                     "PDF_A-2b/6.9 Optional content/veraPDF test suite 6-9-t03-pass-a.pdf",
                 })
            d.Add(rel);
        return d;
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void SavingAConformingDocument_DoesNotLoseItsConformance(string relative)
    {
        OracleTools.Require(VeraPdfReferenceValidator.IsAvailable, "verapdf not installed");

        var path = Resolve(Path.Combine(CorpusRoot, relative));
        Assert.SkipWhen(path == null, "veraPDF corpus not present");

        var before = VeraPdfReferenceValidator.Validate(path!);
        Assert.SkipWhen(before is null or { Ran: false }, "verapdf could not judge the input");

        // Only conservation is asserted, so a fixture the validator already
        // rejects proves nothing and is skipped rather than silently counted.
        Assert.SkipWhen(!before!.Passed, $"input does not conform ({before.Flavour}); nothing to conserve");

        var output = Path.Combine(Path.GetTempPath(), $"excise-pdfa-{Guid.NewGuid():N}.pdf");
        try
        {
            using (var doc = PdfDocument.Open(File.ReadAllBytes(path!)))
                doc.Save(output);

            var after = VeraPdfReferenceValidator.Validate(output);
            after.Should().NotBeNull();
            after!.Ran.Should().BeTrue($"verapdf must be able to judge what excise wrote: {after.Failure}");

            after.Flavour.Should().Be(before.Flavour,
                "the DETECTED flavour comes from the file's own XMP pdfaid — a change here means " +
                "excise altered or dropped the document's conformance claim. A fall back to '1b' " +
                "is the signature of the identification being lost entirely (#1056).");

            after.Passed.Should().BeTrue(
                $"a document that arrived as valid PDF/A-{before.Flavour} must not be downgraded by " +
                "being opened and saved — the claim is an archival guarantee somebody relied on");
        }
        finally
        {
            try { File.Delete(output); } catch { /* best effort */ }
        }
    }

    // ── #1057: the same conservation contract, per assembly operation. merge and
    //    split found #1056; encrypt asserts the OPPOSITE (PDF/A forbids
    //    encryption, so conformance MUST be withdrawn, not silently faked); redact
    //    was already measured clean and is gated here for free. ──────────────────

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Merge_SingleInput_DoesNotLoseConformance(string relative) =>
        RunConservationRow(relative, (src, outPath) =>
        {
            using var doc = PdfDocument.Open(File.ReadAllBytes(src));
            using var merged = PdfDocumentMerger.Merge(
                new[] { (doc, (IReadOnlyList<int>)Enumerable.Range(0, doc.PageCount).ToList()) });
            merged.Save(outPath);
        });

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Split_SinglePages_DoesNotLoseConformance(string relative) =>
        RunConservationRow(relative, (src, outPath) =>
        {
            using var doc = PdfDocument.Open(File.ReadAllBytes(src));
            var fragments = PdfDocumentSplitter.SplitToSinglePages(doc);
            try { fragments[0].Save(outPath); }
            finally { foreach (var f in fragments) f.Dispose(); }
        });

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Encrypt_WithdrawsConformance(string relative) =>
        RunConservationRow(relative, (src, outPath) =>
        {
            using var doc = PdfDocument.Open(File.ReadAllBytes(src));
            doc.Save(outPath, new PdfEncryptionOptions
            {
                UserPassword = "pw",
                Algorithm = PdfEncryptionAlgorithm.Aes256,
            });
        }, expectConformanceLost: true);

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Redact_DoesNotLoseConformance(string relative) =>
        RunConservationRow(relative, (src, outPath) =>
        {
            using var doc = PdfDocument.Open(File.ReadAllBytes(src));
            var term = FirstWord(doc);
            if (term != null) doc.RedactText(term, RedactionOptions.Default);   // a no-op (no term) must conserve too
            doc.Save(outPath);
        });

    private static string? FirstWord(PdfDocument doc)
    {
        if (doc.PageCount < 1) return null;
        var text = string.Concat(doc.GetPage(1).Letters.Select(l => l.Value));
        var m = System.Text.RegularExpressions.Regex.Match(text, "[A-Za-z]{4,}");
        return m.Success ? m.Value : null;
    }

    /// <summary>Apply <paramref name="operation"/> to a conforming fixture and
    /// assert veraPDF's verdict on the output: same flavour and still passing
    /// (conservation), unless <paramref name="expectConformanceLost"/> — then it
    /// must NOT pass (the encrypt case). Skips loudly where veraPDF/corpus/term
    /// is absent.</summary>
    private void RunConservationRow(string relative, Action<string, string> operation,
        bool expectConformanceLost = false)
    {
        OracleTools.Require(VeraPdfReferenceValidator.IsAvailable, "verapdf not installed");
        var path = Resolve(Path.Combine(CorpusRoot, relative));
        Assert.SkipWhen(path == null, "veraPDF corpus not present");

        var before = VeraPdfReferenceValidator.Validate(path!);
        Assert.SkipWhen(before is null or { Ran: false }, "verapdf could not judge the input");
        Assert.SkipWhen(!before!.Passed, $"input does not conform ({before.Flavour}); nothing to conserve");

        var output = Path.Combine(Path.GetTempPath(), $"excise-pdfa-op-{Guid.NewGuid():N}.pdf");
        try
        {
            operation(path!, output);
            var after = VeraPdfReferenceValidator.Validate(output);
            after.Should().NotBeNull();

            if (expectConformanceLost)
            {
                // Encryption is forbidden in PDF/A: veraPDF either cannot validate
                // the encrypted file at all (no verdict) or reports non-conformant.
                // Both mean the claim was withdrawn; the failure to prevent is a
                // still-PASSING verdict on an encrypted file.
                (after!.Ran && after.Passed).Should().BeFalse(
                    "PDF/A forbids encryption — an encrypted output must not still validate as PDF/A");
            }
            else
            {
                after!.Ran.Should().BeTrue($"verapdf must be able to judge what excise wrote: {after.Failure}");
                after.Flavour.Should().Be(before.Flavour,
                    "the pdfaid flavour must survive — a fall back to '1b' is #1056's " +
                    "identification-lost signature");
                after.Passed.Should().BeTrue(
                    $"a valid PDF/A-{before.Flavour} must not be downgraded by this operation");
            }
        }
        finally { try { File.Delete(output); } catch { /* best effort */ } }
    }

    /// <summary>
    /// Repository fixture lookup. Delegates to the ONE shared locator
    /// (<see cref="TestRepoLayout"/>), which reaches the MAIN checkout from a git
    /// worktree by reading the worktree's <c>.git</c> file. This used to count
    /// directories upward from AppContext.BaseDirectory, bounded at 8 — from a worktree the corpora are 7
    /// levels up, so the rows this class needs were never collected (#1527/#1525).
    /// </summary>
    private static string? Resolve(string rel) =>
        TestRepoLayout.FindFile(rel);
}
