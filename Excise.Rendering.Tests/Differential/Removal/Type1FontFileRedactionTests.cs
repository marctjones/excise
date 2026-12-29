using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Removal;

/// <summary>
/// #2167: the font-glyph scrub (#1920) removes a redacted glyph from an
/// embedded Type 1 program (<c>/FontFile</c>), the most common font limit in
/// the corpus. Each test redacts a word from a pdfTeX document and checks the
/// saved file with independent readers: qpdf decodes the font stream and a
/// small test-side eexec reader lists its glyph names, MuPDF draws the glyphs
/// through a probe page that names them, and the saved bytes are scanned.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class Type1FontFileRedactionTests : IDisposable
{
    private const int Dpi = 72;
    private readonly List<string> _temp = new();

    [Fact]
    public void RedactedWord_ItsOwnGlyphsLeaveTheProgram_SharedGlyphsStay()
    {
        // issue11473: CMR10 subset (pdfTeX, no /lenIV, 101 /Subrs). "grid" is the
        // only word with g and d; r and i are drawn elsewhere on the page.
        var source = Corpus("pdfjs", "issue11473.pdf");
        var before = Subrs(Write(File.ReadAllBytes(source)), "CMR10");

        var after = AssertRemoved(source, "grid", fontName: "CMR10", removed: ["g", "d"], kept: ["r", "i", "c", "n"], scannerReadsTerm: true);

        AssertOnlyUnsharedSubrsEmptied(before, Subrs(after, "CMR10"));
    }

    [Fact]
    public void MaximumProfile_AlsoRemovesTheGlyphsFromTheProgram()
    {
        // The Maximum profile reflows the line and rebuilds the carrier policy
        // from its own flags; the font scrub must still run under it.
        var source = Corpus("pdfjs", "issue11473.pdf");
        AssertRemoved(source, "grid", fontName: "CMR10", removed: ["g", "d"], kept: ["r", "i", "c", "n"], scannerReadsTerm: true,
            options: RedactionOptions.Maximum with { DrawBox = false });
    }

    [Fact]
    public void KeptText_RendersPixelForPixelAsBefore_InAnIndependentRenderer()
    {
        // Editing the program must not move or reshape any kept glyph. Poppler
        // (pdftocairo) draws page 1 before and after; outside MuPDF's cells for
        // the redacted word, not one pixel may change.
        OracleTools.Require(PdftocairoReferenceRenderer.IsAvailable, "pdftocairo not installed");
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        const int dpi = 100;
        var source = Corpus("pdfjs", "issue11473.pdf");
        var stext = MutoolTextExtractor.ParseCharBoxes(MutoolTextExtractor.ExtractStext(source, 1, null)!)!;
        var boxes = TermBoxes(stext, "grid");
        boxes.Should().NotBeEmpty("anti-vacuity: MuPDF locates the word before the redaction");

        byte[] after;
        using (var doc = PdfDocument.Open(source))
        {
            var report = doc.RedactText("grid", RedactionOptions.Default with { DrawBox = false });
            report.VerifiedRemovals.Should().BeGreaterThan(0);
            report.Carriers.Where(c => c.Carrier.StartsWith("font ", StringComparison.Ordinal)).Should().BeEmpty(
                "the Type1 program is edited, not reported");
            after = doc.SaveToBytes();
        }
        Type1GlyphNames(Write(after), "CMR10").Should().NotContain("g", "anti-vacuity: the program was edited");

        using var before = PdftocairoReferenceRenderer.RenderPage(source, 1, dpi)!;
        using var redacted = PdftocairoReferenceRenderer.RenderPage(Write(after), 1, dpi)!;
        redacted.Width.Should().Be(before.Width);
        redacted.Height.Should().Be(before.Height);
        var scale = dpi / 72.0;
        bool Masked(int x, int y) => boxes.Any(b =>
            x >= (b.Left - 2) * scale && x <= (b.Right + 2) * scale && y >= (b.ScreenTop - 2) * scale && y <= (b.ScreenBottom + 2) * scale);

        int changedOutside = 0, inkInsideBefore = 0, inkInsideAfter = 0, keptInk = 0;
        for (var y = 0; y < before.Height; y++)
            for (var x = 0; x < before.Width; x++)
            {
                var a = before.GetPixel(x, y);
                var b = redacted.GetPixel(x, y);
                if (Masked(x, y))
                {
                    if (IsInk(a)) inkInsideBefore++;
                    if (IsInk(b)) inkInsideAfter++;
                }
                else
                {
                    if (a != b) changedOutside++;
                    if (IsInk(a)) keptInk++;
                }
            }
        keptInk.Should().BeGreaterThan(1000, "anti-vacuity: the page has kept text outside the word");
        inkInsideBefore.Should().BeGreaterThan(0, "anti-vacuity: Poppler draws the word before the redaction");
        inkInsideAfter.Should().Be(0, "Poppler draws nothing where the word was");
        changedOutside.Should().Be(0, "every kept glyph renders exactly as before");

        static bool IsInk(SKColor c) => c.Red < 200 || c.Green < 200 || c.Blue < 200;
    }

    /// <summary>MuPDF's cells for each occurrence of <paramref name="term"/> on the page, in points from the top-left.</summary>
    private static List<(double Left, double ScreenTop, double Right, double ScreenBottom)> TermBoxes(MutoolStextPage page, string term)
    {
        var chars = page.Chars;
        var text = string.Concat(chars.Select(c => c.Text.Length == 1 ? c.Text : "\uFFFD"));
        var boxes = new List<(double Left, double ScreenTop, double Right, double ScreenBottom)>();
        for (var at = text.IndexOf(term, StringComparison.Ordinal); at >= 0; at = text.IndexOf(term, at + 1, StringComparison.Ordinal))
        {
            var cells = chars.Skip(at).Take(term.Length).ToList();
            boxes.Add((cells.Min(c => c.Left), cells.Min(c => c.Top), cells.Max(c => c.Right), cells.Max(c => c.Bottom)));
        }
        return boxes;
    }

    [Fact]
    public void ASubroutineOnlyTheRedactedGlyphsDraw_LeavesWithThem()
    {
        // issue18823: CMR17 subset whose /Subrs 9 and 13 hold path operators.
        // "radio" alone draws a, d and i; r and o are in "group" and "Toggle".
        var source = Corpus("pdfjs", "issue18823.pdf");
        var before = Subrs(Write(File.ReadAllBytes(source)), "CMR17");
        var pathsBefore = before.Where(s => DrawsPath(s.Value)).Select(s => s.Key).ToList();
        pathsBefore.Should().NotBeEmpty("anti-vacuity: some subroutines hold outline fragments");

        var after = AssertRemoved(source, "radio", fontName: "CMR17", removed: ["a", "d", "i"], kept: ["r", "o", "b", "u"], scannerReadsTerm: true);

        var subrsAfter = Subrs(after, "CMR17");
        subrsAfter.Where(s => DrawsPath(s.Value)).Should().HaveCountLessThan(pathsBefore.Count, "a fragment only the removed glyphs drew is emptied");
        AssertOnlyUnsharedSubrsEmptied(before, subrsAfter);
    }

    /// <summary>
    /// Subroutines past the fixed 0-3 that only removed glyphs used (outline
    /// fragments and hint sets alike) become a bare return; every other one is
    /// byte for byte what it was, and the numbering is kept.
    /// </summary>
    private static void AssertOnlyUnsharedSubrsEmptied(Dictionary<int, byte[]> before, Dictionary<int, byte[]> after)
    {
        after.Keys.Should().BeEquivalentTo(before.Keys);
        static bool Live(KeyValuePair<int, byte[]> s) => s.Key > 3 && !s.Value.SequenceEqual(new byte[] { 11 });
        var liveBefore = before.Where(Live).Select(s => s.Key).ToList();
        var liveAfter = after.Where(Live).Select(s => s.Key).ToList();
        liveAfter.Should().HaveCountLessThan(liveBefore.Count, "the removed glyphs' own subroutines are emptied");
        foreach (var s in after)
            if (!s.Value.SequenceEqual(new byte[] { 11 }) || before[s.Key].SequenceEqual(new byte[] { 11 }))
                s.Value.Should().Equal(before[s.Key], $"subroutine {s.Key} is kept or emptied, never changed");
        foreach (var fixedSubr in before.Keys.Where(k => k <= 3))
            after[fixedSubr].Should().Equal(before[fixedSubr]);
    }

    [Fact]
    public void LenIVZero_RedactedWord_ItsOwnGlyphsLeaveTheProgram()
    {
        // issue1453: AvantGarde-Book subset with /lenIV 0 (unencrypted charstrings).
        // "NewLady" alone draws N, w, L, a, d and y; T, h, e, B and C stay.
        var source = Corpus("pdfjs", "issue1453.pdf");
        // The term is not one string in the content stream, so the leak scanner
        // cannot see it even before; the probe page and MuPDF's text are the checks.
        AssertRemoved(source, "NewLady", fontName: "AvantGarde-Book", removed: ["N", "w", "L", "a", "d", "y"], kept: ["T", "h", "e", "B", "C"], scannerReadsTerm: false);
    }

    [Fact]
    public void AProgramHoldingManyGlyphsNeverDrawn_IsLeftAsItIs()
    {
        // issue3584: the CMBX12 "subset" carries 70 glyphs to draw "waves". Removing
        // five would punch holes that single them out (#1920, blend in): the
        // program is left byte for byte, and that is not a refusal.
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        var source = Corpus("pdfjs", "issue3584.pdf");
        var namesBefore = Type1GlyphNames(Write(File.ReadAllBytes(source)), "CMBX12");
        namesBefore.Should().HaveCountGreaterThan(50, "anti-vacuity: the program carries many glyphs never drawn");

        using var doc = PdfDocument.Open(source);
        var report = doc.RedactText("waves", RedactionOptions.Default with { DrawBox = false });
        report.VerifiedRemovals.Should().BeGreaterThan(0);
        report.Carriers.Where(c => c.Carrier.StartsWith("font ", StringComparison.Ordinal)).Should().BeEmpty();
        var after = Write(doc.SaveToBytes());
        Type1GlyphNames(after, "CMBX12").Should().Equal(namesBefore);
        MutoolTextExtractor.ExtractPage(after, 1).Should().NotContain("waves");
    }

    private string AssertRemoved(string source, string term, string fontName, string[] removed, string[] kept, bool scannerReadsTerm,
        RedactionOptions? options = null)
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var before = File.ReadAllBytes(source);
        if (scannerReadsTerm)
            SavedPdfLeakScanner.FindTerm(before, term).Should().NotBeEmpty("anti-vacuity: the scanner finds the term before the redaction");
        MutoolTextExtractor.ExtractPage(source, 1).Should().Contain(term, "anti-vacuity: MuPDF reads the term before the redaction");
        var namesBefore = Type1GlyphNames(Write(before), fontName);
        namesBefore.Should().Contain(removed.Concat(kept), "anti-vacuity: the subset carries every glyph the test names");
        var probeBefore = Write(WithProbePage(before, fontName, removed.Concat(kept).ToArray()));
        using (var bmp = MutoolReferenceRenderer.RenderPage(probeBefore, 2, Dpi))
            for (var i = 0; i < removed.Length + kept.Length; i++)
                InkFractionIn(bmp!, ProbeBox(i)).Should().BeGreaterThan(0.01, $"control: MuPDF draws glyph #{i} before the redaction");

        byte[] after;
        using (var doc = PdfDocument.Open(before))
        {
            var report = doc.RedactText(term, options ?? RedactionOptions.Default with { DrawBox = false });
            report.VerifiedRemovals.Should().BeGreaterThan(0, "the term must be matched and removed");
            report.Carriers.Where(c => c.Carrier.StartsWith("font ", StringComparison.Ordinal)).Should().BeEmpty(
                "the Type1 program is edited, not reported");
            after = doc.SaveToBytes();
        }

        SavedPdfLeakScanner.FindTerm(after, term).Should().BeEmpty();
        var afterPath = Write(after);
        var namesAfter = Type1GlyphNames(afterPath, fontName);
        namesAfter.Should().NotContain(removed, "the removed glyphs' names and outlines are gone from /CharStrings");
        namesAfter.Should().Contain(kept);
        namesAfter.Should().Contain(".notdef");
        CharSet(afterPath, fontName).Should().NotContain(removed, "the descriptor's /CharSet no longer names them");
        QpdfReferenceTool.Check(afterPath)!.Value.Success.Should().BeTrue("qpdf must accept the saved file");

        var probeAfter = Write(WithProbePage(after, fontName, removed.Concat(kept).ToArray()));
        using (var bmp = MutoolReferenceRenderer.RenderPage(probeAfter, 2, Dpi))
        {
            for (var i = 0; i < removed.Length; i++)
                InkFractionIn(bmp!, ProbeBox(i)).Should().BeLessThan(0.001, $"MuPDF must draw nothing for /{removed[i]}");
            for (var i = removed.Length; i < removed.Length + kept.Length; i++)
                InkFractionIn(bmp!, ProbeBox(i)).Should().BeGreaterThan(0.01, $"MuPDF still draws the kept /{kept[i - removed.Length]}");
        }

        // Page 1 keeps every kept glyph: MuPDF reads the rest of the text.
        var text = MutoolTextExtractor.ExtractPage(afterPath, 1);
        text.Should().NotContain(term);
        foreach (var name in kept) text.Should().Contain(name);
        return afterPath;
    }

    // ---- fixture and readers -------------------------------------------------------

    private static string Corpus(string corpus, string file)
    {
        var path = TestRepoLayout.FindFile("test-pdfs", corpus, file);
        Assert.SkipWhen(path == null, $"gitignored {corpus} corpus not present (test-pdfs/{corpus}/{file})."); // [requires: corpus:pdfjs]
        return path!;
    }

    private static PdfRectangle ProbeBox(int i) => new(30 + 52 * i, 692, 30 + 52 * i + 48, 740);

    /// <summary>A second page that draws each of <paramref name="glyphs"/> through <paramref name="fontName"/>'s descriptor, named by /Differences.</summary>
    private static byte[] WithProbePage(byte[] bytes, string fontName, string[] glyphs)
    {
        using var doc = PdfDocument.Open(bytes);
        var (_, font) = doc.GetPage(1).GetFonts().First(f => (f.Font.GetDirectNameOrNull("BaseFont") ?? "").EndsWith("+" + fontName, StringComparison.Ordinal));
        var differences = new PdfArray { (PdfObject)new PdfInteger(1) };
        foreach (var g in glyphs) differences.Add((PdfObject)new PdfName(g));
        var encoding = new PdfDictionary();
        encoding.SetName("Type", "Encoding");
        encoding.Set("Differences", differences);
        var widths = new PdfArray();
        foreach (var _ in glyphs) widths.Add((PdfObject)new PdfInteger(600));
        var probe = new PdfDictionary();
        probe.SetName("Type", "Font");
        probe.SetName("Subtype", "Type1");
        probe.SetName("BaseFont", font.GetDirectNameOrNull("BaseFont")!);
        probe.SetInt("FirstChar", 1);
        probe.SetInt("LastChar", glyphs.Length);
        probe.Set("Widths", widths);
        probe.Set("Encoding", encoding);
        probe.Set("FontDescriptor", font.GetOptional("FontDescriptor")!);

        var content = new StringBuilder();
        for (var i = 0; i < glyphs.Length; i++)
            content.Append($"BT /P 40 Tf {30 + 52 * i} 700 Td <{i + 1:X2}> Tj ET\n");
        var page = doc.Pages.AddBlank(612, 792);
        var fonts = new PdfDictionary();
        fonts.Set("P", doc.AddIndirectObject(probe));
        var resources = new PdfDictionary();
        resources.Set("Font", fonts);
        page.Dictionary.Set("Resources", resources);
        page.Dictionary.Set("Contents", doc.AddIndirectObject(new PdfStream(Encoding.ASCII.GetBytes(content.ToString()))));
        return doc.SaveToBytes();
    }

    /// <summary>The /Subrs charstrings, decrypted and without their /lenIV leading bytes, read test-side.</summary>
    private Dictionary<int, byte[]> Subrs(string path, string fontName)
    {
        var text = Encoding.Latin1.GetString(DecryptedPrivate(path, fontName));
        var lenIV = Regex.Match(text, @"/lenIV\s+(-?\d+)") is { Success: true } l ? int.Parse(l.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 4;
        var end = text.IndexOf("/CharStrings", StringComparison.Ordinal);
        var result = new Dictionary<int, byte[]>();
        foreach (Match m in Regex.Matches(text[..end], @"dup\s+(\d+)\s+(\d+)\s+(RD|-\|)\s"))
        {
            var body = Encoding.Latin1.GetBytes(text.Substring(m.Index + m.Length, int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture)));
            int r = 4330;
            var cs = new byte[body.Length];
            for (var i = 0; i < body.Length; i++)
            {
                cs[i] = lenIV < 0 ? body[i] : (byte)(body[i] ^ (r >> 8));
                r = ((body[i] + r) * 52845 + 22719) & 0xffff;
            }
            result[int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)] = cs[Math.Max(lenIV, 0)..];
        }
        return result;
    }

    /// <summary>Whether a charstring holds a path construction operator (Type 1 Font Format §6.4).</summary>
    private static bool DrawsPath(byte[] cs)
    {
        for (var i = 0; i < cs.Length; i++)
        {
            int b = cs[i];
            if (b >= 32) { if (b is >= 247 and <= 254) i++; else if (b == 255) i += 4; continue; }
            if (b == 12) { i++; continue; }
            if (b is 4 or 5 or 6 or 7 or 8 or 9 or 21 or 22 or 30 or 31) return true;
        }
        return false;
    }

    /// <summary>The program's eexec section decrypted, read through qpdf.</summary>
    private byte[] DecryptedPrivate(string path, string fontName)
    {
        // QDF renumbers objects, so the stream is read back from the dump itself.
        var dump = QpdfReferenceTool.DecodedObjectDump(path)!;
        var dumpPath = Write(dump);
        var program = FontObject(Encoding.Latin1.GetString(dump), fontName, "FontFile");
        var stream = QpdfReferenceTool.FilteredStreamData(dumpPath, program);
        stream.Status.Should().Be(QpdfStreamDataStatus.Ok);
        var data = stream.Bytes;
        var eexec = data.AsSpan().IndexOf("eexec"u8) + 5;
        while (data[eexec] is (byte)'\r' or (byte)'\n' or (byte)' ' or (byte)'\t') eexec++;
        int r = 55665;
        var plain = new byte[data.Length - eexec];
        for (var i = eexec; i < data.Length; i++)
        {
            plain[i - eexec] = (byte)(data[i] ^ (r >> 8));
            r = ((data[i] + r) * 52845 + 22719) & 0xffff;
        }
        return plain;
    }

    /// <summary>The /CharStrings names of the font program, read through qpdf and a test-side eexec decrypt.</summary>
    private List<string> Type1GlyphNames(string path, string fontName)
    {
        var text = Encoding.Latin1.GetString(DecryptedPrivate(path, fontName));
        var at = text.IndexOf("/CharStrings", StringComparison.Ordinal);
        at.Should().BeGreaterThan(0, "the program has a /CharStrings dictionary");
        var names = new List<string>();
        var p = text.IndexOf("begin", at, StringComparison.Ordinal) + 5;
        var entry = new Regex(@"\G\s*/([^\s/\[\]{}()<>]+)\s+(\d+)\s+(RD|-\|)\s");
        while (entry.Match(text, p) is { Success: true } m)
        {
            names.Add(m.Groups[1].Value);
            p = m.Index + m.Length + int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            p = Regex.Match(text[p..], @"^\s*(ND|\|-|noaccess\s+def)").Length + p;
        }
        names.Should().NotBeEmpty();
        return names;
    }

    private static List<string> CharSet(string path, string fontName)
    {
        var dump = Encoding.Latin1.GetString(QpdfReferenceTool.DecodedObjectDump(path)!);
        var descriptor = Descriptor(dump, fontName);
        var charSet = Regex.Match(descriptor, @"/CharSet\s*\(([^)]*)\)");
        return charSet.Success ? charSet.Groups[1].Value.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList() : new List<string>();
    }

    /// <summary>The text of the font descriptor object of <paramref name="fontName"/> in a QDF dump.</summary>
    private static string Descriptor(string dump, string fontName)
    {
        // Each object's dictionary: from its header to endobj or its stream data.
        var objects = Regex.Matches(dump, @"(?m)^\d+ 0 obj\r?\n").Select(m =>
        {
            var end = dump.IndexOf("endobj", m.Index + m.Length, StringComparison.Ordinal);
            var stream = dump.IndexOf("\nstream", m.Index + m.Length, StringComparison.Ordinal);
            if (stream >= 0 && stream < end) end = stream;
            return dump[(m.Index + m.Length)..end];
        });
        var matches = objects.Where(o => Regex.IsMatch(o, @"/Type\s*/FontDescriptor")
            && Regex.IsMatch(o, @"/FontName\s*/[A-Z]{6}\+" + fontName + @"\b")).ToList();
        matches.Should().ContainSingle($"the dump has one {fontName} descriptor");
        return matches[0];
    }

    /// <summary>The object number of the descriptor's <paramref name="key"/> stream in a QDF dump.</summary>
    private static int FontObject(string dump, string fontName, string key)
    {
        var m = Regex.Match(Descriptor(dump, fontName), @"/" + key + @"\s+(\d+)\s+0\s+R");
        m.Success.Should().BeTrue($"the {fontName} descriptor names its /{key}");
        return int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private string Write(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-2167-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);
        _temp.Add(path);
        return path;
    }

    private static double InkFractionIn(SKBitmap bmp, PdfRectangle box)
    {
        const double scale = Dpi / 72.0;
        int x0 = Math.Max(0, (int)(box.Left * scale)), x1 = Math.Min(bmp.Width - 1, (int)(box.Right * scale));
        int y0 = Math.Max(0, (int)((792 - box.Top) * scale)), y1 = Math.Min(bmp.Height - 1, (int)((792 - box.Bottom) * scale));
        int ink = 0, total = 0;
        for (var y = y0; y <= y1; y++)
            for (var x = x0; x <= x1; x++)
            {
                var c = bmp.GetPixel(x, y);
                total++;
                if (c.Red < 200 || c.Green < 200 || c.Blue < 200) ink++;
            }
        return total == 0 ? 0 : (double)ink / total;
    }

    public void Dispose()
    {
        foreach (var path in _temp)
            try { File.Delete(path); } catch (IOException) { }
    }
}
