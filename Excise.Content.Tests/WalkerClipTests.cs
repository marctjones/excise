using System.Collections.Generic;
using AwesomeAssertions;
using Excise.Core.Content;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Xunit;

namespace Excise.Core.Tests.Content;

/// <summary>
/// #2386 step 6g: the walker records the clipping path (§8.5.4). The initial clip is the whole
/// page (Table 52; null here, CLAUDE.md rule 7); W/W* intersect after the painting operator.
/// The pixels are checked against MuPDF by the renderer's ClipAfterPaintTests.
/// </summary>
public class WalkerClipTests
{
    private static ContentStreamWalker WalkBytes(string content)
    {
        var walker = new ContentStreamWalker(System.Text.Encoding.ASCII.GetBytes(content));
        var sink = new NullSink();
        walker.Walk(ref sink);
        return walker;
    }

    [Fact]
    public void NoClip_IsTheWholePage()
    {
        WalkBytes("0 0 10 10 re f").Clip.Should().BeNull();
        WalkBytes("W 0 0 10 10 re").Clip.Should().BeNull("a pending W without a painting operator clips nothing");
    }

    [Fact]
    public void ReWn_RecordsTheRectangle_InUserSpace_WithTheCtm()
    {
        var clip = WalkBytes("2 0 0 2 5 5 cm 1 2 3 4 re W n").Clip!;
        clip.EvenOdd.Should().BeFalse();
        clip.Ctm.Should().Be(new ContentTransform(2, 0, 0, 2, 5, 5));
        clip.Verbs.Should().Equal(PathVerb.MoveTo, PathVerb.LineTo, PathVerb.LineTo, PathVerb.LineTo, PathVerb.Close);
        clip.Points.Should().Equal(1, 2, 4, 2, 4, 6, 1, 6);
        clip.Previous.Should().BeNull();
    }

    [Fact]
    public void Curves_AndALineWithoutAStart_AreRecordedAsTheSpecDefines()
    {
        var clip = WalkBytes("5 5 l 1 1 2 2 3 3 c 4 4 6 6 v 7 7 9 9 y h W* f").Clip!;
        clip.EvenOdd.Should().BeTrue();
        clip.Verbs.Should().Equal(PathVerb.MoveTo, PathVerb.CurveTo, PathVerb.CurveTo, PathVerb.CurveTo, PathVerb.Close);
        clip.Points.Should().Equal(
            5, 5,
            1, 1, 2, 2, 3, 3,
            3, 3, 4, 4, 6, 6, // v: first control point is the current point
            7, 7, 9, 9, 9, 9); // y: second control point is the end point
    }

    [Fact]
    public void Clips_Intersect_AndQRestores()
    {
        var walker = WalkBytes("0 0 10 10 re W n q 1 1 5 5 re W n Q");
        walker.Clip!.Points[0].Should().Be(0, "Q restores the outer clip");

        walker = WalkBytes("0 0 10 10 re W n 1 1 5 5 re W n");
        walker.Clip!.Points[0].Should().Be(1);
        walker.Clip.Previous!.Points[0].Should().Be(0);
    }

    [Fact]
    public void APaintWithoutW_ClearsThePath()
    {
        WalkBytes("0 0 10 10 re f W n").Clip.Should().BeNull("the f consumed the path; W n has none");
    }

    [Fact]
    public void ANestedFrame_BuildsItsOwnPath_AndKeepsTheOuterOne()
    {
        var walker = new ContentStreamWalker(System.Text.Encoding.ASCII.GetBytes("0 0 10 10 re W"));
        var sink = new NullSink();
        walker.Walk(ref sink);
        var frame = walker.EnterNested(null, null, fromIdentityCtm: false);
        walker.Execute(new ContentOperator("re", [new PdfInteger(50), new PdfInteger(50), new PdfInteger(1), new PdfInteger(1)]), ref sink);
        walker.Execute(new ContentOperator("f"), ref sink);
        walker.ExitNested(frame);
        var paint = new ContentOperator("n", []);
        walker.Execute(paint, ref sink);
        walker.Clip!.Points.Should().Equal(0, 0, 10, 0, 10, 10, 0, 10);
    }

    private struct NullSink : IContentStreamSink
    {
        public void OnOperator(string name, List<PdfObject> operands) { }
        public void OnGlyph(in WalkedGlyph glyph) { }
        public void OnInlineImage(PdfDictionary imageParams, byte[] imageData) { }
        public void OnTextShowBegin() { }
        public void OnStringBegin() { }
        public void OnStringEnd(int byteCount) { }
        public void OnTextShowEnd() { }
        public void OnTjAdjustment(double adjustment) { }
        public void OnUnexecutedOperands(string? keyword, List<PdfObject> operands) { }
        public void OnSkippedBytes(System.ReadOnlySpan<byte> skipped) { }
    }
}
