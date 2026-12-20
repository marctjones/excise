using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.ReferenceTools;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Removal;

/// <summary>
/// #2261: CIDFontType2 routes where extraction or the font scrubber chose a
/// different glyph rule from the renderer. The fixtures embed the DejaVu Sans
/// subset excise's own writer produces under a hand-built Type0 font; the
/// subset keeps the full font's glyph ids.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class CidFontGlyphRouteRedactionTests : IDisposable
{
    private const int Dpi = 150;
    private const double FontSize = 24;
    private readonly List<string> _temp = new();

    // "ONLY" at x = 72, "SECRET" at x = 222: no letter shared between them.
    private static readonly PdfRectangle OnlyBox = new(73, 698, 140, 720);
    private static readonly PdfRectangle SecretBox = new(223, 698, 330, 720);

    [Fact]
    public void UnreadableCidToGidMap_TextIsExtractedAndRedacted_AsDrawn()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        // No /ToUnicode, /Encoding /Identity-H, codes = the glyph ids, and a
        // /CIDToGIDMap stream whose Flate data cannot be decoded. The renderer
        // draws it as identity CID = GID; extraction used to drop the program's
        // whole cmap and guess, so "SECRET" could not be found.
        var full = FullFont();
        var program = Subset("ONLY SECRET", withCmap: true);
        var path = Write(BuildPdf(program, Codes(full, "ONLY", byGlyph: true), Codes(full, "SECRET", byGlyph: true),
            toUnicodeIdentity: false, brokenCidToGidMap: true));

        using (var probe = PdfDocument.Open(path))
        {
            var cidFont = (PdfDictionary)probe.Resolve(((PdfArray)probe.Resolve(
                ((PdfDictionary)probe.Resolve(((PdfDictionary)probe.Resolve(probe.GetPage(1).Resources!.GetOptional("Font")!))
                    .Values.First())).GetOptional("DescendantFonts")!))[0]);
            CidToGidMapPolicy.TryReadApplicableStreamMap(cidFont, probe.Resolve, out _).Should().BeFalse(
                "anti-vacuity: the fixture's /CIDToGIDMap stream must be unreadable");
        }

        using var mutoolBefore = MutoolReferenceRenderer.RenderPage(path, 1, Dpi);
        mutoolBefore.Should().NotBeNull();
        InkFractionIn(mutoolBefore!, SecretBox).Should().BeGreaterThan(0.02, "control: MuPDF draws the secret");

        var redacted = Path.Combine(Path.GetTempPath(), $"excise-2261-a-{Guid.NewGuid():N}.pdf");
        _temp.Add(redacted);
        using (var doc = PdfDocument.Open(path))
        {
            doc.GetPage(1).Text.Should().Contain("ONLY").And.Contain("SECRET",
                "the program's cmap still names the glyphs when the map stream is unreadable");
            doc.RedactText("SECRET", RedactionOptions.Default with { DrawBox = false }).VerifiedRemovals.Should().Be(1);
            doc.Save(redacted);
        }

        // Neither SavedPdfLeakScanner nor MuPDF's text can read glyph-id codes
        // without a /ToUnicode, so MuPDF's pixels are the independent check.
        using var mutoolAfter = MutoolReferenceRenderer.RenderPage(redacted, 1, Dpi);
        mutoolAfter.Should().NotBeNull();
        InkFractionIn(mutoolAfter!, SecretBox).Should().BeLessThan(0.001, "MuPDF must draw nothing where the secret was");
        InkFractionIn(mutoolAfter!, OnlyBox).Should().BeGreaterThan(0.02, "the kept word is still drawn");
    }

    [Fact]
    public void ToUnicodeIdentityH_ScrubBlanksBothGlyphsACidCanDraw()
    {
        // /ToUnicode /Identity-H, /CIDToGIDMap /Identity, codes = Unicode.
        // Excise's renderer draws each CID through the program's Unicode cmap;
        // the spec and MuPDF draw GID = CID. The subset carries an outline at
        // both for every letter, so each reading draws the secret. The scrubber
        // blanked only GID = CID, keeping the cmap glyphs excise draws.
        var full = FullFont();
        var text = "ONLY SECRET" + string.Concat("ONLYSECRT".Select(ch => (char)CodepointOfGid(full, ch)));
        var path = Write(BuildPdf(Subset(text, withCmap: true), Codes(full, "ONLY", byGlyph: false),
            Codes(full, "SECRET", byGlyph: false), toUnicodeIdentity: true, brokenCidToGidMap: false));

        AssertScrubbed(path);
    }

    [Fact]
    public void ToUnicodeIdentityH_WithoutACmap_ScrubBlanksGidEqualsCid()
    {
        // As above with a program that has no cmap table: excise's renderer
        // falls back to GID = CID, as MuPDF draws it.
        var full = FullFont();
        var text = string.Concat("ONLYSECRT".Select(ch => (char)CodepointOfGid(full, ch)));
        var path = Write(BuildPdf(Subset(text, withCmap: false), Codes(full, "ONLY", byGlyph: false),
            Codes(full, "SECRET", byGlyph: false), toUnicodeIdentity: true, brokenCidToGidMap: false));

        AssertScrubbed(path);
    }

    private void AssertScrubbed(string path)
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var secretBefore = FontCarrierProbe.Measure(path, "SECRT");
        secretBefore.Should().HaveCount(5, "anti-vacuity: the probe reads the one font");
        secretBefore.Should().OnlyContain(c => c.NonEmptyOutlineGids.Count > 0,
            "anti-vacuity: the subset carries an outline for every letter of the secret");
        SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(path), "SECRET").Should().NotBeEmpty(
            "anti-vacuity: the scanner reads the secret's UTF-16 codes before the redaction");
        using (var mutoolBefore = MutoolReferenceRenderer.RenderPage(path, 1, Dpi))
            InkFractionIn(mutoolBefore!, SecretBox).Should().BeGreaterThan(0.02, "control: MuPDF draws the secret at GID = CID");

        using (var doc = PdfDocument.Open(path))
        {
            doc.GetPage(1).Text.Should().Contain("ONLY").And.Contain("SECRET");
            using var before = new SkiaRenderer().RenderPage(doc.GetPage(1), new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
            InkFractionIn(before, SecretBox).Should().BeGreaterThan(0.02, "control: excise draws the secret");
        }

        var redacted = Path.Combine(Path.GetTempPath(), $"excise-2261-b-{Guid.NewGuid():N}.pdf");
        _temp.Add(redacted);
        using (var doc = PdfDocument.Open(path))
        {
            var report = doc.RedactText("SECRET", RedactionOptions.Default with { DrawBox = false });
            report.VerifiedRemovals.Should().Be(1);
            report.Carriers.Where(c => c.Carrier.StartsWith("font ", StringComparison.Ordinal)).Should().BeEmpty(
                "the font route is understood, so its program is edited rather than reported");
            doc.Save(redacted);
        }

        SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(redacted), "SECRET").Should().BeEmpty();
        var secretAfter = FontCarrierProbe.Measure(redacted, "SECRT");
        secretAfter.Should().HaveCount(5);
        secretAfter.Should().OnlyContain(c => c.NonEmptyOutlineGids.Count == 0,
            "every outline S, E, C, R and T could draw with is gone from the program");
        var keptAfter = FontCarrierProbe.Measure(redacted, "ONLY");
        keptAfter.Should().HaveCount(4);
        keptAfter.Should().OnlyContain(c => c.NonEmptyOutlineGids.Count > 0,
            "O, N, L and Y are still drawn and keep their outlines");
        using var mutoolAfter = MutoolReferenceRenderer.RenderPage(redacted, 1, Dpi);
        mutoolAfter.Should().NotBeNull();
        InkFractionIn(mutoolAfter!, SecretBox).Should().BeLessThan(0.001, "MuPDF must draw nothing where the secret was");
        InkFractionIn(mutoolAfter!, OnlyBox).Should().BeGreaterThan(0.02, "MuPDF still draws the kept word");
    }

    // ---- fixture ------------------------------------------------------------------

    private static byte[] FullFontBytes()
    {
        var font = TestRepoLayout.FindFile("Excise.Core.Tests", "Fixtures", "Fonts", "DejaVuSans.ttf");
        Assert.SkipWhen(font == null, TestRepoLayout.AbsenceReason(
            "DejaVu Sans fixture", "Excise.Core.Tests/Fixtures/Fonts/DejaVuSans.ttf"));
        return File.ReadAllBytes(font!);
    }

    private static TrueTypeFontFile FullFont() => TrueTypeFontFile.Parse(FullFontBytes());

    /// <summary>The codepoint whose glyph id in the full font equals <paramref name="ch"/>'s code.</summary>
    private static int CodepointOfGid(TrueTypeFontFile full, char ch)
    {
        var codepoint = full.Cmap.Where(kv => kv.Value == ch).Select(kv => kv.Key).DefaultIfEmpty(0).Min();
        codepoint.Should().NotBe(0, $"the full font must have a character at glyph id {(int)ch}");
        return codepoint;
    }

    /// <summary>
    /// The FontFile2 subset excise's writer embeds for <paramref name="text"/>,
    /// optionally with the full font's cmap put back (the writer drops it).
    /// </summary>
    private static byte[] Subset(string text, bool withCmap)
    {
        var fullBytes = FullFontBytes();
        var doc = PdfDocument.CreateNew();
        var page = doc.Pages.AddBlank(612, 792);
        using (var g = page.GetGraphics())
            g.DrawString(text, PdfFont.FromTrueType(fullBytes, 18), PdfBrush.Black, 72, 100);

        using var saved = PdfDocument.Open(doc.SaveToBytes());
        var fonts = (PdfDictionary)saved.Resolve(saved.GetPage(1).Resources!.GetOptional("Font")!);
        var type0 = (PdfDictionary)saved.Resolve(fonts.Values.First());
        var cidFont = (PdfDictionary)saved.Resolve(((PdfArray)saved.Resolve(type0.GetOptional("DescendantFonts")!))[0]);
        var descriptor = (PdfDictionary)saved.Resolve(cidFont.GetOptional("FontDescriptor")!);
        var subset = ((PdfStream)saved.Resolve(descriptor.GetOptional("FontFile2")!)).DecodedData;
        Tables(subset).Should().NotContainKey("cmap", "the writer's subset has no cmap");
        return withCmap ? WithTable(subset, "cmap", Tables(fullBytes)["cmap"]) : subset;
    }

    private static Dictionary<string, byte[]> Tables(byte[] sfnt)
    {
        var tables = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        int count = (sfnt[4] << 8) | sfnt[5];
        for (var i = 0; i < count; i++)
        {
            var rec = 12 + 16 * i;
            var tag = Encoding.ASCII.GetString(sfnt, rec, 4);
            var offset = (int)U32(sfnt, rec + 8);
            var length = (int)U32(sfnt, rec + 12);
            tables[tag] = sfnt.AsSpan(offset, length).ToArray();
        }
        return tables;
    }

    /// <summary><paramref name="sfnt"/> with table <paramref name="tag"/> added or replaced.</summary>
    private static byte[] WithTable(byte[] sfnt, string tag, byte[] body)
    {
        var tables = Tables(sfnt);
        tables[tag] = body;
        var tags = tables.Keys.OrderBy(t => t, StringComparer.Ordinal).ToList();
        int n = tags.Count, entrySelector = (int)Math.Floor(Math.Log2(n)), searchRange = 16 << entrySelector;
        var output = new MemoryStream();
        output.Write(sfnt, 0, 4);
        output.Write([(byte)(n >> 8), (byte)n, (byte)(searchRange >> 8), (byte)searchRange,
            (byte)(entrySelector >> 8), (byte)entrySelector, (byte)((n * 16 - searchRange) >> 8), (byte)(n * 16 - searchRange)]);
        var offset = 12 + 16 * n;
        foreach (var t in tags)
        {
            var data = tables[t];
            output.Write(Encoding.ASCII.GetBytes(t));
            WriteU32(output, Checksum(data));
            WriteU32(output, (uint)offset);
            WriteU32(output, (uint)data.Length);
            offset += (data.Length + 3) & ~3;
        }
        foreach (var t in tags)
        {
            output.Write(tables[t]);
            while (output.Length % 4 != 0) output.WriteByte(0);
        }
        return output.ToArray();
    }

    private static uint U32(byte[] b, int o) => (uint)((b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]);

    private static void WriteU32(Stream s, uint v) => s.Write([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);

    private static uint Checksum(byte[] data)
    {
        uint sum = 0;
        for (var i = 0; i < data.Length; i += 4)
        {
            uint word = 0;
            for (var j = 0; j < 4; j++) word = (word << 8) | (i + j < data.Length ? data[i + j] : 0u);
            sum += word;
        }
        return sum;
    }

    private static string Codes(TrueTypeFontFile full, string text, bool byGlyph) =>
        string.Concat(text.Select(ch => (byGlyph ? full.GidForCodepoint(ch) : ch).ToString("X4")));

    private static byte[] BuildPdf(byte[] program, string keepCodes, string secretCodes, bool toUnicodeIdentity, bool brokenCidToGidMap)
    {
        var content = $"BT /F0 {FontSize} Tf 72 700 Td <{keepCodes}> Tj 150 0 Td <{secretCodes}> Tj ET";
        var cidToGid = brokenCidToGidMap ? "/CIDToGIDMap 7 0 R" : "/CIDToGIDMap/Identity";
        var toUnicode = toUnicodeIdentity ? "/ToUnicode/Identity-H" : "";
        var objects = new List<byte[]>
        {
            Ascii("<</Type/Catalog/Pages 2 0 R>>"),
            Ascii("<</Type/Pages/Count 1/Kids[3 0 R]>>"),
            Ascii("<</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/Resources<</Font<</F0 4 0 R>>>>/Contents 5 0 R>>"),
            Ascii($"<</Type/Font/Subtype/Type0/BaseFont/AAAAAA+DejaVuSans/Encoding/Identity-H{toUnicode}" +
                  "/DescendantFonts[8 0 R]>>"),
            Ascii($"<</Length {content.Length}>>\nstream\n{content}\nendstream"),
            Ascii($"<</Length {program.Length}/Length1 {program.Length}>>\nstream\n").Concat(program).Concat(Ascii("\nendstream")).ToArray(),
            // Flate-filtered bytes that are not a zlib stream.
            Ascii("<</Filter/FlateDecode/Length 16>>\nstream\nnot zlib data!!\nendstream"),
            Ascii("<</Type/Font/Subtype/CIDFontType2/BaseFont/AAAAAA+DejaVuSans" +
                  $"/CIDSystemInfo<</Registry(Adobe)/Ordering(Identity)/Supplement 0>>/DW 700{cidToGid}/FontDescriptor 9 0 R>>"),
            Ascii("<</Type/FontDescriptor/FontName/AAAAAA+DejaVuSans/Flags 32/FontBBox[-1021 -463 1793 1232]" +
                  "/ItalicAngle 0/Ascent 928/Descent -236/CapHeight 729/StemV 80/FontFile2 6 0 R>>"),
        };

        var output = new MemoryStream();
        output.Write(Ascii("%PDF-1.7\n"));
        var offsets = new long[objects.Count];
        for (var i = 0; i < objects.Count; i++)
        {
            offsets[i] = output.Length;
            output.Write(Ascii($"{i + 1} 0 obj "));
            output.Write(objects[i]);
            output.Write(Ascii(" endobj\n"));
        }

        var xref = output.Length;
        var trailer = new StringBuilder($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) trailer.Append($"{offset:D10} 00000 n \n");
        trailer.Append($"trailer <</Size {objects.Count + 1}/Root 1 0 R>>\nstartxref\n{xref}\n%%EOF\n");
        output.Write(Ascii(trailer.ToString()));
        return output.ToArray();
    }

    private static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);

    private string Write(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-2261-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);
        _temp.Add(path);
        return path;
    }

    private static double InkFractionIn(SKBitmap bmp, PdfRectangle box)
    {
        const double scale = Dpi / 72.0;
        const double pageHeight = 792;
        int x0 = Math.Max(0, (int)(box.Left * scale));
        int x1 = Math.Min(bmp.Width - 1, (int)(box.Right * scale));
        int y0 = Math.Max(0, (int)((pageHeight - box.Top) * scale));
        int y1 = Math.Min(bmp.Height - 1, (int)((pageHeight - box.Bottom) * scale));
        if (x1 <= x0 || y1 <= y0) return 0;

        int ink = 0, total = 0;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                var p = bmp.GetPixel(x, y);
                total++;
                if (p.Red < 200 || p.Green < 200 || p.Blue < 200) ink++;
            }
        return total == 0 ? 0 : (double)ink / total;
    }

    public void Dispose()
    {
        foreach (var path in _temp)
            try { File.Delete(path); } catch (IOException) { }
    }
}
