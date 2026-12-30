using System.IO.Compression;
using System.Text;
using AwesomeAssertions;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Objects.Filters;
using Excise.Objects.Filters.Ccitt;
using Excise.Objects.Filters.Jbig2;
using Excise.Objects.Filters.Jpx;
using Excise.Objects.Parsing;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.Core.Tests.Filters;

/// <summary>
/// #2104: the #1408 decode ceiling, extended from Flate and LZW to every
/// stream decoder. One small bomb per decoder, each refused with the typed
/// resource guard (<see cref="PdfParseException.IsResourceGuard"/>), never with
/// truncated or empty output. No test allocates the production ceiling: the
/// running-total decoders take an explicit small ceiling, and the
/// geometry-declaring ones are refused from their declaration before they
/// allocate anything.
/// </summary>
public class DecodeCeilingTests
{
    // ── running-total decoders (BasicStreamFilters) ─────────────────────────

    [Fact]
    public void Brotli_Bomb_IsRefused()
    {
        var compressed = Brotli(new byte[64 * 1024]);

        var act = () => BasicStreamFilters.DecodeBrotli(compressed, maxDecodedBytes: 1024);

        ShouldBeGuard(act);
        BasicStreamFilters.DecodeBrotli(compressed, maxDecodedBytes: 64 * 1024).Should().HaveCount(64 * 1024,
            "a stream exactly at the ceiling is not a bomb");
    }

    [Fact]
    public void RunLength_Bomb_IsRefused()
    {
        // 0x81 = repeat the next byte 128 times: 2 bytes in, 128 out.
        var bomb = Enumerable.Repeat(new byte[] { 0x81, 0x00 }, 16).SelectMany(b => b).ToArray();

        var act = () => BasicStreamFilters.DecodeRunLength(bomb, maxDecodedBytes: 1000);

        ShouldBeGuard(act);
        BasicStreamFilters.DecodeRunLength(bomb, maxDecodedBytes: 16 * 128).Should().HaveCount(16 * 128);
    }

    [Fact]
    public void Ascii85_ZeroGroupBomb_IsRefused()
    {
        var bomb = Encoding.ASCII.GetBytes("zzzzzzzz~>");

        var act = () => BasicStreamFilters.DecodeAscii85(bomb, maxDecodedBytes: 16);

        ShouldBeGuard(act);
        BasicStreamFilters.DecodeAscii85(bomb, maxDecodedBytes: 32).Should().HaveCount(32);
    }

    [Fact]
    public void AsciiHex_PastTheCeiling_IsRefused()
    {
        var hex = Encoding.ASCII.GetBytes("4142434445>");

        var act = () => BasicStreamFilters.DecodeAsciiHex(hex, maxDecodedBytes: 4);

        ShouldBeGuard(act);
        BasicStreamFilters.DecodeAsciiHex(hex, maxDecodedBytes: 5).Should().Equal("ABCDE"u8.ToArray());
    }

    // ── geometry-declaring decoders: refused before allocating ──────────────

    /// <summary>
    /// The predictor's output never outgrows its input, but its PNG row buffer
    /// was sized from /Columns: a 2 GB allocation for a stream with no rows.
    /// Refused from the declaration, so the production ceiling costs nothing.
    /// </summary>
    [Fact]
    public void Predictor_HostileColumns_IsRefusedBeforeAllocatingTheRow()
    {
        var parms = new PdfDictionary();
        parms.SetInt("Predictor", 12);
        parms.SetInt("Columns", 2_000_000_000);
        var flate = Flate(new byte[64]);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var act = () => new FlateFilterDecoder().Decode(flate, new PdfFilterDecodeContext(parms, null));

        ShouldBeGuard(act);
        (GC.GetAllocatedBytesForCurrentThread() - before).Should().BeLessThan(16L * 1024 * 1024,
            "the row must be refused from /Columns, not allocated and then discarded");
    }

