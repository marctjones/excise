using System;
using System.Collections.Generic;
using AwesomeAssertions;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Xunit;
using static Excise.Core.Tests.Text.Segmentation.FormXObjectRedactionTests;

namespace Excise.Core.Tests.Content;

/// <summary>
/// #2386 step 6h: a tiling pattern stamps thousands of cells, so the walker prepares the state
/// every cell of one paint starts from once (<see cref="ContentStreamWalker.PrepareTilingPatternCells"/>)
/// and reuses one state, entry and frame per nesting depth. These pin that a reused cell starts
/// exactly where a freshly built one does, whatever the cell before it did.
/// </summary>
public class WalkerTilingCellReuseTests
{
    private const string Resources =
        "/ColorSpace << /P1 [/Pattern] /CS1 /DeviceRGB >> /Pattern << /Pat 5 0 R >>";

    private static byte[] Page(string content, string cellMatrix = "2 0 0 2 5 7") => Build(
        [
            Obj("<< /Type /Catalog /Pages 2 0 R >>"),
            Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << {Resources} >> >>"),
            Stream("", content),
            Stream(
                $"/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 20 /YStep 20 /Matrix [{cellMatrix}] /Resources << >>",
                "1 0 0 rg 0 0 4 4 re f"),
        ]);

    private static (ContentStreamWalker Walker, PdfDocument Doc, PdfStream Pattern) Walk(string content)
    {
        var doc = PdfDocument.Open(Page(content));
        var page = doc.GetPage(1);
        var walker = new ContentStreamWalker(page.GetContentStreamBytes(), page);
        walker.PushResources(page.Resources!);
        var sink = new NullSink();
        walker.Walk(ref sink);
        return (walker, doc, (PdfStream)walker.ResolveResource("Pattern", "Pat")!);
    }

    private static void Run(ContentStreamWalker walker, string name, params PdfObject[] operands)
    {
        var sink = new NullSink();
        walker.Execute(new ContentOperator(name, new List<PdfObject>(operands)), ref sink);
    }

    [Fact]
    public void PreparedCells_StartWhereAFreshCellStarts_AtEveryOffset()
    {
        var (walker, doc, pattern) = Walk("3 0 0 3 0 0 cm 0.5 g /P1 cs /Pat scn 1 0 0 1 9 9 cm");
        using (doc)
        {
            var cells = walker.PrepareTilingPatternCells(pattern, stroking: false);
            foreach (var (x, y) in new[] { (0.0, 0.0), (20.0, 0.0), (20.0, 40.0) })
            {
                var fresh = walker.EnterTilingPatternCell(pattern, stroking: false, x, y);
                var freshCtm = walker.Ctm;
                var freshBase = walker.ContentStreamBase;
                var freshFill = walker.FillColor;
                walker.ExitNested(fresh);

                var reused = walker.EnterTilingPatternCell(cells, x, y);
                walker.Ctm.Should().Be(freshCtm);
                walker.ContentStreamBase.Should().Be(freshBase, "the cell's entry state is frozen at its own offset");
                walker.FillColor.Should().BeSameAs(freshFill);
                walker.ExitNested(reused);
            }

            walker.Ctm.Should().Be(new ContentTransform(3, 0, 0, 3, 27, 27), "exiting restores the paint's state");
        }
    }

    [Fact]
    public void AReusedCell_DoesNotInheritWhatThePreviousCellSet()
    {
        var (walker, doc, pattern) = Walk("/P1 cs /Pat scn");
        using (doc)
        {
            var cells = walker.PrepareTilingPatternCells(pattern, stroking: false);
            var first = walker.EnterTilingPatternCell(cells, 0, 0);
            Run(walker, "w", new PdfReal(7));
            Run(walker, "cm", new PdfInteger(1), new PdfInteger(0), new PdfInteger(0), new PdfInteger(1),
                new PdfInteger(50), new PdfInteger(60));
            Run(walker, "q");
            walker.ExitNested(first);

            var second = walker.EnterTilingPatternCell(cells, 20, 0);
            walker.LineWidth.Should().Be(1);
            walker.Ctm.Should().Be(new ContentTransform(2, 0, 0, 2, 45, 7), "T(20, 0) × /Matrix, not the first cell's cm");
            walker.ContentStreamBase.Should().Be(walker.Ctm);
            walker.ExitNested(second);
            walker.LineWidth.Should().Be(1);
        }
    }

    [Fact]
    public void ACellsEntryState_IsFrozenAtEntry_NotWhenFirstRead()
    {
        var (walker, doc, pattern) = Walk("/P1 cs /Pat scn");
        using (doc)
        {
            var cells = walker.PrepareTilingPatternCells(pattern, stroking: false);
            var frame = walker.EnterTilingPatternCell(cells, 20, 40);
            var entered = walker.Ctm;
            Run(walker, "cm", new PdfInteger(4), new PdfInteger(0), new PdfInteger(0), new PdfInteger(4),
                new PdfInteger(1), new PdfInteger(1));
            walker.ContentStreamBase.Should().Be(entered, "a cm inside the cell does not move its stream's start");
            walker.ExitNested(frame);
        }
    }

