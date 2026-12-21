using AwesomeAssertions;
using Excise.RenderTools;
using SkiaSharp;
using Xunit;

using RenderProgram = Excise.RenderTools.Program;

namespace Excise.Cli.Tests;

/// <summary>The judging rules of bench/run-render-step-compare.sh (#2386).</summary>
public class RenderStepCompareTests
{
    [Theory]
    [InlineData(10.0, 9.0, "TOWARD")]
    [InlineData(10.0, 11.0, "AWAY")]
    [InlineData(10.0, 10.1, "SAME")]   // under 2% of the base distance: antialiasing noise
    [InlineData(1.0, 0.97, "SAME")]    // under the 0.05/255 floor
    [InlineData(1.0, 0.9, "TOWARD")]
    public void StepDirection_NeedsARealMoveToCount(double baseMae, double headMae, string expected)
        => RenderProgram.StepDirection(baseMae, headMae).Should().Be(expected);

    [Fact]
    public void StepPageVerdict_AnyAwayNeedsReview()
    {
        RenderProgram.StepPageVerdict(new[] { "TOWARD", "TOWARD", "TOWARD" }, false).Should().Be("TOWARD_ALL");
        RenderProgram.StepPageVerdict(new[] { "TOWARD", "SAME", "TOWARD" }, false).Should().Be("TOWARD_SOME");
        RenderProgram.StepPageVerdict(new[] { "TOWARD", "AWAY", "TOWARD" }, false).Should().Be("MIXED");
        RenderProgram.StepPageVerdict(new[] { "SAME", "AWAY" }, false).Should().Be("AWAY");
        RenderProgram.StepPageVerdict(new[] { "SAME", "SAME" }, false).Should().Be("SAME_DISTANCE");
        RenderProgram.StepPageVerdict(Array.Empty<string>(), false).Should().Be("CHANGED_NO_ORACLE");
        RenderProgram.StepPageVerdict(new[] { "TOWARD" }, true).Should().Be("SIZE_CHANGED");

        RenderProgram.StepVerdictRank("AWAY").Should().BeLessThan(RenderProgram.StepVerdictRank("TOWARD_ALL"));
        RenderProgram.StepVerdictRank("HEAD_FAILED").Should().BeLessThan(RenderProgram.StepVerdictRank("AWAY"));
    }

    [Fact]
    public void StepImage_DiffBoxesTheChangeAndRegionErrorIgnoresTheRest()
    {
        using var white = Solid(20, 10, SKColors.White);
        using var marked = Solid(20, 10, SKColors.White);
        marked.SetPixel(5, 3, SKColors.Black);
        marked.SetPixel(7, 6, new SKColor(250, 250, 250));

        var a = StepImage.From(white, 20, 10);
        var b = StepImage.From(marked, 20, 10);
        var change = StepImage.Diff(a, b);

        change.ChangedPixels.Should().Be(2);
        change.VisiblyChangedPixels.Should().Be(1);
        change.MaxDelta.Should().Be(255);
        change.Box.Should().Be(new SKRectI(5, 3, 8, 7));
        StepImage.MeanAbsoluteError(a, b, change.Box).Should().BeApproximately((255.0 * 3 + 5 * 3) / (12 * 3), 1e-9);
        StepImage.MeanAbsoluteError(a, b, null).Should().BeLessThan(StepImage.MeanAbsoluteError(a, b, change.Box));
        StepImage.Diff(a, a).Box.Should().BeNull();
    }

    [Fact]
    public void ParseStepOracles_AcceptsAliasesAndRejectsUnknownTools()
    {
        RenderProgram.ParseStepOracles("mutool, poppler,pdfium").Should().Equal("mutool", "pdftocairo", "pdfium");
        RenderProgram.ParseStepOracles("none").Should().BeEmpty();
        var act = () => RenderProgram.ParseStepOracles("pdfbox");
        act.Should().Throw<ArgumentException>();
    }

    private static SKBitmap Solid(int width, int height, SKColor color)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bitmap.Erase(color);
        return bitmap;
    }
}
