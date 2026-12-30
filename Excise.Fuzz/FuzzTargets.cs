using System.Text;
using Excise.Content;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Objects.Parsing;

namespace Excise.Fuzz;

/// <summary>
/// One fuzz target: a plain <c>byte[]</c> function (#2115) and its per-input budgets (#2122).
/// A target returns normally or throws; whether a throw is a finding is decided by
/// <c>AdversarialInputContract.IsGraceful</c>, the same rule the regression tests assert.
/// </summary>
internal sealed record FuzzTarget(
    string Name,
    string Description,
    int TimeoutSeconds,
    int MemoryMegabytes,
    int MaxInputBytes,
    Action<byte[]> Run);

internal static partial class FuzzTargets
{
    // Hostile /Count and object numbers are legal fuzz output; these caps keep a target from
    // being talked into a billion-iteration loop by its own input (same rule as
    // StructureAwareFuzzTests.Exercise). A loop inside the product is still a hang finding.
    private const int MaxPages = 3;
    private const int MaxObjects = 4000;

    // Budgets: most inputs cost well under 100 ms, so ten seconds is a hang detector with a wide
    // margin. xref and text do far more per input (every object, every glyph); a 200 KB seed took
    // 2.8 s uninstrumented and over 10 s instrumented on a busy machine, so they get 30 s. 1 GB of
    // managed heap is far past what a sub-megabyte input should need. libFuzzer's own input limit
    // is 1 MiB (libfuzzer-dotnet).
    public static readonly IReadOnlyList<FuzzTarget> All =
    [
        new("parser", "PdfDocument.Open from bytes, page tree, page content bytes",
            TimeoutSeconds: 10, MemoryMegabytes: 1024, MaxInputBytes: 256 * 1024, OpenDocument),
        new("xref", "XRefParser root/reconstruct, then every object resolved (object streams)",
            TimeoutSeconds: 30, MemoryMegabytes: 1024, MaxInputBytes: 256 * 1024, XrefAndObjectStreams),
        new("content", "ContentStreamWalker through both sinks (ContentStreamParser, TextExtractor) on a fixed page",
            TimeoutSeconds: 10, MemoryMegabytes: 1024, MaxInputBytes: 64 * 1024, ContentStream),
        new("text", "Text extraction (letters, text, words) of the first pages of a document",
            TimeoutSeconds: 30, MemoryMegabytes: 1024, MaxInputBytes: 256 * 1024, ExtractText),
        // Round 2 (#2118): one image XObject drawn through the product's own decode path. The five
        // targets differ only in their seeds, so each decoder keeps a corpus and a run of its own.
        // The decode ceiling is 512 MiB and a decoded image is copied once, hence 2 GB.
        new("filters", "Flate, LZW, ASCII, RunLength and Brotli images, predictors, colour conversion",
            TimeoutSeconds: 20, MemoryMegabytes: 2048, MaxInputBytes: 64 * 1024, DrawImage),
        new("ccitt", "CCITTFaxDecode images", 20, 2048, 64 * 1024, DrawImage),
        new("jbig2", "JBIG2Decode images", 20, 2048, 64 * 1024, DrawImage),
        new("dct", "DCTDecode images", 20, 2048, 64 * 1024, DrawImage),
        new("jpx", "JPXDecode images", 20, 2048, 64 * 1024, DrawImage),
        // Files that are not PDFs. The strips of a TIFF go through the same decoders.
        new("tiff", "TIFF files: page list, layout, strips and tiles, samples",
            TimeoutSeconds: 20, MemoryMegabytes: 2048, MaxInputBytes: 64 * 1024, TiffPages),
        new("djvu", "DjVu files: page list, masks, color layers, hidden text, links, bookmarks",
            TimeoutSeconds: 20, MemoryMegabytes: 2048, MaxInputBytes: 64 * 1024, DjVuPages),
        // Zip packages (#3020). The input is the parts one after the other; see FuzzTargets.Packages.cs.
        new("xps", "XPS packages: pages, shapes, brushes, text, fonts, pictures, links",
            TimeoutSeconds: 20, MemoryMegabytes: 2048, MaxInputBytes: 128 * 1024, XpsPackage),
        new("ofd", "OFD packages: pages, resources, shapes, text, fonts, pictures, seals, bookmarks",
            TimeoutSeconds: 20, MemoryMegabytes: 2048, MaxInputBytes: 128 * 1024, OfdPackage),
        // Round 3 (#2119) and page rendering (#2297).
        new("font", "TrueType, CFF, Type1 and CMap programs: extract, draw, redact, save",
            TimeoutSeconds: 20, MemoryMegabytes: 1024, MaxInputBytes: 128 * 1024, FontProgram),
        new("encrypt", "Encrypted documents: open, decrypt every object, save re-encrypted",
            TimeoutSeconds: 20, MemoryMegabytes: 1024, MaxInputBytes: 256 * 1024, Encrypted),
        new("interactive", "Annotations, links, actions, outlines, form filling, signatures, save",
            TimeoutSeconds: 30, MemoryMegabytes: 1024, MaxInputBytes: 256 * 1024, Interactive),
        new("xfa", "XFA packets: template, FormCalc scripts, layout, page output",
            TimeoutSeconds: 30, MemoryMegabytes: 1024, MaxInputBytes: 128 * 1024, XfaForm),
        new("render", "The first pages of a document through SkiaRenderer at a small size",
            TimeoutSeconds: 60, MemoryMegabytes: 2048, MaxInputBytes: 256 * 1024, Render),
        // #2120: a redaction reported clean that mutool or pdftotext can still read is a finding.
        new("redact", "Redact a word, save, and look for it with independent extractors",
            TimeoutSeconds: 60, MemoryMegabytes: 1024, MaxInputBytes: 256 * 1024, Redact),
    ];

