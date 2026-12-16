using AwesomeAssertions;
using SkiaSharp;
using Xunit;
using RenderProgram = Excise.RenderTools.Program;

namespace Excise.Cli.Tests;

/// <summary>
/// The perceptual page comparison (#2189). Each case builds the bitmaps it judges, so the
/// expected verdict is set by construction rather than read back from the scanner.
/// </summary>
public class PerceptualQualityTests
{
    private const int W = 200, H = 160;

    private static SKBitmap Page(Action<SKCanvas> draw)
    {
        var bmp = new SKBitmap(new SKImageInfo(W, H, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.White);
        draw(canvas);
        return bmp;
    }

    private static Action<SKCanvas> Box(SKColor colour, float x = 40, float y = 40) => c =>
    {
        using var paint = new SKPaint { Color = colour };
        c.DrawRect(x, y, 80, 60, paint);
    };

    private static RenderProgram.PerceptualMetrics Compare(SKBitmap a, SKBitmap b) =>
        RenderProgram.ComparePerceptual(
            RenderProgram.NormalizeOnWhite(a, W, H), RenderProgram.NormalizeOnWhite(b, W, H), W, H);

    [Fact]
    public void IdenticalPages_HaveNoDifference()
    {
        using var a = Page(Box(new SKColor(30, 90, 160)));
        using var b = Page(Box(new SKColor(30, 90, 160)));
        var m = Compare(a, b);
        m.InkDifference.Should().Be(0);
        m.ColourDifference.Should().Be(0);
        m.MarkedBlocks.Should().BeGreaterThan(0);
    }

    [Fact]
    public void ColourCastUnderThePerChannelTolerance_IsSeenAsColourDifference()
    {
        // 40 levels in each channel passes the 64/255 per-pixel rule, and is a clearly visible
        // shift (ΔE about 17): the case #2171's pages showed.
        using var a = Page(Box(new SKColor(30, 90, 160)));
        using var b = Page(Box(new SKColor(70, 130, 200)));
        var m = Compare(a, b);
        m.InkDifference.Should().Be(0);
        m.ColourDifference.Should().BeGreaterThan(0.8); // partial edge blocks are diluted by white
    }

    [Fact]
    public void MovedInk_IsSeenAsInkDifference_MeasuredAgainstTheInkedArea()
    {
        using var a = Page(Box(SKColors.Black, x: 40));
        using var b = Page(Box(SKColors.Black, x: 60));
        var m = Compare(a, b);
        // 20 of 100 inked columns differ on each side: 40 of 100 columns of the union.
        m.InkDifference.Should().BeInRange(0.3, 0.5);
    }

    [Fact]
    public void Verdict_FlagsOnlyWhatExceedsBothTheFloorAndTheReferenceSpread()
    {
        RenderProgram.PerceptualVerdict(ink: 0.05, inkSpread: 0.01, colour: 0.01, colourSpread: 0)
            .Should().Be("OK");
        RenderProgram.PerceptualVerdict(ink: 0.30, inkSpread: 0.01, colour: 0.01, colourSpread: 0)
            .Should().Be("INK_DIFF");
        // The references disagree among themselves by 20%; excise at 30% is within twice that.
        RenderProgram.PerceptualVerdict(ink: 0.30, inkSpread: 0.20, colour: 0.01, colourSpread: 0)
            .Should().Be("OK");
        RenderProgram.PerceptualVerdict(ink: 0.01, inkSpread: 0, colour: 0.50, colourSpread: 0.01)
            .Should().Be("COLOUR_DIFF");
    }

    [Fact]
    public void SrgbToLab_MatchesReferenceValues()
    {
        var white = RenderProgram.SrgbToLab(255, 255, 255);
        white.L.Should().BeApproximately(100, 0.01);
        white.A.Should().BeApproximately(0, 0.01);
        // sRGB red is L* 53.24, a* 80.09, b* 67.20 (D65).
        var red = RenderProgram.SrgbToLab(255, 0, 0);
        red.L.Should().BeApproximately(53.24, 0.05);
        red.A.Should().BeApproximately(80.09, 0.1);
        red.B.Should().BeApproximately(67.20, 0.1);
    }
}
