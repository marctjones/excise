using Avalonia;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Everything that decides a single-page raster: shared by the visible
/// render and look-ahead so both produce the same bitmap under the same
/// cache key (<c>(page, DeviceDpi)</c>).
/// </summary>
internal readonly record struct SinglePageRenderSpec(
    int LogicalDpi, int DeviceDpi, double BitmapDpi, double MaxScale,
    double WidthPt, double HeightPt, Size LayoutSize);