    public static FuzzTarget? Find(string name) =>
        All.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));

    private static void OpenDocument(byte[] data)
    {
        using var doc = PdfDocument.Open(data);
        int pages = doc.PageCount;
        for (int p = 1; p <= Math.Min(pages, MaxPages); p++)
            _ = doc.GetPage(p).GetContentStreamBytes();
    }

    private static void XrefAndObjectStreams(byte[] data)
    {
        // The xref layer on its own first: a document that fails to open still exercised it.
        using (var stream = new MemoryStream(data, writable: false))
        using (var parser = new XRefParser(stream))
        {
            try
            {
                _ = parser.ParseRootXRef();
            }
            catch (Exception ex) when (Core.Tests.Parsing.AdversarialInputContract.IsGraceful(ex))
            {
                // Graceful refusal of the root table; the reconstruction below still runs.
            }

            _ = parser.TryReconstructXRef(out _, out _, out _);
        }

        using var doc = PdfDocument.Open(data);
        foreach (var number in doc.SnapshotInUseObjectNumbers().Take(MaxObjects))
            _ = doc.GetObject(number);
    }

    private static readonly Lazy<PdfDocument> ContentHost = new(() => PdfDocument.Open(BuildContentHost()));

    private static void ContentStream(byte[] data)
    {
        // One page with real fonts so the walker decodes glyphs instead of skipping them.
        // The host document is read-only here: both sinks only read the page.
        var page = ContentHost.Value.GetPage(1);
        _ = new ContentStreamParser(data, page).Parse();
        _ = new TextExtractor(page).ExtractLettersFrom(data, page.Resources);
    }

    private static void ExtractText(byte[] data)
    {
        using var doc = PdfDocument.Open(data);
        int pages = doc.PageCount;
        for (int p = 1; p <= Math.Min(pages, MaxPages); p++)
        {
            var extractor = new TextExtractor(doc.GetPage(p));
            _ = extractor.ExtractLetters();
            _ = extractor.ExtractText();
            _ = extractor.ExtractWords();
        }
    }

    /// <summary>A one-page document carrying a simple Type1 font and a standard-14 TrueType name.</summary>
    internal static byte[] BuildContentHost()
    {
        var content = "BT /F1 12 Tf 72 720 Td (host) Tj ET";
        var bodies = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R " +
                "/Resources << /Font << /F1 5 0 R /F2 6 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /Font /Subtype /TrueType /BaseFont /CourierNew /Encoding /MacRomanEncoding >>",
        };
        return BuildPdf(bodies.Select(Encoding.ASCII.GetBytes).ToArray());
    }

    /// <summary>A PDF whose objects 1, 2, ... have the given bodies; object 1 is the catalog.</summary>
    private static byte[] BuildPdf(params byte[][] bodies)
    {
        using var pdf = new MemoryStream();
        void Write(FormattableString text) => pdf.Write(Encoding.Latin1.GetBytes(FormattableString.Invariant(text)));
        Write($"%PDF-1.7\n");
        var offsets = new long[bodies.Length];
        for (int i = 0; i < bodies.Length; i++)
        {
            offsets[i] = pdf.Position;
            Write($"{i + 1} 0 obj\n");
            pdf.Write(bodies[i]);
            Write($"\nendobj\n");
        }
        long xref = pdf.Position;
        Write($"xref\n0 {bodies.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) Write($"{offset:D10} 00000 n \n");
        Write($"trailer\n<< /Size {bodies.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    private static byte[] StreamBody(string entries, byte[] data) =>
        [.. Encoding.Latin1.GetBytes(FormattableString.Invariant($"<< {entries} /Length {data.Length} >>\nstream\n")), .. data, .. "\nendstream"u8];
}
