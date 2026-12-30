using System.IO.Compression;
using System.Text;
using AwesomeAssertions;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Objects.Filters;
using Excise.Objects.Primitives;
using Excise.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Filters;

/// <summary>
/// #2186: a /Predictor whose geometry does not fit its data. ISO 32000-2
/// §7.4.4.4 does not say what a short last row means; the reference decoders
/// do. MuPDF (<c>filter-predict.c</c>: <c>next_predict</c> unfilters the
/// <c>n</c> bytes its last read returned) and Poppler both decode the bytes
/// that are there, so <c>/Columns 100000</c> over a 2 KB content stream reads
/// as text to them. Excise used to return an empty array (PNG) or zero the
/// tail (TIFF), and a page whose text every other reader sees became an empty
/// page to extraction and redaction, which then reported success.
/// <para>MuPDF also normalises <c>/Columns</c> and <c>/Colors</c> below 1 to 1
/// and <c>/BitsPerComponent</c> below 1 to 8, and refuses a
/// <c>/BitsPerComponent</c> outside 1, 2, 4, 8, 16; TIFF predictor 2 is
/// undone at every one of those depths.</para>
/// <para>Every expected value here is the PLAINTEXT the fixture was encoded
/// from by the encoder in this file, never the decoder's own output.</para>
/// </summary>
public class PredictorShortRowTests
{
    private static readonly byte[] Plain =
        Encoding.ASCII.GetBytes("BT /F1 24 Tf 72 700 Td (SECRETWORD hello) Tj ET\n" +
                                "BT /F1 12 Tf 72 650 Td (and a second line, longer) Tj ET\n");

    // ── decoder, against plaintext ──────────────────────────────────────────

    public static IEnumerable<object[]> PngCases()
    {
        foreach (var filter in new[] { 0, 1, 2, 3, 4 })
            foreach (var (colors, columns) in new[] { (1, 10), (3, 7), (1, 100_000) })
                yield return new object[] { filter, colors, columns };
    }

    [Theory]
    [MemberData(nameof(PngCases))]
    public void Png_AShortLastRow_IsUnfiltered_NotDropped(int filter, int colors, int columns)
    {
        var parms = Parms(12, colors, 8, columns);
        var encoded = EncodePng(Plain, colors * columns, colors, _ => filter);

        PdfPredictor.ApplyIfNeeded(encoded, parms).Should().Equal(Plain,
            "MuPDF and Poppler decode the bytes of a short last row; dropping it made a /Columns " +
            "wider than the data decode to nothing");
        ReadAll(PdfPredictor.TryOpenDecodeStream(new MemoryStream(encoded), parms)!).Should().Equal(Plain,
            "the row-by-row path must decode the same short row");
    }

    public static IEnumerable<object[]> TiffCases()
    {
        foreach (var bpc in new[] { 1, 2, 4, 8, 16 })
            foreach (var (colors, columns) in new[] { (1, 10), (3, 7), (1, 100_000) })
                yield return new object[] { bpc, colors, columns };
    }

    [Theory]
    [MemberData(nameof(TiffCases))]
    public void Tiff_EveryDepth_AndAShortLastRow_IsUnfiltered(int bpc, int colors, int columns)
    {
        // Plain is odd-length, so at 16 bpc the last row ends in a high byte without its low byte.
        var parms = Parms(2, colors, bpc, columns);
        var rowBytes = (colors * columns * bpc + 7) / 8;
        var encoded = EncodeTiff(Plain, rowBytes, colors, bpc, samplesPerRow: colors * columns);

        PdfPredictor.ApplyIfNeeded(encoded, parms).Should().Equal(Plain,
            $"TIFF predictor 2 at {bpc} bpc is undone by MuPDF and Poppler, short last row included");
        ReadAll(PdfPredictor.TryOpenDecodeStream(new MemoryStream(encoded), parms)!).Should().Equal(Plain);
    }

