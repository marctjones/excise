using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Text;

namespace Excise.Core.Tests.Redaction;

/// <summary>The boxes a redaction works with, computed from letters alone.</summary>
public class RedactionBoxesTests
{
    private const double Size = 12;

    /// <summary>One upright glyph per character, 10 wide and 12 high.</summary>
    private static List<Letter> Line(string text, double x = 100, double y = 700, double fontSize = Size) => text
        .Select((c, i) => new Letter(
            c.ToString(), new PdfRectangle(x + i * 10, y, x + (i + 1) * 10, y + 12), fontSize, "F", x + i * 10, y, 10, c))
        .ToList();

    /// <summary>The same glyphs on a line that runs up the page from (100, 100).</summary>
    private static List<Letter> UpwardLine(string text) => text
        .Select((c, i) => new Letter(
            c.ToString(), new PdfRectangle(88, 100 + i * 10, 100, 110 + i * 10), Size, "F", 100, 100 + i * 10, 10, c)
        { BaselineAngle = Math.PI / 2 })
        .ToList();

    private static PdfRectangle BoxOf(List<Letter> line) => RedactionBoxes.BoundingBoxOf(line);

    [Fact]
    public void TheBoxOfAMatch_ReachesItsLowestAndHighestGlyph_WhicheverTheyAre()
    {
        // A drop and a raised, larger glyph in the middle: neither end of the match sets the height.
        List<Letter> match =
        [
            .. Line("a"),
            new Letter("g", new PdfRectangle(110, 694, 120, 708), Size, "F", 110, 700, 10, 'g'),
            new Letter("H", new PdfRectangle(120, 702, 130, 726), Size * 2, "F", 120, 702, 10, 'H'),
            .. Line("b", x: 130),
        ];

        BoxOf(match).Should().Be(new PdfRectangle(100, 694, 140, 726));
    }

    [Fact]
    public void TheRemovalArea_IsTheCentreline_SoTightLeadingDoesNotTakeTheNextLine()
    {
        var line = Line("abc");
        var below = Line("xyz", y: 691);   // overlaps the line above by 3
        var area = RedactionBoxes.GlyphAreaOf(line, BoxOf(line), GlyphRemovalStrategy.AnyOverlap);

        line.Should().OnlyContain(l => GlyphRemovalStrategy.AnyOverlap.Selects(l, area));
        below.Should().OnlyContain(l => !GlyphRemovalStrategy.AnyOverlap.Selects(l, area));
    }

    [Fact]
    public void TheRemovalArea_IsTheWholeBox_WhenAGlyphMustBeFullyContained()
    {
        var line = Line("abc");
        var area = RedactionBoxes.GlyphAreaOf(line, BoxOf(line), GlyphRemovalStrategy.FullyContained);

        area.Box.Should().Be(BoxOf(line));
        line.Should().OnlyContain(l => GlyphRemovalStrategy.FullyContained.Selects(l, area));
    }

    [Theory]
    [InlineData("Jo")]
    [InlineData("Maximilian")]
    public void TheFixedMarker_IsTwoEmsWide_WhateverWasRemoved(string name)
    {
        var line = Line(name);

        RedactionBoxes.FixedMarkerBoxFor(BoxOf(line), line).Should().Be(new PdfRectangle(100, 700, 124, 712));
        RedactionBoxes.FixedMarkerLength(line).Should().Be(24);
    }

    [Fact]
    public void TheFixedMarker_LiesAlongATurnedLine()
    {
        var line = UpwardLine("secret");

        RedactionBoxes.FixedMarkerBoxFor(BoxOf(line), line).Should().Be(new PdfRectangle(88, 100, 100, 124));
    }

    [Fact]
    public void AnEm_IsTheRenderedSize_WhenTheTextMatrixCarriesTheScale() =>
        RedactionBoxes.RenderedEm(Line("abc", fontSize: 1)).Should().Be(12, "`/F1 1 Tf` with a 12 pt Tm draws 12 pt text");

    [Fact]
    public void TheOvershootBox_IsWidenedToAWholeEm_OnTheRightFirst()
    {
        var line = Line("abc");   // 30 wide

        RedactionBoxes.OvershootBoxFor(BoxOf(line), line, line, new PdfRectangle(0, 0, 612, 792))
            .Should().Be(new PdfRectangle(100, 700, 136, 712));
    }

    [Fact]
    public void TheOvershootBox_StopsShortOfTheTextThatStays()
    {
        var line = Line("abc");
        var all = Line("x", x: 90).Concat(line).Concat(Line("y", x: 133)).ToList();

        var box = RedactionBoxes.OvershootBoxFor(BoxOf(line), line, all, new PdfRectangle(0, 0, 612, 792));

        box.Left.Should().Be(100, "a glyph touches it there");
        box.Right.Should().BeGreaterThan(130).And.BeLessThan(133);
    }

    [Theory]
    [InlineData(100, 130)]
    [InlineData(100, 95)]
    public void TheExtentAlongAnUprightLine_IsHowFarTheAreaReachesPastItsStart(double start, double right) =>
        RedactionBoxes.ExtentAlongLine(new PdfRectangle(50, 700, right, 712), Line("abc", x: start)).Should().Be(right - start);
}
