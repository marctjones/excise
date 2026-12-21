using System.Collections.Generic;
using AwesomeAssertions;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Xunit;
using static Excise.Core.Tests.Text.Segmentation.FormXObjectRedactionTests;

namespace Excise.Core.Tests.Content;

/// <summary>
/// #2386 step 6f: the walker's compositing state (§11.6.4 alpha constants, §11.3.5 blend mode,
/// §8.6.7 overprint) and what a transparency group and a tiling cell start with. Initial values
/// are Table 52's (CLAUDE.md rule 7): alpha 1, Normal, overprint off, OPM 0.
/// </summary>
public class WalkerCompositingTests
{
    private const string GStates =
        "/ExtGState << /Half << /ca 0.5 /CA 0.25 /BM /Multiply >> /Over << /OP true /OPM 1 >> " +
        "/FillOnly << /op true >> /Big << /ca 3 /CA -1 >> /Mask << /SMask << /S /Alpha /G 9 0 R >> >> /NoMask << /SMask /None >> >>";

    private static (ContentStreamWalker Walker, PdfDocument Doc) Walk(string content, params byte[][] more)
    {
        var pdf = Build(
        [
            Obj("<< /Type /Catalog /Pages 2 0 R >>"),
            Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << {GStates} " +
                "/ColorSpace << /P1 [/Pattern /DeviceRGB] >> /Pattern << /Pat 5 0 R /Col 6 0 R >> >> >>"),
            Stream("", content),
            Stream("/PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 10 10] /XStep 20 /YStep 20 /Resources << >>", "0 0 4 4 re f"),
            Stream("/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 20 /YStep 20 /Resources << >>", "0 0 4 4 re f"),
            .. more,
        ]);
        var doc = PdfDocument.Open(pdf);
        var page = doc.GetPage(1);
        var walker = new ContentStreamWalker(page.GetContentStreamBytes(), page);
        walker.PushResources(page.Resources!);
        var sink = new NullSink();
        walker.Walk(ref sink);
        return (walker, doc);
    }

    [Fact]
    public void InitialCompositing_IsTable52s()
    {
        var (walker, doc) = Walk("");
        using (doc)
        {
            walker.FillAlpha.Should().Be(1);
            walker.StrokeAlpha.Should().Be(1);
            walker.BlendMode.Should().Be("Normal");
            walker.FillOverprint.Should().BeFalse();
            walker.StrokeOverprint.Should().BeFalse();
            walker.OverprintMode.Should().Be(0);
        }
    }

    [Fact]
    public void ExtGState_SetsAlphaAndBlend_AndAlphaIsClamped()
    {
        var (walker, doc) = Walk("/Half gs");
        using (doc)
        {
            walker.FillAlpha.Should().Be(0.5);
            walker.StrokeAlpha.Should().Be(0.25);
            walker.BlendMode.Should().Be("Multiply");
        }

        (walker, doc) = Walk("/Big gs");
        using (doc)
        {
            walker.FillAlpha.Should().Be(1);
            walker.StrokeAlpha.Should().Be(0);
        }
    }

    [Fact]
    public void OP_SetsBothFlags_WithoutOp_AndOpmPersists()
    {
        var (walker, doc) = Walk("/Over gs");
        using (doc)
        {
            walker.StrokeOverprint.Should().BeTrue();
            walker.FillOverprint.Should().BeTrue("Table 58: op defaults to OP's value in the same dictionary");
            walker.OverprintMode.Should().Be(1);
        }

        (walker, doc) = Walk("/FillOnly gs");
        using (doc)
        {
            walker.FillOverprint.Should().BeTrue();
            walker.StrokeOverprint.Should().BeFalse();
        }
    }

    [Fact]
    public void TransparencyGroup_StartsAtNormalAlphaOne_AndRestoresTheInvocation()
    {
        var (walker, doc) = Walk("/Half gs /Mask gs");
        using (doc)
        {
            var frame = walker.EnterTransparencyGroup(null, [2, 0, 0, 2, 0, 0]);
            walker.FillAlpha.Should().Be(1);
            walker.StrokeAlpha.Should().Be(1);
            walker.BlendMode.Should().Be("Normal");
            walker.Ctm.A.Should().Be(2);
            walker.ExitNested(frame);
            walker.FillAlpha.Should().Be(0.5);
            walker.BlendMode.Should().Be("Multiply");
        }
    }

    [Fact]
    public void ColouredFillCell_KeepsThePaintsCompositing()
    {
        var (walker, doc) = Walk("/Half gs /Over gs /P1 cs /Col scn");
        using (doc)
        {
            var frame = walker.EnterTilingPatternCell((PdfStream)walker.ResolveResource("Pattern", "Col")!, stroking: false, 0, 0);
            walker.FillAlpha.Should().Be(0.5);
            walker.StrokeAlpha.Should().Be(0.25);
            walker.BlendMode.Should().Be("Multiply");
            walker.FillOverprint.Should().BeTrue();
            walker.ExitNested(frame);
        }
    }

    [Fact]
    public void StrokeCell_AndUncolouredCell_PaintWithThePaintedSidesAlpha()
    {
        var (walker, doc) = Walk("/Half gs /P1 CS /Col SCN /P1 cs 1 0 0 /Pat scn");
        using (doc)
        {
            var stroke = walker.EnterTilingPatternCell((PdfStream)walker.ResolveResource("Pattern", "Col")!, stroking: true, 0, 0);
            walker.FillAlpha.Should().Be(0.25, "the stroke's /CA applies to everything its pattern paints");
            walker.StrokeAlpha.Should().Be(0.25);
            walker.ExitNested(stroke);

            var fill = walker.EnterTilingPatternCell((PdfStream)walker.ResolveResource("Pattern", "Pat")!, stroking: false, 0, 0);
            walker.FillAlpha.Should().Be(0.5);
            walker.StrokeAlpha.Should().Be(0.5, "an uncoloured cell paints both sides with the selection's alpha");
            walker.ExitNested(fill);
        }
    }

    [Fact]
    public void SoftMask_RemembersTheGsTimeCtmAndTextState_AndNoneClearsIt()
    {
        var (walker, doc) = Walk("BT 5 Tc ET q 2 0 0 2 3 4 cm /Mask gs 1 0 0 1 9 9 cm BT 7 Tc ET");
        using (doc)
        {
            var mask = walker.SoftMask!;
            mask.Ctm.Should().Be(new Excise.Core.Graphics.ContentTransform(2, 0, 0, 2, 3, 4));
            mask.Text.CharSpacing.Should().Be(5, "the text state at the gs (#2432)");

            var frame = walker.EnterSoftMaskGroup(null, [1, 0, 0, 1, 10, 0]);
            walker.Ctm.Should().Be(new Excise.Core.Graphics.ContentTransform(2, 0, 0, 2, 23, 4));
            walker.SoftMask.Should().BeNull("the mask's own group is not masked");
            walker.FillAlpha.Should().Be(1);
            walker.ExitNested(frame);
            walker.SoftMask.Should().BeSameAs(mask);
        }

        (walker, doc) = Walk("/Mask gs /NoMask gs");
        using (doc)
            walker.SoftMask.Should().BeNull("/SMask /None removes the mask");
    }

    [Fact]
    public void SoftMaskGroup_WithoutAMask_EntersAsATransparencyGroup()
    {
        var (walker, doc) = Walk("/Half gs");
        using (doc)
        {
            var frame = walker.EnterSoftMaskGroup(null, null);
            walker.FillAlpha.Should().Be(1);
            walker.BlendMode.Should().Be("Normal");
            walker.ExitNested(frame);
        }
    }

    [Fact]
    public void StrokeCell_DropsTheSoftMask_FillCellKeepsIt()
    {
        var (walker, doc) = Walk("/Mask gs /P1 CS /Col SCN /P1 cs /Col scn");
        using (doc)
        {
            var pattern = (PdfStream)walker.ResolveResource("Pattern", "Col")!;
            var stroke = walker.EnterTilingPatternCell(pattern, stroking: true, 0, 0);
            walker.SoftMask.Should().BeNull("a stroke's mask applies once, to the finished stroke");
            walker.ExitNested(stroke);
            var fill = walker.EnterTilingPatternCell(pattern, stroking: false, 0, 0);
            walker.SoftMask.Should().NotBeNull();
            walker.ExitNested(fill);
        }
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