    [Fact]
    public void Png_ColumnsOmitted_DefaultsToOne()
    {
        // Rule 7: the spec default, pinned by a fixture that omits the key.
        var parms = new PdfDictionary();
        parms.SetInt("Predictor", 12);
        var encoded = EncodePng(Plain, 1, 1, _ => 0);

        PdfPredictor.ApplyIfNeeded(encoded, parms).Should().Equal(Plain);
        ReadAll(PdfPredictor.TryOpenDecodeStream(new MemoryStream(encoded), parms)!).Should().Equal(Plain);
    }

    [Fact]
    public void Tiff_ColumnsOmitted_DefaultsToOne()
    {
        var parms = new PdfDictionary();
        parms.SetInt("Predictor", 2);
        // One column, one colour: every sample is its own row, so nothing is differenced.
        PdfPredictor.ApplyIfNeeded(Plain, parms).Should().Equal(Plain);
    }

    [Theory]
    [InlineData("Columns", 0)]
    [InlineData("Columns", -5)]
    [InlineData("Colors", 0)]
    [InlineData("BitsPerComponent", 0)]
    public void NonPositiveGeometry_IsNormalisedAsMuPdfDoes_NotReadAsEmpty(string key, int value)
    {
        // MuPDF: /Columns and /Colors below 1 become 1, /BitsPerComponent below 1 becomes 8.
        var parms = Parms(12, 1, 8, 1);
        parms.SetInt(key, value);
        var encoded = EncodePng(Plain, 1, 1, i => i % 5);

        PdfPredictor.ApplyIfNeeded(encoded, parms).Should().Equal(Plain);
        ReadAll(PdfPredictor.TryOpenDecodeStream(new MemoryStream(encoded), parms)!).Should().Equal(Plain);
    }

    [Theory]
    [InlineData(12, 3)]
    [InlineData(2, 32)]
    public void ABitDepthNoReferenceDecodes_IsRefused_NotPassedThrough(int predictor, int bpc)
    {
        var parms = Parms(predictor, 1, bpc, 10);

        var act = () => PdfPredictor.ApplyIfNeeded(Plain, parms);
        act.Should().Throw<PdfFilterDecodeException>(
                "MuPDF refuses this depth; bytes it cannot unfilter must be reported, not read as content")
            .Which.Message.Should().Contain("BitsPerComponent");
    }

    // ── documents: extraction, redaction, save ──────────────────────────────

    private const string Term = "SECRETWORD";

    /// <summary>
    /// The #2186 reproduction without any oracle installed: the page's only
    /// content stream is Flate with <c>/Predictor 12 /Columns 100000</c>.
    /// Extraction must read it, redaction must find and remove every
    /// occurrence, and the saved bytes, inflated by the BCL with no predictor
    /// applied (filter type 0 leaves the text readable), must not hold the term.
    /// </summary>
    [Fact]
    public void WideColumnsContentStream_IsRead_AndRedacted_WithNoOracleInstalled()
    {
        var pdf = Document(PredictedStream(Repeat("SECRETWORD hello", 3), columns: 100_000));
        SavedPdfLeakScanner.FindTerm(pdf, Term).Should().NotBeEmpty("guard: the fixture carries the term");

        byte[] saved;
        using (var doc = PdfDocument.Open(pdf))
        {
            new TextExtractor(doc.GetPage(1)).ExtractText().Should().Contain(Term,
                "mutool and pdftotext read this page; excise must read the same text");

            var report = doc.RedactText(Term, RedactionOptions.Default);
            report.MatchesLocated.Should().Be(3, "every occurrence other readers see must be located");
            report.Survived.Should().Be(0);
            saved = doc.SaveToBytes();
        }

        SavedPdfLeakScanner.FindTerm(saved, Term).Should().BeEmpty(
            "the term must be gone from the saved file, not merely from excise's own reading of it");
        SavedPdfLeakScanner.AllCarriersText(saved).Should().Contain("hello",
            "only the marked term is removed");
    }

    /// <summary>The same document, checked by MuPDF.</summary>
    [Fact]
    public void WideColumnsContentStream_RedactedOutput_MutoolReadsNoTerm()
    {
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool is not on PATH");
        var pdf = Document(PredictedStream(Repeat("SECRETWORD hello", 3), columns: 100_000));
        MutoolTextOracle.ExtractAllPages(pdf).Should().Contain(Term, "guard: MuPDF reads the fixture");

        using var doc = PdfDocument.Open(pdf);
        doc.RedactText(Term, RedactionOptions.Default);
        var saved = doc.SaveToBytes();

        var text = MutoolTextOracle.ExtractAllPages(saved);
        text.Should().NotContain(Term);
        text.Should().Contain("hello");
    }

