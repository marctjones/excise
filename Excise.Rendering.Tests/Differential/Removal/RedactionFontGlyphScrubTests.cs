using Excise.Content.Text;
using Excise.Content.Text.Search;
using Excise.Core.Document;
using Excise.Drawing;
using Excise.Fonts;
using Excise.Objects.Primitives;
using Excise.Redaction.Glyphs;
using Excise.Redaction;
using Excise.TestSupport;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Removal;

/// <summary>
/// #1920, the edges of the font edit that <see cref="RedactionFontSubsetCarrierTests"/>
/// does not reach: a character still drawn elsewhere, a form field value, a
/// font the edit refuses, sequential redactions across a save, an eviction of
/// every object before the save, and an encrypted document. The font carriers
/// are read through qpdf and the test-side readers of <see cref="FontCarrierProbe"/>;
/// what stays is checked with mutool.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class RedactionFontGlyphScrubTests : IDisposable
{
    private const string Term = "Жуков";
    private readonly ITestOutputHelper _out;
    private readonly List<string> _temp = new();

    public RedactionFontGlyphScrubTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void ACharacterDrawnOnAnotherPage_KeepsItsGlyphAndMapping()
    {
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var before = ExciseDoc(new[] { "Invoice approved by the finance office.", "Signed: " + Term }, new[] { "Жук" });
        var beforePath = Save(before);

        var afterPath = Save(Redact(before, Term));

        Measure(afterPath, "Жук").Should().OnlyContain(c => c.ToUnicodeCodes.Count > 0 && c.NonEmptyOutlineGids.Count > 0 && c.InWidths,
            "Ж, у and к are still drawn on page 2: they keep their outline, /ToUnicode entry and width");
        Measure(afterPath, "ов").Should().OnlyContain(c => c.ToUnicodeCodes.Count == 0 && c.NonEmptyOutlineGids.Count == 0,
            "о and в are drawn nowhere any more");
        MutoolTextExtractor.ExtractPage(afterPath, 2)!.Should().Contain("Жук");
        SamePixels(MutoolReferenceRenderer.RenderPage(beforePath, 2, 110), MutoolReferenceRenderer.RenderPage(afterPath, 2, 110))
            .Should().Be(0, "page 2 is untouched and must render exactly as before");
    }

    [Fact]
    public void AFieldValueUsingTheFont_KeepsItsCharacters()
    {
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        var before = WithTextField(ExciseDoc(new[] { "Invoice approved by the finance office.", "Signed: " + Term }), "ов");

        var afterPath = Save(Redact(before, Term));

        Measure(afterPath, "ов").Should().OnlyContain(c => c.ToUnicodeCodes.Count > 0 && c.NonEmptyOutlineGids.Count > 0,
            "a viewer regenerating the field's appearance draws its value with the /DA font, so о and в stay");
        Measure(afterPath, "Жук").Should().OnlyContain(c => c.ToUnicodeCodes.Count == 0 && c.NonEmptyOutlineGids.Count == 0,
            "Ж, у and к are in no field value and drawn nowhere any more");
    }

    [Fact]
    public void AFontTheEditCannotHandle_IsReportedAndLeftUnedited()
    {
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        var before = WithUnknownCidToGidMap(ExciseDoc(new[] { "Invoice approved by the finance office.", "Signed: " + Term }));
        byte[] after;
        using (var doc = PdfDocument.Open(before))
        {
            var report = doc.RedactText(Term, RedactionOptions.Default with { DrawBox = false });
            report.VerifiedRemovals.Should().BeGreaterThan(0);
            report.Carriers.Should().ContainSingle(c => c.Carrier.StartsWith("font ", StringComparison.Ordinal))
                .Which.RefusedReason.Should().Contain("/CIDToGIDMap is /Custom");
            report.IsCleanSuccess.Should().BeFalse("a font that still holds the removed characters is not a clean result");
            report.ToString().Should().Contain("NOT scrubbed");
            after = doc.SaveToBytes();
        }

        var beforeFonts = FontStreams(before);
        var afterFonts = FontStreams(after);
        afterFonts.Should().BeEquivalentTo(beforeFonts, "a refused font is not half-edited: program and /ToUnicode stay byte for byte");
        Measure(Save(AsIdentity(after)), Term).Should().OnlyContain(c => c.ToUnicodeCodes.Count > 0,
            "anti-vacuity: the reported font really still maps the term");
    }

    /// <summary>#2167: a /CIDToGIDMap that lists the drawn CIDs loses the removed ones and keeps the rest.</summary>
    [Fact]
    public void ACidToGidMapStream_LosesTheRemovedCharactersOnly()
    {
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        const string kept = "Invoice approved by the finance office.";
        var before = WithCidToGidMapStream(ExciseDoc(new[] { kept, "Signed: " + Term }, new[] { kept }));
        var mapBefore = CidToGidMap(before);
        mapBefore.Should().NotBeEmpty("anti-vacuity: the map lists the drawn CIDs");

        var after = Redact(before, Term);

        var mapAfter = CidToGidMap(after);
        mapAfter.Count.Should().Be(mapBefore.Count - Term.Distinct().Count(), "only the removed characters' entries go");
        mapAfter.Should().BeSubsetOf(mapBefore, "a kept CID keeps its glyph");
        var beforePath = Save(before);
        var afterPath = Save(after);
        Measure(afterPath, Term).Should().OnlyContain(c => c.ToUnicodeCodes.Count == 0 && c.NonEmptyOutlineGids.Count == 0);
        SamePixels(MutoolReferenceRenderer.RenderPage(beforePath, 2, 110), MutoolReferenceRenderer.RenderPage(afterPath, 2, 110))
            .Should().Be(0, "page 2 is untouched and must render exactly as before");
    }

    [Fact]
    public void SequentialRedactionsAcrossASave_EachRemoveWhatTheyStopDrawing()
    {
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        var before = ExciseDoc(new[] { "Invoice approved by the finance office.", "Signed: " + Term }, new[] { "Жук" });
        var traces = Measure(Save(before), Term).Where(c => c.ToUnicodeCodes.Count > 0).ToList();
        traces.Should().HaveCount(Term.Length);

        var first = Redact(before, Term);
        Measure(Save(first), "Жук").Should().OnlyContain(c => c.NonEmptyOutlineGids.Count > 0, "page 2 still draws them");

        var second = Redact(first, "Жук");
        var afterPath = Save(second);
        Measure(afterPath, Term).Should().OnlyContain(c => c.ToUnicodeCodes.Count == 0 && c.NonEmptyOutlineGids.Count == 0);
        FontCarrierProbe.Residue(afterPath, traces).Should().BeEmpty();
        MutoolTextExtractor.ExtractPage(afterPath, 1)!.Should().Contain("approved");
    }

    [Fact]
    public void TheEdit_SurvivesAnEvictionOfEveryObjectBeforeTheSave()
    {
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        var before = ExciseDoc(new[] { "Invoice approved by the finance office.", "Signed: " + Term });
        var traces = Measure(Save(before), Term).Where(c => c.ToUnicodeCodes.Count > 0).ToList();

        byte[] saved;
        using (var doc = PdfDocument.Open(before))
        {
            Render(doc);
            doc.RedactText(Term, RedactionOptions.Default with { DrawBox = false }).VerifiedRemovals.Should().BeGreaterThan(0);
            Render(doc);
            var evicted = doc.ComputeReachableObjects().Order().Count(n => doc.TryEvictFromCache(doc.GetObject(n)));
            _out.WriteLine($"evicted {evicted} objects");
            evicted.Should().BeGreaterThan(0, "the stress must evict something");
            saved = doc.SaveToBytes();
        }

        var path = Save(saved);
        Measure(path, Term).Should().OnlyContain(c => c.ToUnicodeCodes.Count == 0 && c.NonEmptyOutlineGids.Count == 0,
            "an eviction must not bring the original font back");
        FontCarrierProbe.Residue(path, traces).Should().BeEmpty();
    }

    [Fact]
    public void AnEncryptedDocument_IsEditedThroughItsDecryptionAndSavedEncrypted()
    {
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        const string user = "font-1920-user", owner = "font-1920-owner";
        var plainPath = Save(ExciseDoc(new[] { "Invoice approved by the finance office.", "Signed: " + Term }));
        var traces = Measure(plainPath, Term).Where(c => c.ToUnicodeCodes.Count > 0).ToList();
        var encryptedPath = TempPath();
        QpdfReferenceTool.EncryptR4(plainPath, encryptedPath, user, owner).Should().BeTrue("qpdf must encrypt the fixture");

        byte[] saved;
        using (var doc = PdfDocument.Open(File.ReadAllBytes(encryptedPath), new PdfOpenOptions { UserPassword = user }))
        {
            var report = doc.RedactText(Term, RedactionOptions.Default with { DrawBox = false });
            report.VerifiedRemovals.Should().BeGreaterThan(0);
            report.Carriers.Where(c => c.Carrier.StartsWith("font ", StringComparison.Ordinal)).Should().BeEmpty();
            saved = doc.SaveToBytes(doc.GetReEncryptionOptions(user));
        }

        var savedPath = Save(saved);
        QpdfReferenceTool.IsEncrypted(savedPath).Should().BeTrue("the redacted copy is saved encrypted as it was opened");
        var decrypted = TempPath();
        QpdfReferenceTool.Decrypt(savedPath, decrypted, user).Should().BeTrue("qpdf must decrypt the redacted file");
        Measure(decrypted, Term).Should().OnlyContain(c => c.ToUnicodeCodes.Count == 0 && c.NonEmptyOutlineGids.Count == 0);
        FontCarrierProbe.Residue(decrypted, traces).Should().BeEmpty();
    }

    /// <summary>
    /// #2066: an area redaction refuses the same font the same way, and the
    /// refusal reaches the redacted-copy safety report the GUI shows, because
    /// the GUI drops the engine's report.
    /// </summary>
    [Fact]
    public void AreaRedaction_AFontTheEditCannotHandle_IsReportedToTheSafetyReportAndLeftUnedited()
    {
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        var before = WithUnknownCidToGidMap(ExciseDoc(new[] { "Invoice approved by the finance office.", "Signed: " + Term }));
        byte[] after;
        using (var doc = PdfDocument.Open(before))
        {
            var report = doc.GetPage(1).RedactAreaWithReport(TermBox(doc, 1, Term), RedactionOptions.Default with { DrawBox = false });
            report.Carriers.Should().ContainSingle(c => c.Carrier.StartsWith("font ", StringComparison.Ordinal))
                .Which.RefusedReason.Should().Contain("/CIDToGIDMap is /Custom");
            report.IsCleanSuccess.Should().BeFalse("a font that still holds the removed characters is not a clean result");
            var safety = RedactedCopySafetyPolicy.Evaluate(doc, RedactedCopySafetyRequest.ForAreas(
                Array.Empty<RedactedCopySafetyArea>(), RedactionOptions.Default));
            safety.Warnings.Should().ContainSingle(w => w.StartsWith("Carrier font ", StringComparison.Ordinal))
                .Which.Should().Contain("/CIDToGIDMap is /Custom");
            after = doc.SaveToBytes();
        }

        FontStreams(after).Should().BeEquivalentTo(FontStreams(before),
            "a refused font is not half-edited: program and /ToUnicode stay byte for byte");
        Measure(Save(AsIdentity(after)), Term).Should().OnlyContain(c => c.ToUnicodeCodes.Count > 0,
            "anti-vacuity: the reported font really still maps the term");
    }

    /// <summary>
    /// #2066: the GUI's apply, a batch of area marks with one font edit at the
    /// end. A character the batch removes on one page and the next page still
    /// draws keeps its glyph; a later batch (marks added after the first apply)
    /// takes its own snapshot and removes what it stops drawing.
    /// </summary>
    [Fact]
    public void AreaBatch_OneFontEditPerBatch_ASecondBatchRemovesWhatItStopsDrawing()
    {
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        var before = ExciseDoc(new[] { "Invoice approved by the finance office.", "Signed: " + Term }, new[] { "Жук" });
        var traces = Measure(Save(before), Term).Where(c => c.ToUnicodeCodes.Count > 0).ToList();
        traces.Should().HaveCount(Term.Length);
        var options = RedactionOptions.Default with { DrawBox = false };

        byte[] first, second;
        using (var doc = PdfDocument.Open(before))
        {
            var batch = AreaRedactionBatch.Apply(doc, new[]
            {
                new AreaRedactionMark(doc.GetPage(1), TermBox(doc, 1, Term), IsTextSelection: false),
                new AreaRedactionMark(doc.GetPage(1), TermBox(doc, 1, "approved"), IsTextSelection: true),
            }, options);
            batch.FontRefusals.Should().BeEmpty();
            batch.Marks.Should().HaveCount(2);
            first = doc.SaveToBytes();

            var again = AreaRedactionBatch.Apply(doc, new[]
            {
                new AreaRedactionMark(doc.GetPage(2), TermBox(doc, 2, "Жук"), IsTextSelection: false),
            }, options);
            again.FontRefusals.Should().BeEmpty();
            second = doc.SaveToBytes();
        }

        var firstPath = Save(first);
        Measure(firstPath, "Жук").Should().OnlyContain(c => c.NonEmptyOutlineGids.Count > 0 && c.ToUnicodeCodes.Count > 0,
            "page 2 still draws Ж, у and к after the first batch");
        Measure(firstPath, "ов").Should().OnlyContain(c => c.ToUnicodeCodes.Count == 0 && c.NonEmptyOutlineGids.Count == 0,
            "о and в are drawn nowhere after the first batch");
        MutoolTextExtractor.ExtractPage(firstPath, 2)!.Should().Contain("Жук");

        var secondPath = Save(second);
        Measure(secondPath, Term).Should().OnlyContain(c => c.ToUnicodeCodes.Count == 0 && c.NonEmptyOutlineGids.Count == 0);
        FontCarrierProbe.Residue(secondPath, traces).Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(second, Term).Should().BeEmpty();
        MutoolTextExtractor.ExtractPage(secondPath, 1)!.Should().Contain("Invoice").And.NotContain("approved").And.NotContain(Term);
    }

    // ---- helpers ---------------------------------------------------------------

    /// <summary>The box around the one occurrence of <paramref name="text"/> on <paramref name="page"/>.</summary>
    private static PdfRectangle TermBox(PdfDocument doc, int page, string text)
    {
        var match = PageTermSearch.FindTextMatches(doc.GetPage(page).Letters, text, MatchRules.Literal);
        match.Should().ContainSingle($"anti-vacuity: '{text}' is drawn once on page {page}");
        return RedactionBoxes.BoundingBoxOf(match[0]);
    }

    private static IReadOnlyList<FontCarrierHit> Measure(string path, string chars) => FontCarrierProbe.Measure(path, chars);

    private static byte[] Redact(byte[] bytes, string term)
    {
        using var doc = PdfDocument.Open(bytes);
        var report = doc.RedactText(term, RedactionOptions.Default with { DrawBox = false });
        report.VerifiedRemovals.Should().BeGreaterThan(0, "the term must be matched and removed");
        report.Carriers.Where(c => c.Carrier.StartsWith("font ", StringComparison.Ordinal)).Should().BeEmpty();
        return doc.SaveToBytes();
    }

    /// <summary>Excise's writer, one subset Type0 / Identity-H DejaVu Sans font, one page per line list.</summary>
    private static byte[] ExciseDoc(params string[][] pages)
    {
        var font = TestRepoLayout.FindFile("Excise.Core.Tests", "Fixtures", "Fonts", "DejaVuSans.ttf");
        Assert.SkipWhen(font == null, TestRepoLayout.AbsenceReason(
            "DejaVu Sans fixture", "Excise.Core.Tests/Fixtures/Fonts/DejaVuSans.ttf"));
        var doc = PdfDocument.CreateNew();
        var pdfFont = PdfFont.FromTrueType(File.ReadAllBytes(font!), 18);
        foreach (var lines in pages)
        {
            var page = doc.Pages.AddBlank(612, 792);
            using var g = page.GetGraphics();
            var y = 100;
            foreach (var line in lines)
            {
                g.DrawString(line, pdfFont, PdfBrush.Black, 72, y);
                y += 40;
            }
        }
        return doc.SaveToBytes();
    }

    /// <summary>A text field (no widget) whose /DA names page 1's font and whose /V is <paramref name="value"/>.</summary>
    private static byte[] WithTextField(byte[] bytes, string value)
    {
        using var doc = PdfDocument.Open(bytes);
        var fonts = (PdfDictionary)doc.Resolve(doc.GetPage(1).Resources!.GetOptional("Font")!);
        var (name, fontRef) = fonts.Select(kv => (kv.Key.Value, kv.Value)).First();
        var utf16 = new byte[] { 0xFE, 0xFF }.Concat(Encoding.BigEndianUnicode.GetBytes(value)).ToArray();
        var field = new PdfDictionary();
        field.SetName("FT", "Tx");
        field.SetString("T", "witness");
        field.Set("V", new PdfString(utf16));
        field.SetString("DA", $"/{name} 12 Tf 0 g");
        var fieldRef = doc.AddIndirectObject(field);
        var dr = new PdfDictionary();
        var drFonts = new PdfDictionary();
        drFonts.Set(name, fontRef);
        dr.Set("Font", drFonts);
        var acroForm = new PdfDictionary();
        acroForm.Set("Fields", new PdfArray(fieldRef));
        acroForm.Set("DR", dr);
        doc.Catalog.Set("AcroForm", acroForm);
        return doc.SaveToBytes();
    }

    /// <summary>A /CIDToGIDMap name the specification does not define: the edit refuses the font.</summary>
    private static byte[] WithUnknownCidToGidMap(byte[] bytes) =>
        WithCidFont(bytes, (_, cidFont) => cidFont.SetName("CIDToGIDMap", "Custom"));

    /// <summary>The unknown map name put back to /Identity, which is what the qpdf probe can read.</summary>
    private static byte[] AsIdentity(byte[] bytes) =>
        WithCidFont(bytes, (_, cidFont) => cidFont.SetName("CIDToGIDMap", "Identity"));

    /// <summary>The descendant CIDFont's /CIDToGIDMap replaced by a stream that maps the CIDs the document draws to themselves.</summary>
    private static byte[] WithCidToGidMapStream(byte[] bytes) => WithCidFont(bytes, (doc, cidFont) =>
    {
        var drawn = Enumerable.Range(1, doc.PageCount).SelectMany(p => doc.GetPage(p).Letters)
            .Select(l => l.CharacterCode).ToHashSet();
        var map = new byte[2 * (drawn.Max() + 1)];
        foreach (var cid in drawn)
        {
            map[2 * cid] = (byte)(cid >> 8);
            map[2 * cid + 1] = (byte)cid;
        }
        cidFont.Set("CIDToGIDMap", doc.AddIndirectObject(new PdfStream(map)));
    });

    private static byte[] WithCidFont(byte[] bytes, Action<PdfDocument, PdfDictionary> change)
    {
        using var doc = PdfDocument.Open(bytes);
        var cidFont = CidFontOf(doc);
        change(doc, cidFont);
        doc.ReplaceIndirectObject(cidFont.ObjectNumber!.Value, cidFont);
        return doc.SaveToBytes();
    }

    private static PdfDictionary CidFontOf(PdfDocument doc)
    {
        var fonts = (PdfDictionary)doc.Resolve(doc.GetPage(1).Resources!.GetOptional("Font")!);
        var type0 = (PdfDictionary)doc.Resolve(fonts.Values.First());
        return (PdfDictionary)doc.Resolve(((PdfArray)doc.Resolve(type0.GetOptional("DescendantFonts")!))[0]);
    }

    /// <summary>The non-zero entries of the font's /CIDToGIDMap stream.</summary>
    private static Dictionary<int, int> CidToGidMap(byte[] bytes)
    {
        using var doc = PdfDocument.Open(bytes);
        var data = ((PdfStream)doc.Resolve(CidFontOf(doc).GetOptional("CIDToGIDMap")!)).DecodedData;
        return Enumerable.Range(0, data.Length / 2).Select(c => (Cid: c, Gid: (data[2 * c] << 8) | data[2 * c + 1]))
            .Where(e => e.Gid != 0).ToDictionary(e => e.Cid, e => e.Gid);
    }

    /// <summary>Every font program and /ToUnicode stream, decoded, keyed by BaseFont and role.</summary>
    private static Dictionary<string, string> FontStreams(byte[] bytes)
    {
        using var doc = PdfDocument.Open(bytes);
        var result = new Dictionary<string, string>();
        var fonts = (PdfDictionary)doc.Resolve(doc.GetPage(1).Resources!.GetOptional("Font")!);
        foreach (var value in fonts.Values)
        {
            var font = (PdfDictionary)doc.Resolve(value);
            var name = font.GetDirectNameOrNull("BaseFont")!;
            if (doc.Resolve(font.GetOptional("ToUnicode") ?? PdfNull.Instance) is PdfStream tu)
                result[name + " ToUnicode"] = Convert.ToHexString(tu.DecodedData);
            var cidFont = (PdfDictionary)doc.Resolve(((PdfArray)doc.Resolve(font.GetOptional("DescendantFonts")!))[0]);
            var fd = (PdfDictionary)doc.Resolve(cidFont.GetOptional("FontDescriptor")!);
            result[name + " FontFile2"] = Convert.ToHexString(((PdfStream)doc.Resolve(fd.GetOptional("FontFile2")!)).DecodedData);
            result[name + " W"] = doc.Resolve(cidFont.GetOptional("W") ?? PdfNull.Instance).ToString() ?? "";
        }
        return result;
    }

    private static void Render(PdfDocument doc)
    {
        for (var p = 1; p <= doc.PageCount; p++)
            using (new SkiaRenderer().RenderPage(doc.GetPage(p), new RenderOptions { Dpi = 36 })) { }
    }

    private static int SamePixels(SkiaSharp.SKBitmap? x, SkiaSharp.SKBitmap? y)
    {
        using (x)
        using (y)
        {
            x.Should().NotBeNull();
            y.Should().NotBeNull();
            if (x!.Width != y!.Width || x.Height != y.Height) return int.MaxValue;
            var differing = 0;
            for (var row = 0; row < x.Height; row++)
                for (var col = 0; col < x.Width; col++)
                    if (x.GetPixel(col, row) != y.GetPixel(col, row)) differing++;
            return differing;
        }
    }

    private string TempPath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"font-scrub-{Guid.NewGuid():N}.pdf");
        _temp.Add(path);
        return path;
    }

    private string Save(byte[] bytes)
    {
        var path = TempPath();
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public void Dispose()
    {
        foreach (var p in _temp)
            try { File.Delete(p); } catch (IOException) { }
    }
}