    /// <summary>
    /// Group 4 emits a whole row from one V0 bit against an all-white reference
    /// row, so 0xFF bytes are eight 1728-pixel rows each.
    /// </summary>
    [Fact]
    public void Ccitt_Group4Bomb_IsRefused_NotReturnedEmpty()
    {
        var data = Enumerable.Repeat((byte)0xFF, 64).ToArray();
        var parms = new PdfDictionary();
        parms.SetInt("K", -1);
        parms.SetInt("Columns", 1728);
        parms.SetInt("Rows", 64);
        var decoder = new CcittFaxFilterDecoder();

        decoder.Decode(data, new PdfFilterDecodeContext(parms, null), maxDecodedBytes: 1728 / 8 * 64)
            .Should().HaveCount(1728 / 8 * 64, "control: the same input inside the ceiling decodes in full");

        var act = () => decoder.Decode(data, new PdfFilterDecodeContext(parms, null), maxDecodedBytes: 1000);

        // The CCITT decoder turns every failure into empty output; the ceiling
        // must not be one of them.
        ShouldBeGuard(act);
    }

    [Fact]
    public void Ccitt_HostileColumns_IsRefusedBeforeAllocatingARow()
    {
        var parms = new PdfDictionary();
        parms.SetInt("K", -1);
        parms.SetInt("Columns", 2_000_000_000);
        parms.SetInt("Rows", 1);

        var act = () => new CcittFaxFilterDecoder().Decode(new byte[] { 0xFF }, new PdfFilterDecodeContext(parms, null));

        ShouldBeGuard(act);
    }

    /// <summary>
    /// Region, symbol and pattern bitmaps take their size from the codestream,
    /// past the page-size cap that reads the image dictionary.
    /// </summary>
    [Fact]
    public void Jbig2_RegionBitmapPastThePixelBudget_IsRefusedBeforeAllocating()
    {
        var act = () => new Jbig2Bitmap(100_000, 100_000);

        ShouldBeGuard(act);
    }

    [Fact]
    public void Jbig2_MmrRegionPastThePixelBudget_IsRefusedBeforeAllocating()
    {
        var act = () => Jbig2MmrDecoder.Decode(new byte[] { 0xFF }, 100_000, 100_000);

        ShouldBeGuard(act);
    }

    /// <summary>
    /// The same refusal through the registry's JBIG2 filter: an 8x8 image
    /// whose one immediate generic region (MMR) declares 100000 x 100000. The
    /// refusal must leave the decoder as the typed guard, not as a partial page
    /// or a wrapped "corrupt input" fallback.
    /// </summary>
    [Fact]
    public void Jbig2_RegionPastThePixelBudget_IsRefusedThroughTheFilter()
    {
        var segment = new List<byte>();
        void U32(int v) => segment.AddRange(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });
        U32(0);              // segment number
        segment.Add(0x26);   // immediate generic region (38), 1-byte page association
        segment.Add(0x00);   // no referred-to segments
        segment.Add(0x01);   // page 1
        U32(17 + 1 + 1);     // data length: region info, generic flags, one MMR byte
        U32(100_000); U32(100_000); U32(0); U32(0); segment.Add(0x00); // region info
        segment.Add(0x01);   // MMR = 1 (no AT pixels)
        segment.Add(0xFF);

        var stream = new PdfStream(new PdfDictionary(), Array.Empty<byte>());
        stream.SetInt("Width", 8);
        stream.SetInt("Height", 8);

        var act = () => new Jbig2FilterDecoder().Decode(segment.ToArray(), new PdfFilterDecodeContext(null, stream));

