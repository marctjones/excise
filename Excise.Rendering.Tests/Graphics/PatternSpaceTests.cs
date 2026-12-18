using AwesomeAssertions;
using SkiaSharp;
using Xunit;
using static Excise.Rendering.Tests.Graphics.PatternSpaceFixtures;

namespace Excise.Rendering.Tests.Graphics;

/// <summary>
/// #2247 — §8.7.2 pattern space inside forms and soft-mask groups. The
/// expected pixels are what MuPDF and Ghostscript draw
/// (<see cref="PatternSpaceOracleTests"/> checks them live); they are pinned
/// here so the push gate sees a regression without the reference tools.
/// </summary>
[Trait("Kind", "Unit")]
public sealed class PatternSpaceTests
{
    private const int Tolerance = 6;

    private static readonly SKColor Masked = new(127, 76, 0);

    // Gradient column, top to bottom: black, mid grey, white (Ghostscript 87, MuPDF 84).
    private static readonly SKColor[] GreyColumn = [new(0, 0, 0), new(87, 87, 87), new(255, 255, 255)];

    // Mask column: mask 0 shows the white page, mask ~0.33 a light brown, mask 1 the fill.
    private static readonly SKColor[] MaskColumn = [new(255, 255, 255), new(211, 194, 168), Masked];

    [Theory]
    [InlineData("form-under-cm")]
    [InlineData("form-cm-inside")]
    [InlineData("pattern-in-tiling-cell")]
    [InlineData("form-matrix")]
    [InlineData("page-under-cm")]
    public void ShadingPatternMapsToTheParentStreamSpace(string fixture)
        => AssertColumn(fixture, GreyColumn);

    [Theory]
    [InlineData("mask-under-cm")]
    [InlineData("mask-cm-after-gs")]
    [InlineData("mask-group-matrix")]
    public void SoftMaskGroupPatternMapsToTheGsTimeGroupSpace(string fixture)
        => AssertColumn(fixture, MaskColumn);

    [Fact]
    public void TilingPatternCellsScaleWithTheForm()
    {
        using var excise = RenderWithExcise(Build("form-tiling"));
        // 100 pt cells: black lower-left quarter, white elsewhere.
        excise.GetPixel(25, 95).Should().Be(SKColors.Black);
        excise.GetPixel(75, 95).Should().Be(SKColors.White);
        excise.GetPixel(100, 0).Should().Be(SKColors.White);
    }

    private static void AssertColumn(string fixture, SKColor[] expected)
    {
        using var excise = RenderWithExcise(Build(fixture));
        for (var i = 0; i < Column.Length; i++)
        {
            var e = excise.GetPixel(Column[i].X, Column[i].Y);
            var want = expected[i];
            var distance = Math.Max(Math.Abs(e.Red - want.Red), Math.Max(Math.Abs(e.Green - want.Green), Math.Abs(e.Blue - want.Blue)));
            distance.Should().BeLessThanOrEqualTo(Tolerance, $"{fixture} at {Column[i]}: excise {e}, references {want} (#2247)");
        }
    }
}
