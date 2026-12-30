using System.Globalization;
using System.Text.RegularExpressions;
using Excise.Attachments;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects;
using Excise.Objects.IO;
using Excise.Objects.Parsing;
using Excise.Redaction;
using Excise.Signatures;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Excise.Rendering;
using Excise.Rendering.Verification;

namespace Excise.Fuzz;

// Targets that take a whole document and do what a person does with it.
internal static partial class FuzzTargets
{
    // The passwords of the encrypted fixtures under test-pdfs/ that are not empty and not odd.
    private static readonly string[] Passwords = ["", "user", "test", "password", "Hello"];

    private static void RenderPages(PdfDocument doc)
    {
        var options = new RenderOptions { Dpi = 36, MaxPixelCount = 4 * 1024 * 1024 };
        for (int p = 1; p <= Math.Min(doc.PageCount, MaxPages); p++)
        {
            try
            {
                using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(p), options);
            }
            catch (Exception ex) when (ex is InvalidPageGeometryException or RenderResourceLimitException)
            {
                // The renderer's typed refusals.
            }
        }
    }

    private static void Render(byte[] data)
    {
        using var doc = PdfDocument.Open(data);
        RenderPages(doc);
    }

    private static void Encrypted(byte[] data)
    {
        foreach (var password in Passwords)
        {
            PdfDocument doc;
            try
            {
                doc = PdfDocument.Open(data, new PdfOpenOptions { UserPassword = password });
            }
            catch (PdfEncryptionNotSupportedException)
            {
                continue;
            }
            using (doc)
            {
                foreach (var number in doc.SnapshotInUseObjectNumbers().Take(MaxObjects))
                    _ = doc.GetObject(number);
                _ = doc.SaveToBytes(doc.GetReEncryptionOptions(password));
            }
            return;
        }
    }

    private static void Interactive(byte[] data)
    {
        using var doc = PdfDocument.Open(data);
        _ = PdfOutlineParser.Parse(doc);
        _ = doc.GetNamedDestinations();
        _ = doc.OpenAction;
        _ = doc.GetOptionalContentGroupConfig();
        _ = doc.GetStructureTree();
        _ = doc.GetEmbeddedFiles();
        for (int p = 1; p <= Math.Min(doc.PageCount, MaxPages); p++)
        {
            var page = doc.GetPage(p);
            _ = doc.GetPageLabel(p);
            _ = page.GetAnnotations();
            _ = page.GetLinks();
            _ = page.GetFormFields();
        }
        if (data.AsSpan().IndexOf("/ByteRange"u8) >= 0) VerifySignatures(data);
        FillFields(doc);
        _ = doc.SaveToBytes();
    }

    private static void VerifySignatures(byte[] data)
    {
        var path = Path.Combine(PrivateTemp.Root, "signed.pdf");
        File.WriteAllBytes(path, data);
        _ = new SignatureVerificationService(trustEvaluator: new SignatureTrustEvaluator([])).VerifySignatures(path);
    }

    private static void FillFields(PdfDocument doc)
    {
        foreach (var field in (doc.GetAcroForm()?.Fields ?? []).Take(20))
        {
            _ = field.DisplayText;
            _ = field.Widgets;
            _ = field.DefaultAppearanceFontSize;
            try
            {
                field.Fill(field.Options is [var first, ..] ? first : "12");
            }
            catch (Exception ex) when (ex.GetType() == typeof(ArgumentException) || ex.GetType() == typeof(InvalidOperationException))
            {
                // Fill documents exactly these two refusals; a subclass of either is a missing guard.
            }
        }
    }

    /// <summary>
    /// The one property of #2120: excise located the word, removed it and called the result clean,
    /// so no independent extractor may still read it. Blind to a word excise's own extraction never
    /// saw: a file excise reads differently from mutool is a text-reading gap, which the extraction-parity
    /// tests cover, so it is not reported here.
    /// </summary>
    private static void Redact(byte[] data)
    {
        using var doc = PdfDocument.Open(data);
        int pages = doc.PageCount;
        if (pages is < 1 or > 20) return;
        string? term = null;
        for (int p = 1; p <= Math.Min(pages, MaxPages) && term == null; p++)
        {
            term = doc.GetPage(p).Text
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(w => w.Length is >= 5 and <= 20 && w.All(char.IsAsciiLetter));
        }
        if (term == null) return;

        RedactionReport report;
        try
        {
            report = doc.RedactText(term, RedactionOptions.Default);
        }
        catch (Exception ex) when (ex is PdfPortfolioRedactionException or AttachmentRedactionRefusedException or UnresolvedRedactAnnotationsException)
        {
            return;
        }
        var saved = doc.SaveToBytes(); // an ungraceful save is a finding whatever the report says
        if (!report.IsCleanSuccess || report.VerifiedRemovals == 0) return;

        var path = Path.Combine(PrivateTemp.Root, "redacted.pdf");
        File.WriteAllBytes(path, saved);
        string? reader = Reads(MutoolTextExtractor.ExtractAllPages(path, pages, 20_000), term) ? "mutool"
            : Reads(PdftotextTextExtractor.ExtractAllPages(path, pages, 20_000), term) ? "pdftotext"
            : LeakInContent(saved, term);
        if (reader == null) return;
        if (Environment.GetEnvironmentVariable("EXCISE_FUZZ_KEEP") is { } keep)
        {
            File.WriteAllBytes(keep, saved);
            Console.Error.WriteLine($"'{term}' is still read by {reader}");
        }

        File.WriteAllBytes(path, data);
        using var original = PdfDocument.Open(data);
        if (!ReadsLikeMutool(original, path)) return;
        throw new RedactionLeakException(reader, term);
    }

    /// <summary>True when mutool reads every page and excise's text is at least 90% like it.</summary>
    private static bool ReadsLikeMutool(PdfDocument document, string path)
    {
        const int minReferenceLength = 32; // fewer letters and digits are too noisy to compare
        var reference = MutoolTextExtractor.ExtractAllPages(path, document.PageCount);
        if (reference == null) return false;
        for (int p = 1; p <= reference.Length; p++)
        {
            var expected = reference[p - 1];
            if (TextSimilarity.Normalize(expected).Length < minReferenceLength) continue;
            string text;
            try { text = document.GetPage(p).Text; }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { text = ""; }
            if (Math.Min(TextSimilarity.CoverageRatio(text, expected), TextSimilarity.BigramJaccard(text, expected)) < 0.9)
                return false;
        }
        return true;
    }

    /// <summary>
    /// The saved-file scanner's hits that are document text. Raw-byte hits match PDF syntax too
    /// ("Pages"), and a font program carries its own name and copyright text.
    /// </summary>
    private static string? LeakInContent(byte[] saved, string term)
    {
        IReadOnlyList<string>? bodies = null;
        foreach (var hit in SavedPdfLeakScanner.FindTerm(saved, term))
        {
            if (!hit.Contains("text string", StringComparison.Ordinal) && !hit.Contains("shown text", StringComparison.Ordinal)) continue;
            var number = StreamNumber().Match(hit);
            if (!number.Success) return hit;
            bodies ??= SavedPdfLeakScanner.StreamBodies(saved);
            var body = bodies[int.Parse(number.Groups[1].Value, CultureInfo.InvariantCulture)];
            if (!FontMagic.Any(magic => body.StartsWith(magic, StringComparison.Ordinal))) return hit;
        }
        return null;
    }

    private static readonly string[] FontMagic = ["\0\u0001\0\0", "true", "OTTO", "ttcf", "%!", "\u0001\0"];

    [GeneratedRegex(@"stream #(\d+)")]
    private static partial Regex StreamNumber();

    private static bool Reads(string[]? pages, string term) =>
        pages?.Any(text => text.Contains(term, StringComparison.OrdinalIgnoreCase)) == true;
}

/// <summary>A clean redaction something else can still read; one finding per reader and term.</summary>
internal sealed class RedactionLeakException(string reader, string term)
    : Exception($"'{term}' was reported cleanly redacted and is still read by {reader}");
