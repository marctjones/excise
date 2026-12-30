using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using System.Text;
using System.Threading.Tasks;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Fonts;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;
using Excise.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Parsing;

/// <summary>
/// Regression inputs from coverage-guided fuzzing (Excise.Fuzz, #2117, #2121). Each test
/// names the target that found it and its issue. Inputs are libFuzzer-minimised bytes, or a
/// hand-built document of the same shape where the raw input was too large to inline.
/// </summary>
public class FuzzRegressionTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(30);

    /// <summary>
    /// parser target, #2298: an /Encrypt dictionary with no /P (819 bytes, minimised).
    /// Threw a raw KeyNotFoundException from PdfStandardSecurityHandler.Build.
    /// </summary>
    [Fact]
    public async Task EncryptWithoutPermissions_OpensOrRefusesWithTypedException()
    {
        var pdf = Convert.FromBase64String(
            "JVBERi0xLjcKJeLjz9MKMiAwIG9iaiAKPDwKL1BhZ2VzMDAwMCBuIAowMDAwMDAwNDYxIDAwMDAwIG4gCnRyYWlsZXIKCjw8" +
            "Ci9FbmNyeXB0IDYgMCBSCi9Sb290IDEgMCBSCi9TaXplIDcKL0lEIFs8ZGMyZWJjZjRhNGVhN2JmOWIxMDgwNGNhNjRhMTgx" +
            "NTI+PGUyNzcxZGZhNGRhOTJkODcyOGVlYjJmZTliPAovS2lkcyBbMyAwIFJdCi9UeXBlIC9QYWdlcwovQ291bnQgMQo+Pgpl" +
            "bmRvYmogCjMgMCBvYmogCjw8Ci9QYXJlbnQgMiAwIFIKL1Jlc291Rm9udAo+PgplbmRvYmogCjUgMCBvYmogCjwvRm9udEZp" +
            "bGUgNTMKPj4Kc3RyZWFtCmCz32DdKd/WdASK88nxuUqJj+zLu1s1rmlErXeAOC7EbvnrpjrAylM3S4iOaZ4/h4Q/KxQyCmVu" +
            "ZHN0cmVhbSAKZW5kb2JqIAo2IDAgb2JqIAo8PAovUiAzCi8xUCAtMzkwNAovTyAoutrR6GRCaZQnEW0+XVJxvICieBT8XoD4" +
            "Fe/u+Dk1TF8pCi9GaWx0ZXIgL1N0YW5kYXJkCi9MZW5ndGggMTI4Ci9WIDIKL1UgKLjxL4rD+ic9H9wwTpbIuw8AAAAAAAAA" +
            "AAAAAAAAAAAAKQo+PgplbmRvYmogeHJlZgowIDcKMDAwMDAwMDAwMCA2NTUzNSBmIAowMDAwMDAwMDE1IDAwMDAwIG4gCjAw" +
            "MDAwMDAwNjYgMDAwMDAgbiAKMDAwMDAwMDEyNSAwMDAwMCBuIAowMDAwMDAwMjU0IDAwMDAwIG4gCjAwMDAwMDAzNTUgMDAw" +
            "MDAgbiAKMDAwMDAwMDQ2MSAwMDAwMCBuIAp0cmFpbGVyCgo8PAovRW5jcnlwdCA2IDAgUgovUm9vdCAxIDAgUgovU2l6ZSA3" +
            "Ci9JRCBbPGRjMmViY2Y0YTRlYTdiZjliMTA4MDRjYTY0YTE4MTUyPjxlMjc3MWRmYTRkYTkyZDg3MjhlZWIyZmU5YmUxMWRl" +
            "Mz5dCj4+CnN0YXJ0eHJlZgo2MDgKJSVFT0YK");

        await AdversarialInputContract.WithinBudget("#2298", Budget, () =>
        {
            try
            {
                using var doc = PdfDocument.Open(pdf);
                _ = doc.PageCount;
            }
            catch (Exception ex)
            {
                AdversarialInputContract.AssertGraceful(ex, "#2298 missing /P", pdf);
            }
        });
    }

    /// <summary>
    /// text target, #2299: a simple font whose /Widths entry for the shown code is a name.
    /// ContentStreamWalker.GetCharWidth threw a raw InvalidCastException. A non-numeric entry
    /// now gets /MissingWidth (§9.2.4), and an indirect-reference entry, which is legal,
    /// is resolved.
    /// </summary>
    [Fact]
    public async Task WidthsEntryNotANumber_AdvancesByMissingWidth()
    {
        // A: /NotANumber -> /MissingWidth 250. B: 7 0 R -> 500. C: 600 (control). 12 pt.
        var pdf = OnePageDocument(
            "BT /F1 12 Tf 72 720 Td (ABC) Tj ET",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /FirstChar 65 /LastChar 67 " +
                "/Widths [/NotANumber 7 0 R 600] /FontDescriptor 6 0 R >>",
            "<< /Type /FontDescriptor /FontName /Helvetica /Flags 32 /MissingWidth 250 >>",
            "500");

        IReadOnlyList<Excise.Content.Text.Letter>? letters = null;
        await AdversarialInputContract.WithinBudget("#2299", Budget, () =>
        {
            using var doc = PdfDocument.Open(pdf);
            letters = new TextExtractor(doc.GetPage(1)).ExtractLetters();
        });

        var shown = letters!;
        shown.Select(l => l.Value).Should().Equal("A", "B", "C");
        (shown[1].StartX - shown[0].StartX).Should().BeApproximately(250 / 1000.0 * 12, 1e-6);
        (shown[2].StartX - shown[1].StartX).Should().BeApproximately(500 / 1000.0 * 12, 1e-6);
    }

    /// <summary>
    /// text target, #2300: an embedded encoding CMap whose many wide cidranges each expanded
    /// up to the per-range cap, with no cap on the total. The fuzz input (libharu's
    /// Modern-UTF8-H with one byte changed) cost 3.6 to 8 s per parse. Past
    /// <see cref="CidCMap"/>'s total budget the CMap is refused, never truncated, and the
    /// caller treats it as unreadable (#659). Here: 1,000 copies of the widest range the
    /// per-range cap allows, about 65 million writes before the fix.
    /// The refusal is the check. The time budget only bounds the unfixed case: refusing still
    /// costs the ~1 million writes under the budget, 0.6 to 1 s in Debug alone and over 2 s
    /// in the loaded push gate, while the unfixed parse takes about 40 s.
    /// </summary>
    [Fact]
    public async Task CMapWithManyWideRanges_IsRefusedWithinBudget()
    {
        var bytes = CMapWithFullTwoByteRanges(1000);

        await AdversarialInputContract.WithinBudget("#2300", TimeSpan.FromSeconds(15), () =>
        {
            var act = () => CidCMap.Parse(bytes);
            act.Should().Throw<Excise.Objects.Parsing.PdfParseException>().WithMessage("*#2300*");
        });
    }

    /// <summary>
    /// The #2300 budget is 16 full 2-byte ranges: a CMap at exactly the budget still parses,
    /// one range more is refused. Real CMaps are far below it (the largest predefined one
    /// expands to about 29,000 codes; libharu's UTF-8 and UTF-16 CMaps to about 65,000).
    /// </summary>
    [Fact]
    public void CMapBudget_AllowsSixteenFullRanges_RefusesSeventeen()
    {
        CidCMap.Parse(CMapWithFullTwoByteRanges(16)).Mapping.Should().HaveCount(65536);

        var act = () => CidCMap.Parse(CMapWithFullTwoByteRanges(17));
        act.Should().Throw<Excise.Objects.Parsing.PdfParseException>();
    }

    /// <summary>
    /// redact target, from pdfjs/issue20516.pdf as it ships: the table marks unused object
    /// numbers in use at offset 0, where another object starts. Each reference to one resolved
    /// to a second copy of that object, here the page content, and the copy kept the text a
    /// redaction removed from the original.
    /// </summary>
    [Fact]
    public void XrefEntryPointingAtAnotherObject_IsUndefined_NotACopyThatOutlivesRedaction()
    {
        const string content = "BT /F1 12 Tf 72 700 Td (SECRETWORD stays private) Tj ET";
        var pdf = Document(rootObject: 2, danglingObject: true,
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Catalog /Pages 3 0 R /StructTreeRoot 6 0 R >>",
            "<< /Type /Pages /Kids [4 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 3 0 R /MediaBox [0 0 612 792] /Contents 1 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /StructTreeRoot /IDTree 7 0 R >>");

        using var doc = PdfDocument.Open(pdf);
        doc.GetObject(7).Should().Be(PdfNull.Instance);
        doc.RedactText("SECRETWORD", RedactionOptions.Default).IsCleanSuccess.Should().BeTrue();

        SavedPdfLeakScanner.FindTerm(doc.SaveToBytes(), "SECRETWORD").Should().BeEmpty();
    }

    /// <summary>
    /// redact target: a structure element whose tree root is missing, still reached from an
    /// outline item's /SE, kept its /T title.
    /// </summary>
    [Fact]
    public void StructureElementWithoutATreeRoot_IsScrubbed()
    {
        const string content = "BT /F1 12 Tf 72 700 Td (SECRETWORD) Tj ET";
        var pdf = Document(rootObject: 1, danglingObject: false,
            "<< /Type /Catalog /Pages 2 0 R /Outlines 6 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /Outlines /First 7 0 R /Last 7 0 R /Count 1 >>",
            "<< /Title (Section) /Parent 6 0 R /SE 8 0 R >>",
            "<< /Type /StructElem /S /Sect /T (SECRETWORD) >>");

        using var doc = PdfDocument.Open(pdf);
        doc.RedactText("SECRETWORD", RedactionOptions.Default);

        SavedPdfLeakScanner.FindTerm(doc.SaveToBytes(), "SECRETWORD").Should().BeEmpty();
    }

    /// <summary>
    /// redact target: a damaged bookmark list whose /Next chain stops short. The last bookmark is
    /// reached only by /Prev or /Last, was saved with its title, and was not reported.
    /// </summary>
    [Fact]
    public void BookmarkTheNextChainDoesNotReach_IsScrubbed()
    {
        const string content = "BT /F1 12 Tf 72 700 Td (SECRETWORD) Tj ET";
        var pdf = Document(rootObject: 1, danglingObject: false,
            "<< /Type /Catalog /Pages 2 0 R /Outlines 6 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /Outlines /First 7 0 R /Last 8 0 R /Count 2 >>",
            "<< /Title (One) /Parent 6 0 R >>",
            "<< /Title (SECRETWORD) /Parent 6 0 R /Prev 7 0 R /A << /S /URI /URI (http://x/SECRETWORD) >> >>");

        using var doc = PdfDocument.Open(pdf);
        doc.RedactText("SECRETWORD", RedactionOptions.Default);

        SavedPdfLeakScanner.FindTerm(doc.SaveToBytes(), "SECRETWORD").Should().BeEmpty();
    }

    /// <summary>
    /// redact target: a form field on a page whose document has no /AcroForm, as page extraction
    /// and merging leave behind. Its name, tooltip and value were saved and not reported.
    /// </summary>
    [Fact]
    public void FormFieldWithoutAnAcroForm_IsScrubbed()
    {
        const string content = "BT /F1 12 Tf 72 700 Td (SECRETWORD) Tj ET";
        var pdf = Document(rootObject: 1, danglingObject: false,
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Annots [6 0 R] /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (SECRETWORD) /TU (SECRETWORD) /V (SECRETWORD) /Rect [72 100 272 120] /Parent 7 0 R >>",
            "<< /T (SECRETWORD) /Kids [6 0 R] >>");

        using var doc = PdfDocument.Open(pdf);
        doc.RedactText("SECRETWORD", RedactionOptions.Default);

        SavedPdfLeakScanner.FindTerm(doc.SaveToBytes(), "SECRETWORD").Should().BeEmpty();
    }

    /// <summary>
    /// render target: a cross-reference stream that puts an object stream inside itself must
    /// not recurse until the stack overflows. The object is treated as missing (#2746).
    /// </summary>
    [Fact]
    public void ObjectStreamListedInsideItself_IsAParseError()
    {
        const string objects = "%PDF-1.5\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n"
            + "2 0 obj\n<< /Type /Pages /Kids [] /Count 0 >>\nendobj\n";
        const string table = "4 0 obj\n<< /Type /XRef /Size 5 /Root 1 0 R /W [1 2 1] /Length 20 >>\nstream\n";
        int catalog = objects.IndexOf("1 0 obj", StringComparison.Ordinal), pages = objects.IndexOf("2 0 obj", StringComparison.Ordinal);
        byte[] entries = [0, 0, 0, 0, 1, 0, (byte)catalog, 0, 1, 0, (byte)pages, 0, 2, 0, 3, 0, 1, 0, (byte)objects.Length, 0];
        byte[] pdf =
        [
            .. Encoding.ASCII.GetBytes(objects + table), .. entries,
            .. Encoding.ASCII.GetBytes($"\nendstream\nendobj\nstartxref\n{objects.Length}\n%%EOF\n"),
        ];
        using var doc = PdfDocument.Open(pdf);

        doc.GetObject(3).Should().Be(Excise.Objects.Primitives.PdfNull.Instance,
            "an object stream listed inside itself cannot be read, and must not hang");
    }

    /// <summary>
    /// redact target: an /XFA packet that cannot be decoded threw a raw InvalidOperationException
    /// from reading the AcroForm, which also stopped a redaction.
    /// </summary>
    [Fact]
    public void UndecodableXfaPacket_LeavesTheAcroFormReadable()
    {
        var pdf = OnePageDocument("", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Length 4 /Filter /Unknown >>\nstream\nABCD\nendstream",
            "<< /FT /Tx /T (name) /Subtype /Widget /Rect [10 10 90 30] >>");
        using var doc = PdfDocument.Open(pdf);
        doc.Catalog["AcroForm"] = new PdfDictionary
        {
            ["Fields"] = new PdfArray(new PdfReference(7, 0)),
            ["XFA"] = new PdfReference(6, 0),
        };

        ((PdfStream)doc.GetObject(6)).TryEnsureDecoded().Should().BeFalse("the packet must be undecodable for this to test anything");
        doc.GetAcroForm()!.Fields.Should().ContainSingle();
    }

    /// <summary>
    /// redact target: macOS Preview keeps a second copy of an annotation it edited under
    /// /AAPL:AKExtras, as a dictionary and as a base64 keyed archive. Both kept the text.
    /// </summary>
    [Theory]
    [InlineData("/AAPL:AKPDFAnnotationDictionary << /Type /Annot /Contents (SECRETWORD) >>")]
    [InlineData("/AAPL:AKAnnotationObject (ascii)")]
    [InlineData("/AAPL:AKAnnotationObject (utf16)")]
    public void PreviewAnnotationCopy_IsRemovedWithTheTerm(string copy)
    {
        byte[] lead = [0x62, 0x70, 0x6C];
        copy = copy
            .Replace("(ascii)", $"({Convert.ToBase64String([.. lead, .. Encoding.ASCII.GetBytes("SECRETWORD")])})", StringComparison.Ordinal)
            .Replace("(utf16)", $"({Convert.ToBase64String([.. lead, .. Encoding.BigEndianUnicode.GetBytes("SECRETWORD")])})", StringComparison.Ordinal);
        const string content = "BT /F1 12 Tf 72 700 Td (SECRETWORD) Tj ET";
        var pdf = Document(rootObject: 1, danglingObject: false,
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Annots [6 0 R] /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Type /Annot /Subtype /Highlight /Rect [300 300 340 320] /Contents (Note) /AAPL:AKExtras << {copy} >> >>");

        using var doc = PdfDocument.Open(pdf);
        doc.RedactText("SECRETWORD", RedactionOptions.Default);

        var saved = doc.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, "SECRETWORD").Should().BeEmpty();
        var text = Encoding.Latin1.GetString(saved);
        text.Should().NotContain("AKExtras").And.Contain("(Note)");
    }

    /// <summary>redact target: the choices and captions of a field on no page's /Annots kept the text.</summary>
    [Theory]
    [InlineData("/FT /Ch /Opt [(Apple) (SECRETWORD)]")]
    [InlineData("/FT /Ch /Opt [[(1) (SECRETWORD)]]")]
    [InlineData("/FT /Btn /MK << /CA (SECRETWORD) >>")]
    public void FieldOnNoPage_LosesItsChoicesAndCaptions(string entries)
    {
        using var doc = PdfDocument.Open(OnePageDocument(
            "BT /F1 12 Tf 72 700 Td (SECRETWORD) Tj ET",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Type /Annot /Subtype /Widget /T (Field) /Rect [100 400 200 430] {entries} >>"));
        doc.Catalog["AcroForm"] = new PdfDictionary { ["Fields"] = new PdfArray(new PdfReference(6, 0)) };

        doc.RedactText("SECRETWORD", RedactionOptions.Default);

        SavedPdfLeakScanner.FindTerm(doc.SaveToBytes(), "SECRETWORD").Should().BeEmpty();
    }

    /// <summary>
    /// redact target: two spliced files left an XMP packet reachable only as a page's font, and it
    /// kept the text. A packet that is not UTF-8 cannot be searched, and passed as clean.
    /// </summary>
    [Fact]
    public void XmpPacketReachedThroughAnotherKey_IsScrubbed()
    {
        const string packet = "<x:xmpmeta>SECRETWORD</x:xmpmeta>";
        using var doc = PdfDocument.Open(OnePageDocument(
            "BT /F1 12 Tf 72 700 Td (SECRETWORD) Tj ET",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Other 6 0 R >>",
            $"<< /Type /Metadata /Subtype /XML /Length {packet.Length} >>\nstream\n{packet}\nendstream"));

        doc.RedactText("SECRETWORD", RedactionOptions.Default).IsCleanSuccess.Should().BeTrue();

        SavedPdfLeakScanner.FindTerm(doc.SaveToBytes(), "SECRETWORD").Should().BeEmpty();
    }

    [Fact]
    public void XmpPacketThatIsNotUtf8_IsReported()
    {
        using var doc = PdfDocument.Open(OnePageDocument(
            "BT /F1 12 Tf 72 700 Td (SECRETWORD) Tj ET", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"));
        ((PdfDictionary)doc.GetPage(1).Dictionary)["Metadata"] =
            new PdfStream(Encoding.Unicode.GetBytes("<x:xmpmeta>SECRETWORD</x:xmpmeta>"));

        doc.RedactText("SECRETWORD", RedactionOptions.Default).IsCleanSuccess.Should().BeFalse();
    }

    /// <summary>
    /// render target (1082 bytes): a sampled function declaring 536,870,910 samples over a
    /// 30-byte stream allocated 4 GB. A function nobody sampled is unusable.
    /// </summary>
    [Fact]
    public void SampledFunctionFarLargerThanItsStream_IsUnusable()
    {
        var function = new PdfStream(new byte[30]);
        function["FunctionType"] = new PdfInteger(0);
        function["Domain"] = new PdfArray(new PdfInteger(0), new PdfInteger(1));
        function["Range"] = new PdfArray(new PdfInteger(0), new PdfInteger(1));
        function["Size"] = new PdfArray(new PdfInteger(536870910));
        function["BitsPerSample"] = new PdfInteger(8);

        PdfFunctionEvaluator.IsUsable(function, resolve: null).Should().BeFalse();
    }

    /// <summary>render target: a page box with a name for a side threw a raw InvalidCastException.</summary>
    [Fact]
    public void PageBoxWithANonNumericSide_IsIgnored()
    {
        var pdf = OnePageDocument("", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        using var doc = PdfDocument.Open(pdf);
        var page = doc.GetPage(1);
        page.Dictionary["CropBox"] = new PdfArray(new PdfInteger(0), new PdfName("X"), new PdfInteger(9), new PdfInteger(9));

        page.CropBox.Should().Be(page.MediaBox);
    }

    /// <summary>
    /// render target: a number array element that is an indirect reference (legal) or no number
    /// at all threw a raw InvalidCastException and cost the whole page.
    /// </summary>
    [Fact]
    public void AnnotationRectWithIndirectAndNonNumericSides_IsStillRead()
    {
        var pdf = OnePageDocument("", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", "300");
        using var doc = PdfDocument.Open(pdf);
        var page = doc.GetPage(1);
        page.Dictionary["Annots"] = new PdfArray(new PdfDictionary
        {
            ["Subtype"] = new PdfName("Square"),
            ["Rect"] = new PdfArray(new PdfName("X"), new PdfInteger(10), new PdfReference(6, 0), new PdfInteger(20)),
        });

        page.GetAnnotations().Should().ContainSingle().Which.Rect.Should().Be(new PdfRectangle(0, 10, 300, 20));
    }

    /// <summary>
    /// render target: an ICC profile stream that cannot be decoded threw a raw
    /// InvalidOperationException. It is drawn as the device space with its /N, like any other
    /// unreadable profile.
    /// </summary>
    [Fact]
    public void UndecodableIccProfile_FallsBackToTheDeviceSpace()
    {
        var pdf = OnePageDocument("", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /N 4 /Length 4 /Filter /Unknown >>\nstream\nABCD\nendstream");
        using var doc = PdfDocument.Open(pdf);

        PdfColorSpace.Parse(new PdfArray(new PdfName("ICCBased"), new PdfReference(6, 0)), doc)
            .Should().Be(PdfColorSpace.DeviceCMYK);
    }

    /// <summary>
    /// font target: thousands of cmap groups that each map all of Unicode over again hung the
    /// font parser. A glyph index stops at 65535, whatever the group claims.
    /// </summary>
    [Fact(Timeout = 20000)]
    public void TrueTypeCmapGroups_AreBoundedByGlyphIndexAndTotal()
    {
        TrueTypeFontFile.ReadCmapSubtable(Format12Cmap(groups: 1, startGlyph: 65530), 0).Should().HaveCount(6);

        var overlapping = () => TrueTypeFontFile.ReadCmapSubtable(Format12Cmap(groups: 5000, startGlyph: 1), 0);
        overlapping.Should().Throw<System.IO.InvalidDataException>();
    }

    private static byte[] Format12Cmap(int groups, uint startGlyph)
    {
        var cmap = new byte[16 + (12 * groups)];
        cmap[1] = 12;
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(cmap.AsSpan(12), groups);
        for (int g = 0; g < groups; g++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(cmap.AsSpan(20 + (12 * g)), 0x10FFFF);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(cmap.AsSpan(24 + (12 * g)), startGlyph);
        }
        return cmap;
    }

    /// <summary>encrypt target: a /V that is no number, in a file with no /ID, threw a raw InvalidCastException.</summary>
    [Fact]
    public void EncryptVersionThatIsNoNumber_IsAParseError()
    {
        var pdf = Encoding.ASCII.GetString(OnePageDocument("", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"))
            .Replace("/Root 1 0 R", "/Root 1 0 R /Encrypt << /Filter /Standard /V /X /R 3 >>", StringComparison.Ordinal);

        var open = () => PdfDocument.Open(Encoding.ASCII.GetBytes(pdf));

        open.Should().Throw<Excise.Objects.Parsing.PdfParseException>();
    }

    private static byte[] CMapWithFullTwoByteRanges(int ranges)
    {
        var cmap = new StringBuilder("/CIDInit /ProcSet findresource begin 12 dict begin begincmap\n")
            .Append("1 begincodespacerange <0000> <FFFF> endcodespacerange\n");
        for (int done = 0; done < ranges; done += 100)
        {
            int block = Math.Min(100, ranges - done);
            cmap.Append(System.Globalization.CultureInfo.InvariantCulture, $"{block} begincidrange\n");
            for (int i = 0; i < block; i++) cmap.Append("<0000> <FFFF> 0\n");
            cmap.Append("endcidrange\n");
        }
        cmap.Append("endcmap end end\n");
        return Encoding.ASCII.GetBytes(cmap.ToString());
    }

    /// <summary>Objects 1-5 are catalog, pages, page, content and font; <paramref name="more"/> follow from 6.</summary>
    private static byte[] OnePageDocument(string content, string font, params string[] more) =>
        Document(rootObject: 1, danglingObject: false,
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            font,
            .. more,
        ]);

    /// <summary>
    /// The bodies as objects 1, 2, …. <paramref name="danglingObject"/> adds one more number the
    /// table marks in use at offset 0, where object 1 is the first thing to parse.
    /// </summary>
    private static byte[] Document(int rootObject, bool danglingObject, params string[] bodies)
    {
        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<long>();
        for (int i = 0; i < bodies.Length; i++)
        {
            offsets.Add(sb.Length);
            sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{bodies[i]}\nendobj\n");
        }
        if (danglingObject) offsets.Add(0);
        long xref = sb.Length;
        sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"trailer\n<< /Size {offsets.Count + 1} /Root {rootObject} 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