    /// <summary>
    /// #2186's mixed page: <c>/Contents [predicted, plain]</c>, the term in
    /// both. Redaction used to rewrite the stream it read as empty to
    /// <c>/Length 0</c>, deleting text nobody marked.
    /// </summary>
    [Fact]
    public void MixedPage_RedactingTheTerm_KeepsUnmarkedTextOfTheWideColumnsStream()
    {
        var pdf = Document(
            PredictedStream(Repeat("SECRETWORD hidden KEEPME", 1), columns: 100_000),
            PlainStream("BT /F1 12 Tf 72 600 Td (SECRETWORD visible) Tj ET\n"));

        byte[] saved;
        using (var doc = PdfDocument.Open(pdf))
        {
            var report = doc.RedactText(Term, RedactionOptions.Default);
            report.MatchesLocated.Should().Be(2);
            saved = doc.SaveToBytes();
        }

        SavedPdfLeakScanner.FindTerm(saved, Term).Should().BeEmpty();
        var all = SavedPdfLeakScanner.AllCarriersText(saved);
        all.Should().Contain("KEEPME", "text in the predicted stream that was not marked must survive the save");
        all.Should().Contain("visible");
    }

    /// <summary>
    /// A content stream no reference can decode (a /BitsPerComponent MuPDF
    /// refuses) beside a readable one. Redaction must refuse the page, naming
    /// why, rather than redact the readable half and report success; and a save
    /// made after the refusal must still hold the unread stream: what excise
    /// could not read it cannot have judged, so it must not rewrite it.
    /// </summary>
    [Fact]
    public void MixedPage_WithAnUndecodableStream_RefusesRedaction_AndKeepsItsBytes()
    {
        var pdf = Document(
            PredictedStream(Repeat("SECRETWORD hidden KEEPME", 1), columns: 100_000, bpc: 3),
            PlainStream("BT /F1 12 Tf 72 600 Td (SECRETWORD visible) Tj ET\n"));

        byte[] saved;
        using (var doc = PdfDocument.Open(pdf))
        {
            var redact = () => doc.RedactText(Term, RedactionOptions.Default);
            redact.Should().Throw<InvalidOperationException>(
                    "a page with a content stream excise could not read must not report a redaction")
                .Which.Message.Should().Contain("BitsPerComponent 3");
            saved = doc.SaveToBytes();
        }

        SavedPdfLeakScanner.AllCarriersText(saved).Should().Contain("KEEPME",
            "the stream excise could not read must be kept, not rewritten from an empty reading");
    }

    // ── fixtures ────────────────────────────────────────────────────────────

    private static string Repeat(string shown, int times)
        => string.Concat(Enumerable.Range(0, times)
            .Select(i => $"BT /F1 12 Tf 72 {700 - 20 * i} Td ({shown}) Tj ET\n"));

    /// <summary>One PNG row, filter type 0, so the text is readable once inflated.</summary>
    private static PdfStream PredictedStream(string content, int columns, int bpc = 8)
    {
        var dict = new PdfDictionary();
        dict.SetName("Filter", "FlateDecode");
        var parms = new PdfDictionary();
        parms.SetInt("Predictor", 12);
        parms.SetInt("Columns", columns);
        if (bpc != 8) parms.SetInt("BitsPerComponent", bpc);
        dict["DecodeParms"] = parms;
        return new PdfStream(dict, Flate(new byte[] { 0 }.Concat(Encoding.ASCII.GetBytes(content)).ToArray()));
    }

    private static PdfStream PlainStream(string content)
        => new(new PdfDictionary(), Encoding.ASCII.GetBytes(content));

