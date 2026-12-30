using AwesomeAssertions;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Text;

namespace Excise.Core.Tests.Redaction;

/// <summary>The choosing half of the glyph pass, alone: which text blocks there are, and which glyphs go.</summary>
public class GlyphSelectionTests
{
    private static ContentOperator Op(string name) => new(name);

    private static ContentOperator Show(string text) =>
        new("Tj", new PdfObject[] { new PdfString(text) }) { TextContent = text };

    private static List<Letter> Line(string text, double x = 100, double width = 10) => text
        .Select((c, i) => new Letter(
            c.ToString(), new PdfRectangle(x + i * width, 700, x + (i + 1) * width, 712), 12, "F", x + i * width, 700, width, c))
        .ToList();

    private static IEnumerable<(int, int, bool, bool)> Blocks(params ContentOperator[] operations) =>
        TextObjectRange.FindAll(operations).Select(b => (b.BtIndex, b.EtIndex, b.ImplicitEnd, b.Orphan));

    [Fact]
    public void ABlock_RunsFromBtToEt() =>
        Blocks(Op("q"), Op("BT"), Show("a"), Op("ET"), Op("Q")).Should().Equal((1, 3, false, false));

    [Fact]
    public void ASecondBt_EndsTheOpenBlock() =>
        Blocks(Op("BT"), Show("a"), Op("BT"), Show("b"), Op("ET"))
            .Should().Equal((0, 1, true, false), (2, 4, false, false));

    [Fact]
    public void ABlockWithoutEt_RunsToTheEnd() =>
        Blocks(Op("BT"), Show("a"), Op("Q")).Should().Equal((0, 2, true, false));

    [Fact]
    public void AShowOutsideEveryBlock_IsABlockOfItsOwn() =>
        Blocks(Show("a"), Op("BT"), Op("ET"), Show("b"))
            .Should().Equal((0, 0, false, true), (1, 2, false, false), (3, 3, false, true));

    private static GlyphSelection Select(
        IReadOnlyList<ContentOperator> operations, List<Letter> letters, GlyphRemovalStrategy strategy, params PdfRectangle[] areas) =>
        new(operations, TextObjectRange.FindAll(operations), letters, GlyphArea.Of(areas), strategy, new LetterFinder());

    [Theory]
    // The area covers all of B and a fifth of A and C.
    [InlineData(GlyphRemovalStrategy.AnyOverlap, "ABC")]
    [InlineData(GlyphRemovalStrategy.CenterPoint, "B")]
    [InlineData(GlyphRemovalStrategy.FullyContained, "B")]
    public void TheStrategy_DecidesWhichGlyphsGo(GlyphRemovalStrategy strategy, string removed)
    {
        var operations = new[] { Op("BT"), Show("ABCD"), Op("ET") };

        var selection = Select(operations, Line("ABCD"), strategy, new PdfRectangle(108, 690, 122, 720));

        var removal = selection.Removals.Should().ContainSingle().Subject;
        removal.Index.Should().Be(1);
        removal.Matches.Should().HaveCount(4, "the letters that stay are needed to rebuild the operator");
        string.Concat(removal.ToRemove.Select(m => m.Letter.Value)).Should().Be(removed);
        selection.At(1).Should().BeSameAs(removal);
        selection.At(0).Should().BeNull();
    }

    [Fact]
    public void Removals_AreInStreamOrder_AndLeaveOutWhatNoAreaReaches()
    {
        var letters = Line("AB").Concat(Line("CD", 200)).Concat(Line("EF", 300)).ToList();
        var operations = new[] { Op("BT"), Show("AB"), Op("ET"), Show("CD"), Op("BT"), Show("EF"), Op("ET") };

        var selection = Select(operations, letters, GlyphRemovalStrategy.AnyOverlap,
            new PdfRectangle(301, 700, 305, 712), new PdfRectangle(101, 700, 105, 712));

        selection.Removals.Select(r => r.Index).Should().Equal(1, 5);
    }
}
