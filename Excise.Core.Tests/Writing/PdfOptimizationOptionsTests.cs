using AwesomeAssertions;
using Excise.Core.Writing;
using Xunit;

namespace Excise.Core.Tests.Writing;

public class PdfOptimizationOptionsTests
{
    [Fact]
    public void ForPreset_SetsTheNameAndItsSettings_AndACopyKeepsBoth()
    {
        var options = PdfOptimizationOptions.ForPreset(PdfOptimizationPreset.Screen) with { RemoveThumbnails = false };

        options.Preset.Should().Be(PdfOptimizationPreset.Screen);
        options.TargetImageDpi.Should().Be(96);
    }

    [Theory]
    [InlineData(0, 75)]
    [InlineData(-1, 75)]
    [InlineData(150, 0)]
    [InlineData(150, 101)]
    public void NumbersOutsideTheirRange_AreRefused(int dpi, int quality)
    {
        var create = () => new PdfOptimizationOptions { TargetImageDpi = dpi, JpegQuality = quality };

        create.Should().Throw<ArgumentOutOfRangeException>();
    }
}