    private static byte[] Document(params PdfStream[] contents)
    {
        using var doc = PdfDocument.CreateNew();
        var refs = new PdfArray();
        foreach (var s in contents)
            refs.Add(doc.AddIndirectObject(s));
        var page = doc.Pages.AddBlank(612, 792);
        var font = new PdfDictionary();
        font.SetName("Type", "Font");
        font.SetName("Subtype", "Type1");
        font.SetName("BaseFont", "Helvetica");
        page.Dictionary["Resources"] = new PdfDictionary { ["Font"] = new PdfDictionary { ["F1"] = font } };
        page.Dictionary["Contents"] = refs;
        return doc.SaveToBytes();
    }

    private static byte[] Flate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(data);
        return output.ToArray();
    }

    private static PdfDictionary Parms(int predictor, int colors, int bpc, int columns)
    {
        var parms = new PdfDictionary();
        parms.SetInt("Predictor", predictor);
        parms.SetInt("Colors", colors);
        parms.SetInt("BitsPerComponent", bpc);
        parms.SetInt("Columns", columns);
        return parms;
    }

    private static byte[] ReadAll(Stream stream)
    {
        using var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>PNG filters (RFC 2083 §6) applied row by row; the last row may be short.</summary>
    private static byte[] EncodePng(byte[] plain, int rowBytes, int bpp, Func<int, int> filterForRow)
    {
        var output = new List<byte>();
        var prev = new byte[rowBytes];
        for (int start = 0, row = 0; start < plain.Length; start += rowBytes, row++)
        {
            var cur = plain.AsSpan(start, Math.Min(rowBytes, plain.Length - start)).ToArray();
            var filter = filterForRow(row);
            output.Add((byte)filter);
            for (var i = 0; i < cur.Length; i++)
            {
                int left = i >= bpp ? cur[i - bpp] : 0, up = prev[i], upLeft = i >= bpp ? prev[i - bpp] : 0;
                var predicted = filter switch
                {
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => Paeth(left, up, upLeft),
                    _ => 0,
                };
                output.Add((byte)(cur[i] - predicted));
            }

            Array.Clear(prev);
            cur.CopyTo(prev, 0);
        }

        return output.ToArray();
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    /// <summary>
    /// TIFF predictor 2: each sample minus the same component of the pixel to its
    /// left, modulo 2^bpc. Padding bits after a row's last sample are not samples.
    /// A 16-bit sample cut after its high byte is encoded as that byte minus the
    /// high byte to its left (its missing low byte read as 0, so no carry).
    /// </summary>
    private static byte[] EncodeTiff(byte[] plain, int rowBytes, int colors, int bpc, int samplesPerRow)
    {
        var output = (byte[])plain.Clone();
        var mask = (1 << bpc) - 1;
        for (var start = 0; start < plain.Length; start += rowBytes)
        {
            var length = Math.Min(rowBytes, plain.Length - start);
            var samples = Math.Min(samplesPerRow, length * 8 / bpc);
            for (var s = samples - 1; s >= colors; s--)
            {
                var value = (Get(plain, start, s, bpc) - Get(plain, start, s - colors, bpc)) & mask;
                Put(output, start, s, bpc, value);
            }

            if (bpc == 16 && length % 2 == 1 && samples >= colors)
                output[start + length - 1] = (byte)(plain[start + length - 1] - plain[start + 2 * (samples - colors)]);
        }

        return output;
    }

    private static int Get(byte[] row, int start, int sample, int bpc) => bpc switch
    {
        16 => (row[start + 2 * sample] << 8) | row[start + 2 * sample + 1],
        8 => row[start + sample],
        _ => (row[start + sample * bpc / 8] >> (8 - bpc - sample * bpc % 8)) & ((1 << bpc) - 1),
    };

    private static void Put(byte[] row, int start, int sample, int bpc, int value)
    {
        switch (bpc)
        {
            case 16:
                row[start + 2 * sample] = (byte)(value >> 8);
                row[start + 2 * sample + 1] = (byte)value;
                break;
            case 8:
                row[start + sample] = (byte)value;
                break;
            default:
                var shift = 8 - bpc - sample * bpc % 8;
                var index = start + sample * bpc / 8;
                row[index] = (byte)((row[index] & ~(((1 << bpc) - 1) << shift)) | (value << shift));
                break;
        }
    }
}
