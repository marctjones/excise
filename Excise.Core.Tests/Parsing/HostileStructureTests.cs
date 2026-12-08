using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Parsing;
using Excise.Core.Primitives;
using Excise.Core.Text.Segmentation;
using Xunit;

namespace Excise.Core.Tests.Parsing;

/// <summary>
/// Hand-built hostile document structures (#960, part 1 of 3).
///
/// The corpora are other projects' historical crashes and the existing
/// fuzzers mutate bytes; neither constructs the *structural* attack a
/// hostile author would write on purpose — a reference cycle, a tree deeper
/// than the defense, a count that lies. Each test here builds one such
/// structure in a few hundred bytes and pins what excise does with it, under
/// a hard wall-clock budget so a missing loop bound fails in seconds rather
/// than hanging the suite.
///
/// <para><b>Tier: t0.</b> Every case is an in-memory parse of a sub-kilobyte
/// document; the whole class runs in well under a second, so it belongs in
/// the tier that runs before every push rather than waiting on a nightly
/// runner. Issue #960 asked for a nightly tier, but
/// <c>tests/format-compatibility-suite.json</c>'s <c>nightly-corpus</c> is
/// still <c>status: planned</c> with <c>primaryCommand: null</c> — there is
/// no nightly runner to schedule against, and a suite that runs in an
/// existing tier finds bugs while one waiting on a planned tier finds
/// none.</para>
///
/// <para><b>Pinning, not blessing.</b> Several of these record behaviour that
/// is merely *bounded* rather than ideal (a lying /Count is reported as-is;
/// a self-referential /Contents yields an empty stream). The contract being
/// gated is graceful failure — typed exception or survivable result, never a
/// raw CLR crash, an unbounded loop, or a process-killing stack
/// overflow.</para>
/// </summary>
public class HostileStructureTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);

    // ---------------------------------------------------------------
    // #969 — the defect this suite found. Both cases killed the PROCESS
    // (SIGABRT, exit 134) before the fix, so they were bisected in a
    // throwaway out-of-process harness: a StackOverflowException cannot be
    // caught, and a test that reproduced it would have taken the test host
    // down with it rather than failing.
    // ---------------------------------------------------------------

    /// <summary>
    /// A stream whose <c>/Length</c> is an indirect reference to its OWN
    /// object. Resolving the length re-enters the parse of the object being
    /// parsed; <c>_objectCache</c> cannot break the cycle because an object
    /// is cached only after its parse completes (#969).
    /// </summary>
    [Fact]
    public async Task StreamLengthReferencingItsOwnObject_IsBounded()
    {
        var bytes = SelfReferentialLength();

        await AdversarialInputContract.WithinBudget("self-referential /Length (#969)", Budget, () =>
        {
            using var doc = PdfDocument.Open(bytes);
            doc.PageCount.Should().Be(1);

            // Not merely "does not crash": the in-flight guard returns null,
            // which drops ParseStream onto its scan-to-endstream fallback —
            // the same path any unresolvable /Length already took — so the
            // real content survives. If this ever regresses to an empty
            // stream, the guard has been turned into a data-loss bug.
            var content = Encoding.ASCII.GetString(doc.GetPage(1).GetContentStreamBytes());
            content.Should().Contain("BT", "the endstream-scan fallback must still recover the content");
        });
    }

    /// <summary>
    /// Two streams whose <c>/Length</c> entries reference each other — the
    /// transitive form of the same cycle, which a guard keyed on "am I
    /// resolving myself?" alone would miss (#969).
    /// </summary>
    [Fact]
    public async Task StreamLengthCycleBetweenTwoObjects_IsBounded()
    {
        var bytes = MutualLengthCycle();

        await AdversarialInputContract.WithinBudget("mutual /Length cycle (#969)", Budget, () =>
        {
            using var doc = PdfDocument.Open(bytes);
            doc.PageCount.Should().Be(1);
            Encoding.ASCII.GetString(doc.GetPage(1).GetContentStreamBytes())
                .Should().Contain("BT");
        });
    }

    // ---------------------------------------------------------------
    // Defenses that already existed. These pin WHAT the defense does, which
    // was undocumented: PageCollection's visited-set and MaxPageTreeDepth
    // were readable in the source but nothing asserted whether they threw or
    // silently truncated.
    // ---------------------------------------------------------------

    [Fact]
    public async Task PageTreeKidsCycle_ThrowsTypedParseException()
    {
        var bytes = KidsCycle();

        await AdversarialInputContract.WithinBudget("/Kids cycle", Budget, () =>
        {
            using var doc = PdfDocument.Open(bytes);

            // The cycle is reached through the SECOND kid; the first resolves
            // normally, so the defense must be per-traversal, not per-open.
            doc.GetPage(1).Should().NotBeNull();

            var ex = Record.Exception(() => doc.GetPage(2));
            ex.Should().BeOfType<PdfParseException>(
                "PageCollection's reference-equality visited set must convert the cycle " +
                "into a typed failure, not an unbounded walk");
            ex!.Message.Should().Contain("circular");
        });
    }

    [Fact]
    public async Task PageTreeDeeperThanMaxDepth_ThrowsTypedParseException()
    {
        // MaxPageTreeDepth is 32; 200 nested /Pages nodes clears it with room
        // to spare without being expensive to build.
        var bytes = DeepPageTree(depth: 200);

        await AdversarialInputContract.WithinBudget("200-deep page tree", Budget, () =>
        {
            using var doc = PdfDocument.Open(bytes);
            var ex = Record.Exception(() => doc.GetPage(1));
            ex.Should().BeOfType<PdfParseException>();
            ex!.Message.Should().Contain("depth");
        });
    }

    [Fact]
    public async Task PageParentSelfReference_IsBounded()
    {
        var bytes = SelfReferentialParent();

        await AdversarialInputContract.WithinBudget("self-referential /Parent", Budget, () =>
        {
            using var doc = PdfDocument.Open(bytes);
            // Inherited-attribute lookup walks /Parent upward; a self-loop
            // must terminate. It does, and the page stays usable.
            doc.GetPage(1).GetContentStreamBytes().Should().NotBeNull();
        });
    }

    [Fact]
    public async Task PageTreeCountOfIntMaxValue_DoesNotAllocateOrHang()
    {
        var bytes = LyingPageCount(count: int.MaxValue);

        await AdversarialInputContract.WithinBudget("/Count = int.MaxValue", Budget, () =>
        {
            using var doc = PdfDocument.Open(bytes);

            // PINNED, NOT BLESSED: /Count is reported as declared rather than
            // verified against the tree. That is survivable (nothing
            // pre-allocates per page), but a caller sizing a buffer or a
            // progress bar off PageCount is trusting the document. The gate
            // here is that the lie stays cheap and the real page still
            // resolves.
            doc.PageCount.Should().Be(int.MaxValue);
            doc.GetPage(1).GetContentStreamBytes().Should().NotBeNull();

            Record.Exception(() => doc.GetPage(2))
                .Should().BeOfType<PdfParseException>("a page beyond the real tree must fail typed");
        });
    }

    [Fact]
    public async Task XRefPrevCycle_TerminatesAndParses()
    {
        var bytes = XRefPrevCycle();

        await AdversarialInputContract.WithinBudget("cyclic xref /Prev chain", Budget, () =>
        {
            using var doc = PdfDocument.Open(bytes);
            doc.PageCount.Should().Be(1, "the visited-offset set must end the /Prev walk, not loop it");
        });
    }

    [Fact]
    public async Task PageContentsReferencingItsOwnPageDictionary_IsBounded()
    {
        var bytes = ContentsPointingAtOwnPage();

        await AdversarialInputContract.WithinBudget("/Contents -> own page dict", Budget, () =>
        {
            using var doc = PdfDocument.Open(bytes);
            // A dictionary is not a stream, so there is nothing to read: the
            // page yields empty content rather than recursing or throwing.
            doc.GetPage(1).GetContentStreamBytes().Should().BeEmpty();
        });
    }

    // ---------------------------------------------------------------
    // #2140 — an indirect object whose VALUE is a reference back into the
    // chain (`4 0 obj 4 0 R endobj`). Resolve followed it forever: 100% of
    // one core, flat memory, no cancellation. Area redaction under Maximum
    // reached it through FontGlyphUsage. A cycle names no value, so it
    // resolves to null by analogy with an undefined reference (ISO 32000-2
    // §7.3.10). Checked 2026-12-08: `mutool draw` on the "pair" fixture warns
    // "too many indirections" and draws the page with no content.
    // ---------------------------------------------------------------

    [Theory]
    [InlineData("self", "4 0 R", "<< /Length 0 >>\nstream\n\nendstream")]
    [InlineData("pair", "5 0 R", "4 0 R")]
    public async Task ContentsReferenceCycle_ResolvesToNull(string label, string obj4, string obj5)
    {
        var bytes = ContentsThroughReferenceChain(obj4, obj5);

        await AdversarialInputContract.WithinBudget($"/Contents reference cycle ({label})", Budget, () =>
        {
            using var doc = PdfDocument.Open(bytes);
            doc.Resolve(new PdfReference(4, 0)).Should().BeOfType<PdfNull>();
            doc.GetPage(1).GetContentStreamBytes().Should().BeEmpty();
        });
    }

    [Fact]
    public async Task ContentsReferenceCycle_SurvivesAreaRedactionUnderMaximumAndSave()
    {
        var bytes = ContentsThroughReferenceChain("5 0 R", "4 0 R");

        await AdversarialInputContract.WithinBudget("/Contents cycle, area redaction (Maximum)", Budget, () =>
        {
            using var doc = PdfDocument.Open(bytes);
            doc.GetPage(1).RedactAreaWithReport(new PdfRectangle(0, 0, 100, 100), RedactionOptions.Maximum);
            using var ms = new System.IO.MemoryStream();
            doc.Save(ms);
            using var reopened = PdfDocument.Open(ms.ToArray());
            reopened.PageCount.Should().Be(1);
        });
    }

    [Fact]
    public void ContentsReferenceChainWithoutCycle_StillResolvesToTheStream()
    {
        // Control: the fix must end cycles, not chains. 4 -> 5 -> stream is
        // legal (§7.3.10 sets no limit on indirection) and must still reach it.
        var bytes = ContentsThroughReferenceChain("5 0 R", ContentObject("BT ET"));

        using var doc = PdfDocument.Open(bytes);
        doc.Resolve(new PdfReference(4, 0)).Should().BeOfType<PdfStream>();
        Encoding.Latin1.GetString(doc.GetPage(1).GetContentStreamBytes()).Should().Contain("BT ET");
    }

    // ---------------------------------------------------------------
    // Cycles in the DOCUMENT-LEVEL carriers that redaction walks. These
    // matter beyond parsing: #608/#636 made the redactor traverse outlines
    // and the structure tree, so a cycle there is a hang in the security
    // path, not just the viewer.
    // ---------------------------------------------------------------

    [Fact]
    public async Task OutlineCycle_SurvivesRedactAndSave()
    {
        var bytes = OutlineSelfLoop();

        await AdversarialInputContract.WithinBudget("outline /Next+/First self-loop", Budget, () =>
        {
            using var doc = PdfDocument.Open(bytes);
            doc.RedactText("secret", RedactionOptions.Default);           // walks outline titles (#608)
            using var ms = new System.IO.MemoryStream();
            doc.Save(ms);
            ms.Length.Should().BeGreaterThan(0);
        });
    }

    [Fact]
    public async Task StructureTreeCycle_SurvivesRedactAndSave()
    {
        var bytes = StructTreeSelfLoop();

        await AdversarialInputContract.WithinBudget("struct-tree /K self-loop", Budget, () =>
        {
            using var doc = PdfDocument.Open(bytes);
            doc.RedactText("secret", RedactionOptions.Default);           // walks /ActualText, /Alt (#636)
            using var ms = new System.IO.MemoryStream();
            doc.Save(ms);
            ms.Length.Should().BeGreaterThan(0);
        });
    }

    // ---------------------------------------------------------------
    // Recursion bounds. Both parsers recurse on nesting, so both need a
    // depth cap — without one these are stack overflows, i.e. the #969
    // failure mode again on a different path.
    // ---------------------------------------------------------------

    [Fact]
    public async Task DeeplyNestedArrayInObject_ThrowsTypedParseException()
    {
        var bytes = NestedArrayInCatalog(depth: 5000);   // PdfParser.MaxNestingDepth = 512

        await AdversarialInputContract.WithinBudget("5000-deep array in an object", Budget, () =>
        {
            var ex = Record.Exception(() => PdfDocument.Open(bytes));
            ex.Should().BeOfType<PdfParseException>();
            ex!.Message.Should().Contain("nesting depth");
        });
    }

    [Fact]
    public async Task DeeplyNestedArrayInContentStream_ThrowsTypedParseException()
    {
        var content = Encoding.ASCII.GetBytes(
            new string('[', 5000) + "1" + new string(']', 5000) + " TJ"); // MaxNestingDepth = 256

        await AdversarialInputContract.WithinBudget("5000-deep array in a content stream", Budget, () =>
        {
            var ex = Record.Exception(() => new ContentStreamParser(content).Parse());
            ex.Should().BeOfType<PdfParseException>();
            ex!.Message.Should().Contain("nesting depth");
        });
    }

    /// <summary>
    /// The SECOND defect this suite found (#971). Text extraction is the third
    /// parser of content-stream bytes, and it was the only one with no nesting
    /// bound at all: <c>ParseArray -> ParseToken -> ParseArray</c> recursed
    /// once per '[' until the stack ran out, killing the process.
    ///
    /// <para>The depth here is deliberate. 5,000 survives on the 8 MB main
    /// thread and dies on a ~1 MB thread-pool thread — and the thread pool is
    /// where the GUI's background indexing, every <c>Task.Run</c>, and every
    /// xunit body run. Running this assertion through
    /// <see cref="AdversarialInputContract.WithinBudget"/> is therefore not
    /// only about the timeout: it puts the work on the thread whose stack is
    /// small enough to expose the bug. A main-thread probe reports this exact
    /// document as fine, which is how it stayed hidden.</para>
    /// </summary>
    [Fact]
    public async Task PageWithDeeplyNestedContentStream_ThrowsTypedParseException()
    {
        var bytes = PageWithContent(new string('[', 5000) + "1" + new string(']', 5000) + " TJ");

        await AdversarialInputContract.WithinBudget("page over a 5000-deep content stream (#971)", Budget, () =>
        {
            using var doc = PdfDocument.Open(bytes);
            var ex = Record.Exception(() => doc.GetPage(1).Letters);
            ex.Should().BeOfType<PdfParseException>(
                "extraction must bound its own recursion like the other two parsers do — " +
                "a StackOverflowException cannot be caught and takes the process with it");
            ex!.Message.Should().Contain("nesting depth");
        });
    }

    [Fact]
    public async Task RecursiveFormXObject_IsBounded()
    {
        var bytes = SelfInvokingFormXObject();

        await AdversarialInputContract.WithinBudget("form XObject invoking itself", Budget, () =>
        {
            using var doc = PdfDocument.Open(bytes);
            doc.GetPage(1).Letters.Should().NotBeNull();
        });
    }

    // ---------------------------------------------------------------
    // Builders. Kept literal rather than parameterised: a hostile fixture
    // whose construction needs decoding is one nobody will re-derive when it
    // fails.
    // ---------------------------------------------------------------

    /// <summary>
    /// #975: /Width and /Height on a JBIG2 image are attacker-controlled and
    /// were unbounded from above, so an ~800-byte file could request an
    /// arbitrary allocation — a raw OutOfMemoryException out of
    /// PdfDocument.Open, or worse, a SUCCESSFUL multi-gigabyte allocation at a
    /// size just under the array limit.
    ///
    /// This pins the guard directly rather than through a document, on
    /// purpose. A first version of this test built a PDF with absurd /Width
    /// and /Height and asserted the document still opened — and it PASSED WITH
    /// THE GUARD DISABLED, because that hand-built payload failed JBIG2 segment
    /// parsing long before anything was allocated. It proved nothing. The
    /// authentic document-level repro needs the fuzzer's seed 9603 at iteration
    /// 5432 (Iterations = 6000), which is too slow for this tier, so the
    /// contract is pinned where it is enforced.
    ///
    /// ArgumentException is the required type, not an incidental one:
    /// PdfFilterRegistry treats it as an expected codec fallback and returns
    /// the raw stream, so an over-large image costs the IMAGE and not the
    /// document. OutOfMemoryException was never in that set and never should be.
    /// </summary>
    [Fact]
    public void JBig2DecodeRefusesAbsurdDimensions_BeforeAllocating()
    {
        var payload = new byte[16];

        var act = () => Excise.Core.Filters.Jbig2.Jbig2Decoder.Decode(
            payload, globals: null, width: 2_000_000_000, height: 2_000_000_000);

        act.Should().Throw<ArgumentException>(
                "an over-large JBIG2 image must be refused as a codec fallback, not allocated")
            .WithMessage("*exceeding the decode ceiling*");
    }

    /// <summary>
    /// The ceiling must not be so tight that it refuses real scans. A 1200-DPI
    /// letter-size bilevel page — finer than any document workflow produces —
    /// must still be accepted by the dimension check. (It fails later on the
    /// nonsense payload; what matters is that it is not refused for its SIZE.)
    /// </summary>
    [Fact]
    public void JBig2DecodeAcceptsA1200DpiLetterScan()
    {
        var act = () => Excise.Core.Filters.Jbig2.Jbig2Decoder.Decode(
            new byte[16], globals: null, width: 10_200, height: 13_200);

        act.Should().NotThrow<ArgumentException>("134.6 MPx is a legitimate scan size")
            ;
    }

    /// <summary>
    /// #1408 -- a decompression bomb: a small compressed input, a large
    /// decoded output. Unlike JBIG2's dimensions, Flate never declares its
    /// decoded size up front, so the guard checks the running total DURING
    /// decode rather than before allocating anything; this proves it fires
    /// before the full (here, ~1 KB) output is materialized, not after.
    /// </summary>
    [Fact]
    public void FlateDecodeRefusesOutputExceedingTheDecodeCeiling_BeforeFinishing()
    {
        var raw = new byte[1024];
        using var compressed = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(compressed, System.IO.Compression.CompressionMode.Compress, leaveOpen: true))
            zlib.Write(raw, 0, raw.Length);

        var act = () => Excise.Core.Filters.FlateFilterDecoder.DecodeFlateData(compressed.ToArray(), maxDecodedBytes: 10);

        act.Should().Throw<PdfParseException>(
                "output past the configured ceiling must be refused, not allocated in full")
            .Where(ex => ex.IsResourceGuard, "a decode-ceiling trip is a resource guard, not an ordinary malformation")
            .Which.Message.Should().Contain("decode ceiling");
    }

    /// <summary>
    /// The ceiling must not be so tight that ordinary Flate streams (a page's
    /// content stream, an object stream) are refused for their legitimate size.
    /// </summary>
    [Fact]
    public void FlateDecodeAcceptsOutputWithinTheDecodeCeiling()
    {
        var raw = new byte[8192];
        new Random(1).NextBytes(raw);
        using var compressed = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(compressed, System.IO.Compression.CompressionMode.Compress, leaveOpen: true))
            zlib.Write(raw, 0, raw.Length);

        var decoded = Excise.Core.Filters.FlateFilterDecoder.DecodeFlateData(compressed.ToArray(), maxDecodedBytes: 1024 * 1024);

        decoded.Should().Equal(raw);
    }

    /// <summary>
    /// #1408 -- the same guard applies to LZWDecode. LZW's expansion is
    /// bounded by its 4096-entry table (nowhere near Flate's ratio), but the
    /// guard is defense in depth, not a bet that LZW specifically is safe.
    /// </summary>
    [Fact]
    public void LzwDecodeRefusesOutputExceedingTheDecodeCeiling()
    {
        // A real, independently-produced LZW stream (Pillow/libtiff, EarlyChange=1
        // -- the PDF default and TIFF LZW's own convention, cross-verified
        // elsewhere in this suite) for sixteen 0x41 bytes: 16 bytes decoded
        // from 9 encoded bytes is enough to cross a single-digit-byte ceiling.
        var encoded = new byte[] { 0x80, 0x10, 0x60, 0x50, 0x38, 0x24, 0x14, 0x83, 0x01 };
        var context = new Excise.Core.Filters.PdfFilterDecodeContext(null, null);

        var act = () => Excise.Core.Filters.LzwFilterDecoder.Decode(encoded, context, maxDecodedBytes: 4);

        act.Should().Throw<PdfParseException>(
                "output past the configured ceiling must be refused, not allocated in full")
            .Where(ex => ex.IsResourceGuard, "a decode-ceiling trip is a resource guard, not an ordinary malformation");
    }

    /// <summary>
    /// Three xref-stream guards found by the #960 deep sweep at 6000 and
    /// 20000 iterations per seed — depths the checked-in 250 never reaches.
    /// Each was a raw CLR exception escaping PdfDocument.Open past the #352
    /// typed-failure contract; each is pinned here so the shallow gate still
    /// catches a regression.
    ///
    /// They are pinned as UNIT cases rather than by raising Iterations,
    /// because a 20000-iteration row takes ~76s and t0's whole budget is
    /// ~30s. The seeds remain the way to hunt for new ones; these are the way
    /// to keep the found ones fixed.
    /// </summary>
    [Theory]
    [InlineData("odd-length /Index", "/W [1 2 1] /Index [0] /Size 5")]
    [InlineData("missing /W", "/Index [0 5] /Size 5")]
    [InlineData("non-numeric /Index entry (#2135)", "/W [1 2 1] /Index [(a) 5] /Size 5")]
    [InlineData("non-numeric /W entry (#2135)", "/W [(a) 2 1] /Index [0 5] /Size 5")]
    public void MalformedXRefStreamDictionary_FailsTypedNotRaw(string label, string xrefEntries)
    {
        // startxref MUST point at the xref stream object or the parser never
        // reaches the guarded code and falls back to scanning — an earlier
        // version of this test hard-coded the offset, missed, and PASSED WITH
        // THE GUARDS REVERTED. The offset is computed here for that reason.
        var head =
            "%PDF-1.7\n" +
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n" +
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n" +
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>\nendobj\n";
        var xrefOffset = Encoding.Latin1.GetByteCount(head);
        var pdf = Encoding.Latin1.GetBytes(
            head +
            "4 0 obj\n<< /Type /XRef " + xrefEntries + " /Root 1 0 R /Length 0 >>\n" +
            "stream\n\nendstream\nendobj\n" +
            "startxref\n" + xrefOffset.ToString(CultureInfo.InvariantCulture) + "\n%%EOF");

        var act = () => { using var doc = PdfDocument.Open(pdf); _ = doc.PageCount; };

        // The contract is "no RAW CLR exception", not "throws": these
        // documents are recoverable and recovery is a fine outcome. What must
        // never reach the caller is a missing-guard signal.
        act.Should().NotThrow<ArgumentOutOfRangeException>($"{label}: must not index off the end");
        act.Should().NotThrow<KeyNotFoundException>($"{label}: a missing required key must be typed");
        act.Should().NotThrow<InvalidCastException>($"{label}: a non-numeric entry must be typed (#2135)");
    }

    /// <summary>
    /// Found by the 100,000-iteration deep sweep (seeds 9611 and 9612, truncated real fixture, #2135):
    /// a file that ends right after the <c>\r</c> that follows the <c>stream</c> keyword made
    /// <c>PdfLexer.SkipStreamDataLineEnding</c> "unread" a byte it had never read (end of file is
    /// -1, not a byte), and a raw <see cref="InvalidOperationException"/> left <c>PdfDocument.Open</c>.
    /// </summary>
    [Theory]
    [InlineData("stream\r")]
    [InlineData("stream \r")]
    public void FileEndingRightAfterTheCarriageReturnOfAStreamKeyword_FailsTypedNotRaw(string ending)
    {
        var pdf = Encoding.Latin1.GetBytes(
            "%PDF-1.7\n1 0 obj\n<< /Type /XRef /W [1 2 1] /Size 2 /Length 4 >>\n" + ending);

        var act = () => { using var doc = PdfDocument.Open(pdf); _ = doc.PageCount; };

        act.Should().NotThrow<InvalidOperationException>("end of file after a carriage return must be typed or repaired, never a raw CLR exception");
    }

    /// <summary>
    /// Found by the 100,000-iteration deep sweep (seed 9602, iteration 53740, fixture
    /// hybrid-xrefstm-revision-probe.pdf; #2134): an object
    /// stream whose index holds an integer too large for Int32 made
    /// <c>PdfDocumentObjectStore.MaterializeObjectStream</c> call a bare <c>int.Parse</c>, so a raw
    /// <see cref="OverflowException"/> left <c>PdfDocument.Open</c> past the typed-failure contract.
    /// </summary>
    [Theory]
    [InlineData("99999999999 0 ")]   // object number does not fit Int32
    [InlineData("1 99999999999 ")]   // offset does not fit Int32
    public void ObjectStreamIndexHoldingAnOversizedInteger_FailsTypedNotRaw(string indexEntry)
    {
        var body = "<< /Type /Pages /Kids [] /Count 0 >>";
        var streamData = indexEntry + body;
        var first = indexEntry.Length;
        var head =
            "%PDF-1.7\n" +
            "1 0 obj\n<< /Type /Catalog /Pages 5 0 R >>\nendobj\n";
        var objStmOffset = Encoding.Latin1.GetByteCount(head);
        head +=
            "4 0 obj\n<< /Type /ObjStm /N 1 /First " + first.ToString(CultureInfo.InvariantCulture) +
            " /Length " + streamData.Length.ToString(CultureInfo.InvariantCulture) + " >>\nstream\n" +
            streamData + "\nendstream\nendobj\n";
        var xrefOffset = Encoding.Latin1.GetByteCount(head);
        // xref stream, /W [1 2 1]: obj 0 free, 1 and 4 plain, 5 compressed in stream 4 at index 0, 6 (this stream) plain.
        static string Entry(int type, int field2, int field3) =>
            "" + (char)type + (char)(field2 >> 8) + (char)(field2 & 0xFF) + (char)field3;
        var xrefData = Entry(0, 0, 255) + Entry(1, 9, 0) + Entry(0, 0, 0) + Entry(0, 0, 0)
                       + Entry(1, objStmOffset, 0) + Entry(2, 4, 0) + Entry(1, xrefOffset, 0);
        var pdf = Encoding.Latin1.GetBytes(
            head +
            "6 0 obj\n<< /Type /XRef /W [1 2 1] /Size 7 /Root 1 0 R /Length " +
            xrefData.Length.ToString(CultureInfo.InvariantCulture) + " >>\nstream\n" + xrefData +
            "\nendstream\nendobj\nstartxref\n" + xrefOffset.ToString(CultureInfo.InvariantCulture) + "\n%%EOF");

        var act = () => { using var doc = PdfDocument.Open(pdf); _ = doc.PageCount; };

        act.Should().NotThrow<OverflowException>("an oversized index integer must be a typed PdfParseException, never a raw CLR exception");
        act.Should().NotThrow<FormatException>();
    }

    /// <summary>
    /// The same <c>int.Parse</c>/<c>long.Parse</c> shape sits in the classic xref table parser
    /// (subsection start, subsection count, entry offset, entry generation). Checked beside the
    /// #2134 fix: these are already guarded by their callers, so they pass today; this pins that.
    /// Each must be a typed failure or a repair, never a raw <see cref="OverflowException"/>.
    /// </summary>
    [Theory]
    [InlineData("subsection start", "99999999999 1\n0000000000 65535 f \n")]
    [InlineData("subsection count", "0 99999999999\n0000000000 65535 f \n")]
    [InlineData("entry offset", "0 1\n99999999999999999999 00000 n \n")]
    [InlineData("entry generation", "0 1\n0000000000 99999999999 n \n")]
    public void ClassicXRefWithAnOversizedInteger_FailsTypedNotRaw(string label, string subsection)
    {
        var head =
            "%PDF-1.4\n" +
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n" +
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n" +
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>\nendobj\n";
        var xrefOffset = Encoding.Latin1.GetByteCount(head);
        var pdf = Encoding.Latin1.GetBytes(
            head + "xref\n" + subsection +
            "trailer\n<< /Size 4 /Root 1 0 R >>\nstartxref\n" + xrefOffset.ToString(CultureInfo.InvariantCulture) + "\n%%EOF");

        var act = () => { using var doc = PdfDocument.Open(pdf); _ = doc.PageCount; };

        act.Should().NotThrow<OverflowException>($"{label}: an oversized integer must be typed or repaired, never raw");
    }

    /// <summary>
    /// /Prev must be a direct integer byte offset (§7.5.5). An indirect
    /// reference there made GetLong throw a raw InvalidCastException out of
    /// Open (#960 deep sweep, seed 9603). A damaged trailer chain must cost
    /// the older revisions, not the document.
    /// </summary>
    [Fact]
    public void TrailerPrevHoldingAReference_DoesNotThrowRaw()
    {
        var pdf = Assemble(new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>",
            ContentObject("BT ET"),
        });
        var withRefPrev = Encoding.Latin1.GetString(pdf)
            .Replace("/Root 1 0 R", "/Root 1 0 R /Prev 3 0 R");

        var act = () =>
        {
            using var doc = PdfDocument.Open(Encoding.Latin1.GetBytes(withRefPrev));
            _ = doc.PageCount;
        };

        act.Should().NotThrow<InvalidCastException>(
            "a non-numeric /Prev must stop the revision walk, not escape as a cast failure");
    }

    private static byte[] Assemble(IList<string> bodies)
    {
        var sb = new StringBuilder();
        sb.Append("%PDF-1.7\n");
        var offsets = new long[bodies.Count + 1];
        for (int i = 0; i < bodies.Count; i++)
        {
            offsets[i + 1] = sb.Length;
            sb.Append($"{i + 1} 0 obj\n{bodies[i]}\nendobj\n");
        }
        long xref = sb.Length;
        sb.Append($"xref\n0 {bodies.Count + 1}\n0000000000 65535 f \n");
        for (int i = 1; i <= bodies.Count; i++) sb.Append($"{offsets[i]:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Root 1 0 R /Size {bodies.Count + 1} >>\nstartxref\n{xref}\n%%EOF");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    private static string ContentObject(string content) =>
        $"<< /Length {content.Length} >>\nstream\n{content}\nendstream";

    private static byte[] SelfReferentialLength() => Assemble(new List<string>
    {
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>",
        "<< /Length 4 0 R >>\nstream\nBT ET\nendstream",   // /Length -> this object
    });

    private static byte[] MutualLengthCycle() => Assemble(new List<string>
    {
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>",
        "<< /Length 5 0 R >>\nstream\nBT ET\nendstream",
        "<< /Length 4 0 R >>\nstream\nBT ET\nendstream",
    });

    private static byte[] KidsCycle() => Assemble(new List<string>
    {
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [2 0 R 3 0 R] /Count 2 >>",  // first kid is this node
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>",
        ContentObject("BT ET"),
    });

    private static byte[] DeepPageTree(int depth)
    {
        var bodies = new List<string> { "<< /Type /Catalog /Pages 2 0 R >>" };
        for (int i = 0; i < depth; i++)
            bodies.Add($"<< /Type /Pages /Kids [{i + 3} 0 R] /Count 1 /Parent {i + 1} 0 R >>");
        int leaf = depth + 2;
        bodies.Add($"<< /Type /Page /Parent {leaf - 1} 0 R /MediaBox [0 0 612 792] /Contents {leaf + 1} 0 R >>");
        bodies.Add(ContentObject("BT ET"));
        return Assemble(bodies);
    }

    private static byte[] SelfReferentialParent() => Assemble(new List<string>
    {
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 /Parent 2 0 R >>",
        "<< /Type /Page /Parent 3 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>",
        ContentObject("BT ET"),
    });

    private static byte[] LyingPageCount(int count) => Assemble(new List<string>
    {
        "<< /Type /Catalog /Pages 2 0 R >>",
        $"<< /Type /Pages /Kids [3 0 R] /Count {count} >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>",
        ContentObject("BT ET"),
    });

    private static byte[] ContentsPointingAtOwnPage() => Assemble(new List<string>
    {
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 3 0 R >>",
        ContentObject("BT ET"),
    });

    private static byte[] ContentsThroughReferenceChain(string obj4, string obj5) => Assemble(new List<string>
    {
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>",
        obj4,
        obj5,
    });

    private static byte[] OutlineSelfLoop() => Assemble(new List<string>
    {
        "<< /Type /Catalog /Pages 2 0 R /Outlines 5 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>",
        ContentObject("BT ET"),
        "<< /Type /Outlines /First 6 0 R /Last 6 0 R /Count 1 >>",
        "<< /Title (secret) /Parent 5 0 R /First 6 0 R /Next 6 0 R >>",
    });

    private static byte[] StructTreeSelfLoop() => Assemble(new List<string>
    {
        "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 5 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>",
        ContentObject("BT ET"),
        "<< /Type /StructTreeRoot /K 6 0 R >>",
        "<< /Type /StructElem /S /P /P 5 0 R /K 6 0 R /ActualText (secret) >>",
    });

    private static byte[] NestedArrayInCatalog(int depth)
    {
        var nest = new string('[', depth) + "1" + new string(']', depth);
        return Assemble(new List<string>
        {
            $"<< /Type /Catalog /Pages 2 0 R /Junk {nest} >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>",
            ContentObject("BT ET"),
        });
    }

    private static byte[] PageWithContent(string content) => Assemble(new List<string>
    {
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>",
        ContentObject(content),
    });

    private static byte[] SelfInvokingFormXObject()
    {
        const string inner = "q /X1 Do Q";
        return Assemble(new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R " +
                "/Resources << /XObject << /X1 5 0 R >> >> >>",
            ContentObject("q /X1 Do Q"),
            $"<< /Type /XObject /Subtype /Form /BBox [0 0 612 792] /Length {inner.Length} " +
                "/Resources << /XObject << /X1 5 0 R >> >> >>\nstream\n" + inner + "\nendstream",
        });
    }

    private static byte[] XRefPrevCycle()
    {
        var bodies = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>",
            ContentObject("BT ET"),
        };

        var sb = new StringBuilder();
        sb.Append("%PDF-1.7\n");
        var offsets = new long[bodies.Count + 1];
        for (int i = 0; i < bodies.Count; i++)
        {
            offsets[i + 1] = sb.Length;
            sb.Append($"{i + 1} 0 obj\n{bodies[i]}\nendobj\n");
        }

        // Two xref sections whose /Prev entries point at each other. Both
        // offsets are D10-padded so patching the first one's value cannot
        // move the second one.
        long xrefA = sb.Length;
        var table = new StringBuilder();
        table.Append($"xref\n0 {bodies.Count + 1}\n0000000000 65535 f \n");
        for (int i = 1; i <= bodies.Count; i++) table.Append($"{offsets[i]:D10} 00000 n \n");

        string TrailerWithPrev(long prev) =>
            $"trailer\n<< /Root 1 0 R /Size {bodies.Count + 1} /Prev {prev:D10} >>\n";

        sb.Append(table).Append(TrailerWithPrev(0));
        long xrefB = sb.Length;
        sb.Length = (int)xrefA;
        sb.Append(table).Append(TrailerWithPrev(xrefB));   // A -> B
        sb.Append(table).Append(TrailerWithPrev(xrefA));   // B -> A
        sb.Append($"startxref\n{xrefB}\n%%EOF");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }
}
