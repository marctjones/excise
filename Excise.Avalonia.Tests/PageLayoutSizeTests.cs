using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Xunit;

namespace Excise.Avalonia.Tests;

/// <summary>The size a page's drawings are laid out in, which input maps through.</summary>
public class PageLayoutSizeTests
{
    [Theory]
    [InlineData(612, 792, 120)]
    [InlineData(2000, 1400, 120)]
    [InlineData(5000, 6000, 107)]
    public void SinglePageLayoutSize_IsThePageGeometryAtTheLogicalDpi(double widthPt, double heightPt, int logicalDpi)
    {
        var size = PdfViewerControl.SinglePageLayoutSize(widthPt, heightPt, logicalDpi);
        size.Width.Should().Be(widthPt * logicalDpi / 72.0);
        size.Height.Should().Be(heightPt * logicalDpi / 72.0);
    }
}