    [Fact]
    public void PreparedCells_AreEnteredOnlyAtThePaintTheyWerePreparedFor()
    {
        var (walker, doc, pattern) = Walk("/P1 cs /Pat scn");
        using (doc)
        {
            var cells = walker.PrepareTilingPatternCells(pattern, stroking: false);
            var form = walker.EnterNested(null, [2, 0, 0, 2, 0, 0], fromIdentityCtm: false);
            var act = () => walker.EnterTilingPatternCell(cells, 0, 0);
            act.Should().Throw<InvalidOperationException>("a form's state is not the paint's");
            walker.ExitNested(form);

            var (other, otherDoc, _) = Walk("/P1 cs /Pat scn");
            using (otherDoc)
            {
                var elsewhere = () => other.EnterTilingPatternCell(cells, 0, 0);
                elsewhere.Should().Throw<InvalidOperationException>();
            }

            var frame = walker.EnterTilingPatternCell(cells, 0, 0);
            walker.ExitNested(frame);
        }
    }

    [Fact]
    public void NestedFramesAtOneDepth_EachRestoreTheirOwnOuterState()
    {
        var (walker, doc, pattern) = Walk("/P1 cs /Pat scn");
        using (doc)
        {
            var outer = walker.EnterNested(null, [2, 0, 0, 2, 0, 0], fromIdentityCtm: false);
            var cells = walker.PrepareTilingPatternCells(pattern, stroking: false);
            var cell = walker.EnterTilingPatternCell(cells, 0, 0);
            walker.ExitNested(cell);
            walker.Ctm.Should().Be(new ContentTransform(2, 0, 0, 2, 0, 0));
            walker.ExitNested(outer);
            walker.Ctm.Should().Be(ContentTransform.Identity);

            var again = walker.EnterNested(null, [3, 0, 0, 3, 0, 0], fromIdentityCtm: false);
            walker.Ctm.Should().Be(new ContentTransform(3, 0, 0, 3, 0, 0));
            walker.ExitNested(again);
            walker.Ctm.Should().Be(ContentTransform.Identity);
        }
    }

    [Fact]
    public void AColourOperator_ExecutedAgain_GivesTheSameSetting_UnlessWhatItReadsChanged()
    {
        var (walker, doc, _) = Walk("");
        using (doc)
        {
            var sink = new NullSink();
            var rgb = new ContentOperator("rg", new List<PdfObject> { new PdfInteger(1), new PdfInteger(0), new PdfInteger(0) });
            walker.Execute(rgb, ref sink);
            var first = walker.FillColor;
            Run(walker, "g", new PdfReal(0.5));
            walker.Execute(rgb, ref sink);
            walker.FillColor.Should().BeSameAs(first, "a device colour depends on its operands alone");

            var space = new ContentOperator("cs", new List<PdfObject> { new PdfName("CS1") });
            var components = new ContentOperator("sc", new List<PdfObject> { new PdfReal(0.1), new PdfReal(0.2), new PdfReal(0.3) });
            walker.Execute(space, ref sink);
            var spaceSetting = walker.FillColor;
            walker.Execute(components, ref sink);
            var componentSetting = walker.FillColor;
            walker.Execute(components, ref sink);
            walker.FillColor.Should().NotBeSameAs(componentSetting, "it now replaces a different colour");
            walker.FillColor.Previous.Should().BeSameAs(componentSetting);

            walker.Execute(rgb, ref sink);
            walker.Execute(space, ref sink);
            walker.FillColor.Should().BeSameAs(spaceSetting, "the same colour replaced under the same resources");

            var form = walker.EnterNested(new PdfDictionary(), null, fromIdentityCtm: false);
            Run(walker, "rg", new PdfInteger(1), new PdfInteger(0), new PdfInteger(0));
            walker.Execute(space, ref sink);
            walker.FillColor.Resources.Should().NotBeSameAs(doc.GetPage(1).Resources,
                "a colour space name resolves through the resources in scope when it is set");
            walker.ExitNested(form);
        }
    }

    [Theory]
    [InlineData("0 0 10 10 re f", false)]
    [InlineData("0 0 10 10 re W n", true)]
    [InlineData("q 0 0 10 10 re W* n Q", true)]
    [InlineData("BT /F1 12 Tf (W) Tj ET", false)]
    public void ContentStream_KnowsWhetherItClips(string content, bool clips)
    {
        var parsed = new ContentStreamParser(System.Text.Encoding.ASCII.GetBytes(content), null).Parse();
        parsed.SetsClip.Should().Be(clips);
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
