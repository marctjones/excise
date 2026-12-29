using System.Globalization;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.Core.Text;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Parsing;

/// <summary>
/// #2265: a file whose newest incremental update lost its tail (truncated, or its
/// <c>startxref</c> overwritten) opened the PREVIOUS revision without a word, because
/// the last readable <c>startxref</c> or <c>xref</c> belonged to it. Every object the
/// update added or changed was dropped: on the issue's corpus files a CropBox and four
/// annotations; here, the word the update wrote into the page. Redaction then reported
/// success on a page it could not see.
///
/// The fixtures are hand-built two-revision files, so the expected newest revision is
/// known by construction. The corpus cases, judged against MuPDF, are in
/// <c>Excise.Rendering.Tests/Differential/DamagedFileRecoveryOracleTests</c>.
/// </summary>
public class DamagedTailRecoveryTests
{
    private const string Term = "SECRETWORD";

    [Fact]
    public void IntactTwoRevisionFile_ReadsTheUpdate_WithNoLoadWarning()
    {
        using var doc = PdfDocument.Open(ClassicUpdate());

        Text(doc).Should().Contain(Term, "fixture sanity: the update writes the term");
        doc.LoadWarnings.Should().BeEmpty();
    }

    [Fact]
    public void TruncatedUpdateXRef_RebuildsTheNewestRevision_AndWarns()
    {
        var pdf = ClassicUpdate();
        // Cut inside the update's xref table: its trailer and startxref are gone, and the
        // last startxref left in the file is revision 1's, which parses cleanly.
        var damaged = pdf[..(LastIndexOf(pdf, "xref\n4 1") + 12)];

        using var doc = PdfDocument.Open(damaged);

        Text(doc).Should().Contain(Term, "the update's objects are intact; only its xref was cut");
        doc.LoadWarnings.Should().ContainSingle().Which.Should().Contain("follow the last startxref");
    }

    [Fact]
    public void OverwrittenStartXRef_PageInLaterObjectStream_WinsOverEarlierCopies()
    {
        var pdf = ObjectStreamUpdate();
        var damaged = OverwriteLastStartXRef(pdf, "99999999");

        using var intact = PdfDocument.Open(pdf);
        intact.GetPage(1).CropBox.Width.Should().Be(190, "fixture sanity: the update's page has a CropBox");

        using var doc = PdfDocument.Open(damaged);

        // The last of the three definitions of object 3 in the file is the update's.
        doc.GetPage(1).CropBox.Width.Should().Be(190,
            "the update's page (the later object stream) must win over revision 1's two copies");
        Text(doc).Should().Contain(Term);
        doc.LoadWarnings.Should().ContainSingle().Which.Should().Contain("startxref");
    }

    [Theory]
    [InlineData(4)]  // "8 0 " is all that is left of the cross-reference stream
    [InlineData(30)] // inside its dictionary, after /Type /XRef
    public void UpdateCutOffAtItsCrossReferenceStream_RebuildsTheNewestRevision(int bytesLeft)
    {
        var pdf = ObjectStreamUpdate();
        var damaged = pdf[..(LastIndexOf(pdf, "8 0 obj") + bytesLeft)];

        using var doc = PdfDocument.Open(damaged);

        doc.GetPage(1).CropBox.Width.Should().Be(190, "the update's page is whole in its object stream");
        Text(doc).Should().Contain(Term);
        doc.LoadWarnings.Should().ContainSingle().Which.Should().Contain("follow the last startxref");
    }

    [Fact]
    public void TrailingBytesAfterEof_ThatAreNotObjects_StillOpenWithoutWarning()
    {
        var pdf = ClassicUpdate();
        var padded = pdf.Concat(Encoding.ASCII.GetBytes("\n% signature log\n" + new string('x', 2000) + "\n")).ToArray();

        using var doc = PdfDocument.Open(padded);

        Text(doc).Should().Contain(Term);
        doc.LoadWarnings.Should().BeEmpty("only an object header after startxref proves a lost revision");
    }

