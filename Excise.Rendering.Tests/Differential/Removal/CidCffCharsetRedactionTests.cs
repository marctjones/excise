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
/// #2167: a bare CIDFontType0C subset whose charset lists only the CIDs the
/// document draws. Emptying a removed glyph's charstring would leave its CID in
/// the charset (and in the descriptor's /CIDSet), naming the character, so the
/// glyph is deleted from the program. Each test redacts a word from a corpus
/// document and checks the saved file with readers excise does not share:
/// qpdf decodes the program and /CIDSet and a small test-side reader lists the
/// charset; MuPDF draws the CIDs through a probe page; MuPDF, Poppler,
/// Ghostscript and PDFBox draw every page with and without the edited program; excise's
/// own renderer draws the open document as it draws the saved one; the bytes
/// are scanned.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class CidCffCharsetRedactionTests : IDisposable
{
    private const int Dpi = 72;
    private readonly List<string> _temp = new();

    [Fact]
    public void Format1Charset_ARangeSplitByTheRemovedCid_AndCidSetEdited()
    {
        // issue15753: MinionPro subset, charset format 1. "field" alone draws CID 71,
        // which sits inside the range 68-72; the charset must split it.
        AssertDeleted(Corpus("issue15753.pdf"), "field", "NYFOBS+MinionPro-Regular", removed: [71], hasCidSet: true);
    }

    [Fact]
    public void Format0Charset_SixPages_AndCidSetEdited()
    {
        // bug1708041: "Go to the last page" / "Last page". L, l and s are drawn only
        // by "last" ("Page" itself is PDF syntax the byte scan would find). The
        // other subset the word uses, ENVPIP, has an FDSelect in format 0.
        AssertDeleted(Corpus("bug1708041.pdf"), "last", "AZMREX+MinionPro-Regular", removed: [45, 77, 84], hasCidSet: true);
    }

    [Fact]
    public void Format0Charset_WithoutCidSet()
    {
        // issue17056: TeXGyreHeros subset whose CIDs are its glyph ids (1-21).
        AssertDeleted(Corpus("issue17056.pdf"), "Link", "QINLGY+TeXGyreHeros-Regular", removed: [3, 4, 5, 6], hasCidSet: false);
    }

    [Fact]
    public void MaximumProfile_AlsoDeletesTheGlyphs()
    {
        AssertDeleted(Corpus("issue15092.pdf"), "Value", "LNWVNC+MinionPro-Regular", removed: [55, 86], hasCidSet: true,
            options: RedactionOptions.Maximum with { DrawBox = false });
    }

    [Fact]
    public void TheOpenTypeRoute_StillRefusesInsteadOfDeleting()
    {
        // Inside an sfnt, hmtx and maxp share the CFF's glyph ids, so deleting a
        // glyph would shift every later glyph's metrics: that route keeps the
        // refusal. Same real program, both entry points.
        byte[] cff;
        using (var doc = PdfDocument.Open(Corpus("issue17056.pdf")))
            cff = ProgramStream(doc, "QINLGY+TeXGyreHeros-Regular").DecodedData.ToArray();
        var cidToGid = Excise.Core.Fonts.CffGlyphEditor.CidToGid(cff)!;
        var drawn = cidToGid.Keys.ToHashSet();
        var remove = new HashSet<int> { cidToGid[3], cidToGid[4] };

        Excise.Core.Fonts.CffGlyphEditor.BlankGlyphs(cff, remove, drawn, out var refusal).Should().BeNull();
        refusal.Should().Contain("lists the drawn CIDs only");

        var deleted = Excise.Core.Fonts.CffGlyphEditor.BlankOrDeleteGlyphs(cff, remove, drawn, out var removedCids, out refusal);
        refusal.Should().BeNull();
        deleted.Should().NotBeNull();
        removedCids.Should().BeEquivalentTo(new[] { 3, 4 });
        Excise.Core.Fonts.CffGlyphEditor.CidToGid(deleted!)!.Keys.Should().NotContain([3, 4]);
    }

    private void AssertDeleted(string source, string term, string fontName, int[] removed, bool hasCidSet, RedactionOptions? options = null)
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        OracleTools.Require(PdftocairoReferenceRenderer.IsAvailable, "pdftocairo not installed");
        OracleTools.Require(GhostscriptReferenceRenderer.IsAvailable, "Ghostscript not installed");
        OracleTools.Require(PdfBoxReferenceRenderer.IsAvailable, "PDFBox not installed");

        var before = File.ReadAllBytes(source);
        var beforePath = Write(before);
        // The redaction matches case-insensitively, and so do these checks.
        MutoolTextExtractor.ExtractAllPages(beforePath, PageCount(beforePath))!.Any(p => p.Contains(term, StringComparison.OrdinalIgnoreCase))
            .Should().BeTrue("anti-vacuity: MuPDF reads the term before the redaction");
        var charsetBefore = Charset(beforePath, fontName);
        charsetBefore.Should().Contain(removed, "anti-vacuity: the subset lists the CIDs the term draws");
        var kept = charsetBefore.Except(removed).ToList();
        if (hasCidSet) CidSet(beforePath, fontName).Should().Contain(removed, "anti-vacuity: /CIDSet lists them too");
        else Descriptor(beforePath, fontName).Should().NotContain("/CIDSet");

        var probeCids = removed.Concat(kept).ToArray();
        double[] inkBefore;
        using (var bmp = MutoolReferenceRenderer.RenderPage(Write(WithProbePage(before, fontName, probeCids)), PageCount(beforePath) + 1, Dpi))
            inkBefore = probeCids.Select((_, i) => InkFractionIn(bmp!, ProbeBox(i))).ToArray();
        for (var i = 0; i < removed.Length; i++)
            inkBefore[i].Should().BeGreaterThan(0.002, $"control: MuPDF draws CID {removed[i]} before the redaction");
        inkBefore.Skip(removed.Length).Count(ink => ink > 0.002).Should().BeGreaterThanOrEqualTo(3, "control: kept CIDs with outlines to compare");

        byte[] after;
        var renderer = new SkiaRenderer();
        var inApp = new List<SKBitmap>();
        using (var doc = PdfDocument.Open(before))
        {
            // Draw every page first, so whatever excise caches about the font is warm.
            for (var page = 1; page <= doc.Pages.Count; page++) renderer.RenderPage(doc.GetPage(page)).Dispose();
            var report = doc.RedactText(term, options ?? RedactionOptions.Default with { DrawBox = false });
            report.VerifiedRemovals.Should().BeGreaterThan(0, "the term must be matched and removed");
            report.Carriers.Where(c => c.Carrier.StartsWith("font ", StringComparison.Ordinal)).Should().BeEmpty(
                "the CFF program is edited, not reported");
            for (var page = 1; page <= doc.Pages.Count; page++) inApp.Add(renderer.RenderPage(doc.GetPage(page)));
            after = doc.SaveToBytes();
        }
        var afterPath = Write(after);

        // The open document draws as the saved file does: no cache keeps the
        // glyph ids the edit moved (the app shows the page before it saves).
        using (var reopened = PdfDocument.Open(after))
            for (var page = 1; page <= inApp.Count; page++)
                AssertSamePixels(inApp[page - 1], new SkiaRenderer().RenderPage(reopened.GetPage(page)), $"excise page {page}, open vs saved");

        SavedPdfLeakScanner.FindTerm(after, term).Should().BeEmpty();
        MutoolTextExtractor.ExtractAllPages(afterPath, PageCount(afterPath))!.Should().NotContain(p => p.Contains(term, StringComparison.OrdinalIgnoreCase));
        QpdfReferenceTool.Check(afterPath)!.Value.Success.Should().BeTrue("qpdf must accept the saved file");

        var charsetAfter = Charset(afterPath, fontName);
        charsetAfter.Should().NotContain(removed, "the charset no longer names the removed CIDs");
        charsetAfter.Should().Equal(kept, "every other CID stays, in order");
        if (hasCidSet)
        {
            var cidSet = CidSet(afterPath, fontName);
            cidSet.Should().NotContain(removed, "/CIDSet no longer lists them");
            cidSet.Should().Contain(kept);
        }

        // MuPDF draws a removed CID as it draws a CID the font never had.
        const int absent = 60000;
        var probe = Write(WithProbePage(after, fontName, probeCids.Append(absent).ToArray()));
        using (var bmp = MutoolReferenceRenderer.RenderPage(probe, PageCount(afterPath) + 1, Dpi))
        {
            var notdef = InkFractionIn(bmp!, ProbeBox(probeCids.Length));
            for (var i = 0; i < removed.Length; i++)
                InkFractionIn(bmp!, ProbeBox(i)).Should().BeApproximately(notdef, 0.0005, $"MuPDF draws no outline for CID {removed[i]}");
            for (var i = removed.Length; i < probeCids.Length; i++)
                InkFractionIn(bmp!, ProbeBox(i)).Should().Be(inkBefore[i], $"MuPDF draws the kept CID {probeCids[i]} as before");
        }

        // The edit moves no kept glyph: with the original program put back, both
        // renderers draw every page of the saved file pixel for pixel the same.
        var control = Write(WithOriginalPrograms(after, before));
        for (var page = 1; page <= PageCount(afterPath); page++)
        {
            AssertSamePixels(MutoolReferenceRenderer.RenderPage(afterPath, page, 100), MutoolReferenceRenderer.RenderPage(control, page, 100), $"MuPDF page {page}");
            AssertSamePixels(PdftocairoReferenceRenderer.RenderPage(afterPath, page, 100), PdftocairoReferenceRenderer.RenderPage(control, page, 100), $"Poppler page {page}");
            AssertSamePixels(GhostscriptReferenceRenderer.RenderPage(afterPath, page, 100), GhostscriptReferenceRenderer.RenderPage(control, page, 100), $"Ghostscript page {page}");
            // PDFBox reads CFF with its own Java parser (FontBox), not FreeType.
            AssertSamePixels(PdfBoxReferenceRenderer.RenderPage(afterPath, page, 100), PdfBoxReferenceRenderer.RenderPage(control, page, 100), $"PDFBox page {page}");
        }
    }

    // ---- fixture and readers -------------------------------------------------------

    private static string Corpus(string file)
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "pdfjs", file);
        Assert.SkipWhen(path == null, $"gitignored pdfjs corpus not present (test-pdfs/pdfjs/{file})."); // [requires: corpus:pdfjs]
        return path!;
    }

    private static int PageCount(string path) => QpdfReferenceTool.PageCount(path)!.Value;

    private static void AssertSamePixels(SKBitmap? a, SKBitmap? b, string what)
    {
        using (a) using (b)
        {
            a.Should().NotBeNull(what);
            b.Should().NotBeNull(what);
            b!.Width.Should().Be(a!.Width, what);
            b.Height.Should().Be(a.Height, what);
            var changed = 0;
            for (var y = 0; y < a.Height; y++)
                for (var x = 0; x < a.Width; x++)
                    if (a.GetPixel(x, y) != b.GetPixel(x, y)) changed++;
            changed.Should().Be(0, $"{what}: the edited program draws every kept glyph as the original does");
        }
    }

    private static PdfRectangle ProbeBox(int i) => new(20 + 40 * (i % 14), 700 - 60 * (i / 14), 20 + 40 * (i % 14) + 36, 740 - 60 * (i / 14));

    /// <summary>The descendant CIDFont whose descriptor is <paramref name="fontName"/>, and its Type0 parent.</summary>
    private static (PdfDictionary Type0, PdfObject Descendant) FontOf(PdfDocument doc, string fontName)
    {
        for (var n = 1; n <= doc.Pages.Count; n++)
            foreach (var (_, font) in doc.GetPage(n).GetFonts())
            {
                if (font.GetDirectNameOrNull("Subtype") != "Type0") continue;
                var descendants = doc.Resolve(font.GetOptional("DescendantFonts")!) as PdfArray;
                var cidFont = doc.Resolve(descendants![0]) as PdfDictionary;
                var descriptor = doc.Resolve(cidFont!.GetOptional("FontDescriptor")!) as PdfDictionary;
                if (descriptor!.GetDirectNameOrNull("FontName") == fontName) return (font, descendants[0]);
            }
        throw new InvalidOperationException($"no Type0 font over {fontName}");
    }

    /// <summary>A last page that draws each CID through the font's own descendant (Identity-H: the code is the CID).</summary>
    private static byte[] WithProbePage(byte[] bytes, string fontName, int[] cids)
    {
        using var doc = PdfDocument.Open(bytes);
        var (type0, descendant) = FontOf(doc, fontName);
        var probe = new PdfDictionary();
        probe.SetName("Type", "Font");
        probe.SetName("Subtype", "Type0");
        probe.SetName("BaseFont", type0.GetDirectNameOrNull("BaseFont")!);
        probe.SetName("Encoding", "Identity-H");
        probe.Set("DescendantFonts", new PdfArray { descendant });

        var content = new StringBuilder();
        for (var i = 0; i < cids.Length; i++)
        {
            var box = ProbeBox(i);
            content.Append(System.FormattableString.Invariant($"BT /P 36 Tf {box.Left + 2} {box.Bottom + 8} Td <{cids[i]:X4}> Tj ET\n"));
        }
        var page = doc.Pages.AddBlank(612, 792);
        var fonts = new PdfDictionary();
        fonts.Set("P", doc.AddIndirectObject(probe));
        var resources = new PdfDictionary();
        resources.Set("Font", fonts);
        page.Dictionary.Set("Resources", resources);
        page.Dictionary.Set("Contents", doc.AddIndirectObject(new PdfStream(Encoding.ASCII.GetBytes(content.ToString()))));
        return doc.SaveToBytes();
    }

    /// <summary><paramref name="redacted"/> with every CID font's /FontFile3 put back to what it is in <paramref name="original"/>, by font name.</summary>
    private static byte[] WithOriginalPrograms(byte[] redacted, byte[] original)
    {
        var programs = new Dictionary<string, byte[]>();
        using (var src = PdfDocument.Open(original))
            foreach (var name in CidFontNames(src))
                programs[name] = ProgramStream(src, name).DecodedData.ToArray();
        using var doc = PdfDocument.Open(redacted);
        foreach (var name in CidFontNames(doc))
        {
            var stream = ProgramStream(doc, name);
            stream.DecodedData = programs[name];
            if (stream.ObjectNumber is { } n) doc.ReplaceIndirectObject(n, stream);
        }
        return doc.SaveToBytes();
    }

    /// <summary>The descriptor names of the CID fonts with a /FontFile3 program that the pages use.</summary>
    private static HashSet<string> CidFontNames(PdfDocument doc)
    {
        var names = new HashSet<string>();
        for (var n = 1; n <= doc.Pages.Count; n++)
            foreach (var (_, font) in doc.GetPage(n).GetFonts())
            {
                if (font.GetDirectNameOrNull("Subtype") != "Type0") continue;
                var cidFont = doc.Resolve(((PdfArray)doc.Resolve(font.GetOptional("DescendantFonts")!))[0]) as PdfDictionary;
                if (doc.Resolve(cidFont!.GetOptional("FontDescriptor")!) is PdfDictionary descriptor
                    && descriptor.ContainsKey("FontFile3"))
                    names.Add(descriptor.GetDirectNameOrNull("FontName")!);
            }
        return names;
    }

    private static PdfStream ProgramStream(PdfDocument doc, string fontName)
    {
        var (_, descendant) = FontOf(doc, fontName);
        var cidFont = (PdfDictionary)doc.Resolve(descendant);
        var descriptor = (PdfDictionary)doc.Resolve(cidFont.GetOptional("FontDescriptor")!);
        var stream = (PdfStream)doc.Resolve(descriptor.GetOptional("FontFile3")!);
        stream.TryEnsureDecoded().Should().BeTrue();
        return stream;
    }

    /// <summary>The charset's CIDs for glyphs 1.., read from the program qpdf decodes (CFF, Technical Note #5176 §13).</summary>
    private List<int> Charset(string path, string fontName)
    {
        var cff = DecodedStream(path, fontName, "FontFile3");
        var pos = (int)cff[2];
        Index(cff, ref pos); // Name
        var tops = Index(cff, ref pos);
        var (topStart, topLength) = tops[0];
        var top = TopDict(cff, topStart, topStart + topLength);
        top.Should().ContainKey(1230, "the program is CID-keyed (ROS)");
        var csPos = top[17];
        var glyphs = Index(cff, ref csPos).Count;
        var p = top[15];
        int format = cff[p++];
        var cids = new List<int>();
        while (cids.Count < glyphs - 1)
        {
            var first = (cff[p] << 8) | cff[p + 1];
            if (format == 0) { cids.Add(first); p += 2; continue; }
            var left = format == 1 ? cff[p + 2] : (cff[p + 2] << 8) | cff[p + 3];
            p += format == 1 ? 3 : 4;
            for (var k = 0; k <= left; k++) cids.Add(first + k);
        }
        return cids;
    }

    private static List<(int Start, int Length)> Index(byte[] d, ref int pos)
    {
        var at = pos;
        var count = (d[at] << 8) | d[at + 1];
        if (count == 0) { pos += 2; return new(); }
        int offSize = d[at + 2];
        int Off(int i) { var v = 0; for (var k = 0; k < offSize; k++) v = (v << 8) | d[at + 3 + i * offSize + k]; return v; }
        var data = at + 2 + (count + 1) * offSize;
        var items = Enumerable.Range(0, count).Select(i => (data + Off(i), Off(i + 1) - Off(i))).ToList();
        pos = data + Off(count);
        return items;
    }

    /// <summary>The integer first operand of each Top DICT operator.</summary>
    private static Dictionary<int, int> TopDict(byte[] d, int start, int end)
    {
        var ops = new Dictionary<int, int>();
        var operands = new List<int>();
        for (var i = start; i < end;)
        {
            int b = d[i];
            if (b <= 21) { ops[b == 12 ? 1200 + d[i + 1] : b] = operands.FirstOrDefault(); operands.Clear(); i += b == 12 ? 2 : 1; }
            else if (b == 28) { operands.Add((short)((d[i + 1] << 8) | d[i + 2])); i += 3; }
            else if (b == 29) { operands.Add((d[i + 1] << 24) | (d[i + 2] << 16) | (d[i + 3] << 8) | d[i + 4]); i += 5; }
            else if (b == 30) { i++; while ((d[i] & 0xF) != 0xF && (d[i] >> 4) != 0xF) i++; i++; operands.Add(0); }
            else if (b <= 246) { operands.Add(b - 139); i++; }
            else if (b <= 250) { operands.Add((b - 247) * 256 + d[i + 1] + 108); i += 2; }
            else { operands.Add(-(b - 251) * 256 - d[i + 1] - 108); i += 2; }
        }
        return ops;
    }

    /// <summary>The CIDs whose bit is set in the descriptor's /CIDSet (§9.8.2), read through qpdf.</summary>
    private HashSet<int> CidSet(string path, string fontName)
    {
        var bits = DecodedStream(path, fontName, "CIDSet");
        var set = new HashSet<int>();
        for (var i = 0; i < bits.Length * 8; i++)
            if ((bits[i / 8] & (0x80 >> (i % 8))) != 0) set.Add(i);
        return set;
    }

    private byte[] DecodedStream(string path, string fontName, string key)
    {
        // QDF renumbers objects, so the stream is read back from the dump itself.
        var dump = QpdfReferenceTool.DecodedObjectDump(path)!;
        var dumpPath = Write(dump);
        var m = Regex.Match(DescriptorIn(Encoding.Latin1.GetString(dump), fontName), @"/" + key + @"\s+(\d+)\s+0\s+R");
        m.Success.Should().BeTrue($"the {fontName} descriptor names its /{key}");
        var stream = QpdfReferenceTool.FilteredStreamData(dumpPath, int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        stream.Status.Should().Be(QpdfStreamDataStatus.Ok);
        return stream.Bytes;
    }

    private string Descriptor(string path, string fontName) =>
        DescriptorIn(Encoding.Latin1.GetString(QpdfReferenceTool.DecodedObjectDump(path)!), fontName);

    private static string DescriptorIn(string dump, string fontName)
    {
        var objects = Regex.Matches(dump, @"(?m)^\d+ 0 obj\r?\n").Select(m =>
        {
            var end = dump.IndexOf("endobj", m.Index + m.Length, StringComparison.Ordinal);
            var stream = dump.IndexOf("\nstream", m.Index + m.Length, StringComparison.Ordinal);
            if (stream >= 0 && stream < end) end = stream;
            return dump[(m.Index + m.Length)..end];
        });
        var matches = objects.Where(o => Regex.IsMatch(o, @"/Type\s*/FontDescriptor")
            && Regex.IsMatch(o, @"/FontName\s*/" + Regex.Escape(fontName) + @"\b")).ToList();
        matches.Should().NotBeEmpty($"the dump has a {fontName} descriptor");
        return matches[0];
    }

    private string Write(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-2167-cff-{Guid.NewGuid():N}.pdf");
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
