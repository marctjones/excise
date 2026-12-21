using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Xunit;
using static Excise.Core.Tests.Text.Segmentation.FormXObjectRedactionTests;

namespace Excise.Core.Tests.Content;

/// <summary>
/// #2386 step 6e: the walker records each side's colour as the stream set it, for the renderer
/// to convert. The pixels these settings convert to are checked against mutool by the renderer's
/// pdf.js comparison; these pin what the walker records, including the §8.6.8 initial colour
/// (CLAUDE.md rule 7) and the colours a tiling cell starts with.
/// </summary>
public class WalkerColorSettingTests
{
    private static ContentStreamWalker WalkBytes(string content)
    {
        var walker = new ContentStreamWalker(System.Text.Encoding.ASCII.GetBytes(content));
        var sink = new NullSink();
        walker.Walk(ref sink);
        return walker;
    }

    private static double[] Numbers(ColorSetting setting) =>
        setting.Operands!.Where(o => o is not PdfName).Select(o => o.GetNumber()).ToArray();

    [Fact]
    public void InitialColour_IsDeviceGrayBlack_OnBothSides()
    {
        var walker = WalkBytes("");
        walker.FillColor.Should().BeSameAs(ColorSetting.Initial);
        walker.StrokeColor.Should().BeSameAs(ColorSetting.Initial);
        ColorSetting.Initial.Space.Should().Be("DeviceGray");
        Numbers(ColorSetting.Initial).Should().Equal(0);
    }

    [Fact]
    public void DeviceOperators_RecordTheirSpaceAndComponents_PerSide()
    {
        var walker = WalkBytes("0.5 g 1 0 0 RG");
        walker.FillColor.Kind.Should().Be(ColorSettingKind.Device);
        walker.FillColor.Space.Should().Be("DeviceGray");
        Numbers(walker.FillColor).Should().Equal(0.5);
        walker.StrokeColor.Space.Should().Be("DeviceRGB");
        Numbers(walker.StrokeColor).Should().Equal(1, 0, 0);

        walker = WalkBytes("0 0 0 1 k 0 1 0 0 K");
        walker.FillColor.Space.Should().Be("DeviceCMYK");
        Numbers(walker.StrokeColor).Should().Equal(0, 1, 0, 0);
    }

    [Fact]
    public void ColourSpaceThenComponents_RecordTheSpace_AndKeepWhatTheyReplaced()
    {
        var walker = WalkBytes("0.25 g /CS1 cs 0.1 0.2 0.3 sc");
        var components = walker.FillColor;
        components.Kind.Should().Be(ColorSettingKind.Components);
        components.Space.Should().Be("CS1");
        Numbers(components).Should().Equal(0.1, 0.2, 0.3);

        var space = components.Previous!;
        space.Kind.Should().Be(ColorSettingKind.Space);
        space.Space.Should().Be("CS1");
        space.Operands.Should().BeNull();
        Numbers(space.Previous!).Should().Equal([0.25], "a reader keeps this colour if the sc does not convert");
    }

    [Fact]
    public void TooFewOperands_LeaveTheColourAsItWas()
    {
        var walker = WalkBytes("0.5 g 1 0 rg 0 0 k");
        walker.FillColor.Space.Should().Be("DeviceGray");
        Numbers(walker.FillColor).Should().Equal(0.5);
    }

    [Fact]
    public void QRestoresTheColour()
    {
        var walker = WalkBytes("0.5 g q 1 0 0 rg Q");
        Numbers(walker.FillColor).Should().Equal(0.5);
    }

    [Fact]
    public void FallbackChain_IsBounded()
    {
        var walker = WalkBytes("/CS1 cs " + string.Concat(Enumerable.Repeat("0.5 sc ", 50)));
        var depth = 0;
        for (var s = walker.FillColor; s.Previous != null; s = s.Previous)
            depth++;
        depth.Should().BeLessThanOrEqualTo(9, "a page of malformed colour operators must not keep every one alive");
    }

    [Fact]
    public void ADerivedSetting_DropsWhatItReplaced_FromTheNextOne()
    {
        var walker = WalkBytes("/CS1 cs 0.5 sc");
        walker.FillColor.Derived = "converted";
        var next = new ColorSetting(ColorSettingKind.Components, "CS1", [new PdfReal(0.7)], walker.FillColor, null);
        next.Previous!.Previous.Should().BeNull();
        next.Previous.Derived.Should().Be("converted");
    }

    // ---- tiling cells -------------------------------------------------------------

    private const string PatternResources = "/ColorSpace << /P1 [/Pattern /DeviceRGB] >> /Pattern << /Pat 5 0 R >>";

    private static (ColorSetting Fill, ColorSetting Stroke) CellColours(string page, int paintType, bool stroking)
    {
        var pdf = Build(
        [
            Obj("<< /Type /Catalog /Pages 2 0 R >>"),
            Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << {PatternResources} >> >>"),
            Stream("", page),
            Stream($"/PatternType 1 /PaintType {paintType} /TilingType 1 /BBox [0 0 10 10] /XStep 20 /YStep 20 /Resources << >>",
                "0 0 4 4 re f"),
        ]);
        using var doc = PdfDocument.Open(pdf);
        var p = doc.GetPage(1);
        var walker = new ContentStreamWalker(p.GetContentStreamBytes(), p);
        walker.PushResources(p.Resources!);
        var sink = new NullSink();
        walker.Walk(ref sink);
        var pattern = (PdfStream)walker.ResolveResource("Pattern", "Pat")!;
        var frame = walker.EnterTilingPatternCell(pattern, stroking, 0, 0);
        var colours = (walker.FillColor, walker.StrokeColor);
        walker.ExitNested(frame);
        return colours;
    }

    [Fact]
    public void UncolouredCell_PaintsBothSidesWithTheSelectionsTint()
    {
        var (fill, stroke) = CellColours("0.2 G /P1 cs 0 0 1 /Pat scn", paintType: 2, stroking: false);
        fill.Should().BeSameAs(stroke);
        fill.Kind.Should().Be(ColorSettingKind.Tint);
        Numbers(fill).Should().Equal(0, 0, 1);
    }

    [Fact]
    public void UncolouredStrokeCell_TakesTheStrokeSelectionsTint()
    {
        var (fill, _) = CellColours("/P1 CS 1 0 0 /Pat SCN", paintType: 2, stroking: true);
        Numbers(fill).Should().Equal(1, 0, 0);
    }

    [Fact]
    public void ColouredFillCell_StartsItsFillFromTheStreamsStart_AndKeepsThePaintsStroke()
    {
        var (fill, stroke) = CellColours("0.2 G /P1 cs /Pat scn", paintType: 1, stroking: false);
        fill.Should().BeSameAs(ColorSetting.Initial, "the page started black");
        Numbers(stroke).Should().Equal(0.2);
    }

    [Fact]
    public void ColouredStrokeCell_StartsItsStrokeFromTheStreamsStart_AndKeepsThePaintsFill()
    {
        var (fill, stroke) = CellColours("0.7 g /P1 CS /Pat SCN", paintType: 1, stroking: true);
        stroke.Should().BeSameAs(ColorSetting.Initial);
        Numbers(fill).Should().Equal(0.7);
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