        ShouldBeGuard(act);
    }

    /// <summary>
    /// The managed JPX codec allocates the codestream's SIZ image, which the
    /// renderer's dictionary-based pixel gate never sees. A bare SOC + SIZ
    /// declaring 60000 x 60000 x 3 is refused, not handed to the codec, and not
    /// turned into a null "could not decode".
    /// </summary>
    [Fact]
    public void Jpx_SizPastTheCeiling_IsRefusedNotReturnedNull()
    {
        var act = () => JpxDecoder.TryDecodeManaged(J2kHeader(60_000, 60_000, components: 3));

        ShouldBeGuard(act);
    }

    // ── above the decoder: the refusal reaches the caller as an error ───────

    /// <summary>
    /// A page whose only content stream is refused by the decode ceiling must
    /// fail extraction loudly, naming the ceiling, and must not read as an
    /// empty page: redaction cannot remove what extraction never saw, and it
    /// would still report success (CLAUDE.md rule 5). Best-effort reading
    /// (the renderer's path) gets a warning carrying the same reason.
    /// </summary>
    [Fact]
    public void ContentStreamRefusedByTheCeiling_FailsExtraction_AndWarnsTheRenderer()
    {
        using var doc = PdfDocument.Open(TextPageDocument(hostileColumns: true));
        var page = doc.GetPage(1);

        var extract = () => new TextExtractor(page).ExtractText();
        extract.Should().Throw<InvalidOperationException>(
                "a refused content stream is an error, not an empty page")
            .Which.Message.Should().Contain("decode ceiling");

        page.TryGetContentStreamBytes(out var bytes, out var warnings).Should().BeFalse();
        bytes.Should().BeEmpty();
        warnings.Should().ContainSingle()
            .Which.Message.Should().Contain("decode ceiling", "the warning must say why the content is missing");
    }

    /// <summary>Control: the same page with ordinary parameters extracts its text.</summary>
    [Fact]
    public void ContentStreamWithinTheCeiling_Extracts()
    {
        using var doc = PdfDocument.Open(TextPageDocument(hostileColumns: false));

        new TextExtractor(doc.GetPage(1)).ExtractText().Should().Contain("Hello");
    }

    // ── fixtures ────────────────────────────────────────────────────────────

    private static void ShouldBeGuard(Action act)
        => act.Should().Throw<PdfParseException>("output past the decode ceiling must be refused, not allocated or truncated")
            .Where(ex => ex.IsResourceGuard, "a ceiling trip is a resource guard, not an ordinary malformation")
            .Which.Message.Should().Contain("decode ceiling");

    private static void ShouldBeGuard<T>(Func<T> act) => ShouldBeGuard(() => { act(); });

    private static byte[] TextPageDocument(bool hostileColumns)
    {
        // With /Predictor 12 every row is one filter byte (0 = None) plus
        // /Columns bytes; one column makes the content readable as-is.
        var text = "BT /F1 12 Tf 10 10 Td (Hello) Tj ET\n"u8.ToArray();
        var predicted = text.SelectMany(b => new byte[] { 0, b }).ToArray();

        var dict = new PdfDictionary();
        dict.SetName("Filter", "FlateDecode");
        var parms = new PdfDictionary();
        parms.SetInt("Predictor", 12);
        parms.SetInt("Columns", hostileColumns ? 2_000_000_000 : 1);
        dict["DecodeParms"] = parms;

        using var doc = PdfDocument.CreateNew();
        var contents = doc.AddIndirectObject(new PdfStream(dict, Flate(predicted)));
        var page = doc.Pages.AddBlank(200, 100);
        var font = new PdfDictionary();
        font.SetName("Type", "Font");
        font.SetName("Subtype", "Type1");
        font.SetName("BaseFont", "Helvetica");
        var fonts = new PdfDictionary { ["F1"] = font };
        page.Dictionary["Resources"] = new PdfDictionary { ["Font"] = fonts };
        page.Dictionary["Contents"] = contents;
        return doc.SaveToBytes();
    }

    private static byte[] J2kHeader(int width, int height, int components)
    {
        var s = new List<byte> { 0xFF, 0x4F, 0xFF, 0x51 };
        void U16(int v) { s.Add((byte)(v >> 8)); s.Add((byte)v); }
        void U32(int v) { U16(v >> 16); U16(v & 0xFFFF); }
        U16(38 + 3 * components); // Lsiz
        U16(0);                   // Rsiz
        U32(width); U32(height);  // Xsiz, Ysiz
        U32(0); U32(0);           // XOsiz, YOsiz
        U32(width); U32(height);  // XTsiz, YTsiz
        U32(0); U32(0);           // XTOsiz, YTOsiz
        U16(components);
        for (var c = 0; c < components; c++)
        {
            s.Add(7); s.Add(1); s.Add(1); // 8-bit unsigned, no subsampling
        }

        s.AddRange(new byte[] { 0xFF, 0xD9 }); // EOC
        return s.ToArray();
    }

    private static byte[] Flate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(data);
        return output.ToArray();
    }

    private static byte[] Brotli(byte[] data)
    {
        using var output = new MemoryStream();
        using (var b = new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true))
            b.Write(data);
        return output.ToArray();
    }
}