    [Fact]
    public void SingleRevisionWithItsTrailerCutOff_CatalogKeysInEitherOrder_Opens()
    {
        // The only trailer is gone, so the catalog must be found by scanning. Keys are
        // unordered (§7.3.7); /Pages before /Type used to defeat the scan.
        var w = new PdfWriter();
        w.Raw("%PDF-1.4\n");
        w.Object(1, "<< /Pages 2 0 R /Type /Catalog >>");
        w.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        w.Object(3, Page(cropBox: false));
        w.Object(4, Content("hello " + Term));
        w.Object(5, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        w.ClassicXRef(0, 6, "/Size 6 /Root 1 0 R");
        var pdf = w.Bytes();
        var damaged = pdf[..(LastIndexOf(pdf, "xref\n0 6") + 40)];

        using var doc = PdfDocument.Open(damaged);

        Text(doc).Should().Contain(Term);
        doc.LoadWarnings.Should().ContainSingle();
    }

    [Fact]
    public void LongWhitespaceRunAfterEof_OpensInLinearTime()
    {
        // Every open now scans the bytes after the last startxref for object headers.
        // The backtracking pattern that scan used to run took O(n²) on a run of line
        // breaks: 4.3 s for 60 KB, minutes for 1 MB.
        var padded = ClassicUpdate().Concat(Encoding.ASCII.GetBytes(new string('\n', 1_000_000))).ToArray();

        var watch = System.Diagnostics.Stopwatch.StartNew();
        using var doc = PdfDocument.Open(padded);
        watch.Stop();

        Text(doc).Should().Contain(Term);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void RedactingOnARepairedFile_RemovesTheTermTheLostXRefHid()
    {
        var damaged = ClassicUpdate();
        damaged = damaged[..(LastIndexOf(damaged, "xref\n4 1") + 12)];
        SavedPdfLeakScanner.FindTerm(damaged, Term).Should().NotBeEmpty("guard: the fixture carries the term");

        byte[] saved;
        using (var doc = PdfDocument.Open(damaged))
        {
            doc.LoadWarnings.Should().NotBeEmpty();
            var report = doc.RedactText(Term, RedactionOptions.Default);
            report.MatchesLocated.Should().Be(1, "the term is on the page MuPDF and the update show");
            report.Survived.Should().Be(0);
            // #2276: the report says the source was repaired, not plain success.
            report.SourceLoadWarnings.Should().Equal(doc.LoadWarnings);
            report.ToString().Should().Contain("source repaired on open");
            saved = doc.SaveToBytes();
        }

        SavedPdfLeakScanner.FindTerm(saved, Term).Should().BeEmpty();
        SavedPdfLeakScanner.AllCarriersText(saved).Should().Contain("hello", "only the marked term is removed");
    }

    [Fact]
    public void RedactingOnARepairedFile_MutoolReadsNoTerm()
    {
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool is not on PATH");
        var damaged = ObjectStreamUpdate();
        damaged = OverwriteLastStartXRef(damaged, "99999999");
        MutoolTextOracle.ExtractAllPages(damaged).Should().Contain(Term, "guard: MuPDF repairs the fixture and reads the term");

        using var doc = PdfDocument.Open(damaged);
        doc.RedactText(Term, RedactionOptions.Default);
        var saved = doc.SaveToBytes();

        var text = MutoolTextOracle.ExtractAllPages(saved);
        text.Should().NotContain(Term);
        text.Should().Contain("hello");
    }

    [Fact]
    public void SafetyReport_OnARepairedFile_NamesTheRepair_EvenOnACopyReReadFromItsBytes()
    {
        var damaged = ClassicUpdate();
        damaged = damaged[..(LastIndexOf(damaged, "xref\n4 1") + 12)];
        using var source = PdfDocument.Open(damaged);
        source.LoadWarnings.Should().NotBeEmpty("precondition: the file was repaired");

        RepairNotes(Evaluate(source, sourceLoadWarnings: null)).Should().ContainSingle()
            .Which.Should().Contain("follow the last startxref");

        // The GUI redacts a snapshot re-read from SaveToBytes: that copy parses as an
        // undamaged file, so the source's warnings have to be carried to it.
        using var copy = PdfDocument.Open(source.SaveToBytes());
        copy.LoadWarnings.Should().BeEmpty("the trap this pins: the re-read copy forgets the repair");
        RepairNotes(Evaluate(copy, sourceLoadWarnings: null)).Should().BeEmpty();
        RepairNotes(Evaluate(copy, source.LoadWarnings)).Should().ContainSingle();
    }

    [Fact]
    public void RedactingAnIntactFile_ReportsNoRepair()
    {
        using var doc = PdfDocument.Open(ClassicUpdate());

        doc.RedactText(Term, RedactionOptions.Default).SourceLoadWarnings.Should().BeEmpty();
        RepairNotes(Evaluate(doc, sourceLoadWarnings: null)).Should().BeEmpty();
    }

    private static RedactedCopySafetyReport Evaluate(PdfDocument doc, IReadOnlyList<string>? sourceLoadWarnings) =>
        RedactedCopySafetyPolicy.Evaluate(doc,
            RedactedCopySafetyRequest.ForTerms([Term], RedactionOptions.Default) with
            {
                SourceLoadWarnings = sourceLoadWarnings,
            });

    private static IEnumerable<string> RepairNotes(RedactedCopySafetyReport report) =>
        report.Warnings.Where(w => w.StartsWith(RedactedCopySafetyPolicy.SourceRepairedNotePrefix, StringComparison.Ordinal));

    private static string Text(PdfDocument doc) => new TextExtractor(doc.GetPage(1)).ExtractText();

    /// <summary>Revision 1 draws "hello"; a classic incremental update rewrites the content to add the term.</summary>
    private static byte[] ClassicUpdate()
    {
        var w = new PdfWriter();
        w.Raw("%PDF-1.4\n");
        Revision1Objects(w);
        var xref1 = w.ClassicXRef(0, 6, "/Size 6 /Root 1 0 R");
        w.StartXRef(xref1);

        w.Object(4, Content("hello " + Term));
        var xref2 = w.ClassicXRef(4, 1, $"/Size 6 /Root 1 0 R /Prev {xref1}");
        w.StartXRef(xref2);
        return w.Bytes();
    }

    /// <summary>
    /// The issue's shape: revision 1 has a classic table and also carries an object stream
    /// with an old copy of the page; the update (a cross-reference stream) puts a CropBox'd
    /// page in a second object stream and rewrites the content. Three definitions of
    /// object 3, in file order: plain, first object stream, second object stream.
    /// </summary>
    private static byte[] ObjectStreamUpdate()
    {
        var w = new PdfWriter();
        w.Raw("%PDF-1.5\n");
        Revision1Objects(w);
        w.ObjectStream(6, 3, Page(cropBox: false));
        var xref1 = w.ClassicXRef(0, 7, "/Size 7 /Root 1 0 R");
        w.StartXRef(xref1);

        w.Object(4, Content("hello " + Term));
        w.ObjectStream(7, 3, Page(cropBox: true));
        var xref2 = w.XRefStream(8, $"/Size 9 /Root 1 0 R /Prev {xref1}", (3, 7, 0), (4, -1, 0), (7, -1, 0));
        w.StartXRef(xref2);
        return w.Bytes();
    }

    private static void Revision1Objects(PdfWriter w)
    {
        w.Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        w.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        w.Object(3, Page(cropBox: false));
        w.Object(4, Content("hello"));
        w.Object(5, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
    }

    private static string Page(bool cropBox) =>
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200]"
        + (cropBox ? " /CropBox [0 0 190 200]" : "")
        + " /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>";

    private static string Content(string text)
    {
        var body = $"BT /F1 12 Tf 10 100 Td ({text}) Tj ET";
        return $"<< /Length {body.Length} >>\nstream\n{body}\nendstream";
    }

    private static byte[] OverwriteLastStartXRef(byte[] pdf, string value)
    {
        var at = LastIndexOf(pdf, "startxref\n") + "startxref\n".Length;
        var end = Array.IndexOf(pdf, (byte)'\n', at);
        return [.. pdf[..at], .. Encoding.ASCII.GetBytes(value), .. pdf[end..]];
    }

    private static int LastIndexOf(byte[] haystack, string needle)
    {
        var text = Encoding.Latin1.GetString(haystack);
        var at = text.LastIndexOf(needle, StringComparison.Ordinal);
        at.Should().BeGreaterThanOrEqualTo(0, $"fixture sanity: '{needle}' is in the file");
        return at;
    }

    /// <summary>Appends objects and xref sections, remembering each object's latest offset.</summary>
    private sealed class PdfWriter
    {
        private readonly MemoryStream _out = new();
        private readonly Dictionary<int, long> _offsets = new();

        public void Raw(string s) => _out.Write(Encoding.Latin1.GetBytes(s));

        public void Object(int number, string body)
        {
            _offsets[number] = _out.Position;
            Raw($"{number} 0 obj\n{body}\nendobj\n");
        }

        /// <summary>An uncompressed object stream holding one object.</summary>
        public void ObjectStream(int number, int member, string memberBody)
        {
            var header = $"{member} 0 ";
            var data = header + memberBody;
            Object(number,
                $"<< /Type /ObjStm /N 1 /First {header.Length} /Length {data.Length} >>\nstream\n{data}\nendstream");
        }

        public long ClassicXRef(int first, int count, string trailer)
        {
            var at = _out.Position;
            var sb = new StringBuilder($"xref\n{first} {count}\n");
            for (var n = first; n < first + count; n++)
            {
                sb.Append(n == 0 || !_offsets.TryGetValue(n, out var off)
                    ? "0000000000 65535 f\r\n"
                    : off.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n\r\n");
            }

            Raw(sb + $"trailer\n<< {trailer} >>\n");
            return at;
        }

        /// <summary>
        /// A cross-reference stream. Each entry is (object, container, index): container -1
        /// means the object's own offset (type 1), otherwise a type 2 entry.
        /// </summary>
        public long XRefStream(int number, string dict, params (int Object, int Container, int Index)[] entries)
        {
            var at = _out.Position;
            var data = new List<byte>();
            var index = new StringBuilder();
            foreach (var (obj, container, slot) in entries.Append((number, -1, 0)))
            {
                index.Append(CultureInfo.InvariantCulture, $"{obj} 1 ");
                var offset = obj == number ? at : container < 0 ? _offsets[obj] : container;
                data.Add((byte)(container < 0 ? 1 : 2));
                data.Add((byte)(offset >> 16));
                data.Add((byte)(offset >> 8));
                data.Add((byte)offset);
                data.Add((byte)slot);
            }

            _offsets[number] = at;
            Raw($"{number} 0 obj\n<< /Type /XRef {dict} /W [1 3 1] /Index [{index.ToString().TrimEnd()}] /Length {data.Count} >>\nstream\n");
            _out.Write(data.ToArray());
            Raw("\nendstream\nendobj\n");
            return at;
        }

        public void StartXRef(long at) => Raw($"startxref\n{at}\n%%EOF\n");

        public byte[] Bytes() => _out.ToArray();
    }
}
