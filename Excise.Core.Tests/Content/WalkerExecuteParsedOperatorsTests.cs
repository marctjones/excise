using System.Collections.Generic;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Xunit;

namespace Excise.Core.Tests.Content;

/// <summary>
/// #2386 step 1: executing a parser's cached operator list must drive the walker exactly as
/// walking the bytes does: same operators, same inline images, and the same glyphs at the same
/// positions, through text state, line stepping, TJ adjustments and q/Q.
/// </summary>
public class WalkerExecuteParsedOperatorsTests
{
    private struct RecordingSink : IContentStreamSink
    {
        public List<string> Events;
        public void OnOperator(string name, List<PdfObject> operands) => Events.Add($"op {name}/{operands.Count}");
        public void OnInlineImage(PdfDictionary imageParams, byte[] imageData) => Events.Add($"image {imageData.Length}");
        public void OnTextShowBegin() => Events.Add("show");
        public void OnStringBegin() => Events.Add("string");
        public void OnGlyph(in WalkedGlyph g) =>
            Events.Add($"glyph {g.Unicode} {g.X:F3} {g.Y:F3} {g.Width:F3} {g.FontSize:F1}");
        public void OnStringEnd(int byteCount) => Events.Add($"end {byteCount}");
        public void OnTextShowEnd() => Events.Add("shown");
        public void OnTjAdjustment(double adjustment) => Events.Add($"tj {adjustment}");
        public void OnUnexecutedOperands(string? keyword, List<PdfObject> operands) { }
        public void OnSkippedBytes(System.ReadOnlySpan<byte> skipped) { }
    }

    private const string Content =
        "q 1 0 0 1 10 20 cm BT /F1 12 Tf 14 TL 50 700 Td [(Hel) -250 (lo)] TJ T* (World) Tj 2 Tc (x) ' ET Q\n" +
        "BI /W 1 /H 1 /BPC 8 /CS /G ID \u0080 EI\n" +
        "BT /F1 9 Tf 1 0 0 1 100 100 Tm 3 Ts 80 Tz (z) Tj ET";

    private static PdfDocument OneTextPage()
    {
        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        void Obj(string body)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{offsets.Count} 0 obj{body}endobj\n");
        }
        Obj("<</Type/Catalog/Pages 2 0 R>>");
        Obj("<</Type/Pages/Kids[3 0 R]/Count 1>>");
        Obj("<</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/Resources<</Font<</F1 5 0 R>>>>/Contents 4 0 R>>");
        Obj($"<</Length {Content.Length}>>stream\n{Content}\nendstream ");
        Obj("<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>");
        var xref = pdf.Length;
        pdf.Append($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer<</Size {offsets.Count + 1}/Root 1 0 R>>\nstartxref\n{xref}\n%%EOF\n");
        return PdfDocument.Open(Encoding.Latin1.GetBytes(pdf.ToString()));
    }

    private static ContentStreamWalker NewWalker(PdfPage page, byte[] bytes)
    {
        var walker = new ContentStreamWalker(bytes, page);
        walker.PushResources(page.Resources!);
        return walker;
    }

    [Fact]
    public void ExecutingTheParsedOperators_MatchesWalkingTheBytes()
    {
        using var document = OneTextPage();
        var page = document.GetPage(1);
        var bytes = page.GetContentStreamBytes();

        var walked = new RecordingSink { Events = [] };
        NewWalker(page, bytes).Walk(ref walked);

        var parsed = new ContentStreamParser(bytes, page) { ComputeOperatorMetadata = false }.Parse();
        var executed = new RecordingSink { Events = [] };
        NewWalker(page, bytes).Execute(parsed.Operators, ref executed);

        walked.Events.Should().Contain(e => e.StartsWith("glyph W"), "fixture: the walk reached the text");
        walked.Events.Should().Contain("image 1", "fixture: the inline image is in the stream");
        executed.Events.Should().Equal(walked.Events);
    }

    [Fact]
    public void WalkersSharingAFontCache_BuildEachFontOnce_AndSeeTheSameGlyphs()
    {
        // #2386 step 2: the renderer runs one walker per form, pattern cell and Type 3 glyph
        // in a page render; they share one cache so a font's decode tables are built once.
        using var document = OneTextPage();
        var page = document.GetPage(1);
        var bytes = page.GetContentStreamBytes();
        var fonts = new ContentStreamWalker.FontCache();

        var first = new RecordingSink { Events = [] };
        var firstWalker = new ContentStreamWalker(bytes, page, fonts);
        firstWalker.PushResources(page.Resources!);
        firstWalker.Walk(ref first);
        var second = new RecordingSink { Events = [] };
        var secondWalker = new ContentStreamWalker(bytes, page, fonts);
        secondWalker.PushResources(page.Resources!);
        secondWalker.Walk(ref second);
        var unshared = new RecordingSink { Events = [] };
        NewWalker(page, bytes).Walk(ref unshared);

        fonts.DecoderBuilds.Should().Be(1, "one font, built once for both walkers");
        second.Events.Should().Equal(first.Events);
        first.Events.Should().Equal(unshared.Events, "sharing the cache changes nothing a sink sees");
    }

    [Fact]
    public void Execute_ObservesCancellation()
    {
        using var document = OneTextPage();
        var page = document.GetPage(1);
        var bytes = page.GetContentStreamBytes();
        var parsed = new ContentStreamParser(bytes, page) { ComputeOperatorMetadata = false }.Parse();
        using var cancelled = new System.Threading.CancellationTokenSource();
        cancelled.Cancel();
        var sink = new RecordingSink { Events = [] };
        var walker = NewWalker(page, bytes);

        var act = () => walker.Execute(parsed.Operators, ref sink, cancelled.Token);

        act.Should().Throw<System.OperationCanceledException>();
    }
}
