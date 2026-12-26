namespace Excise.Avalonia.Controls;

/// <summary>
/// One text-selection highlight rectangle in a continuous-view page's local DIP
/// space (#815). Immutable; bound by the DataTemplate to a Rectangle on the
/// page's Canvas overlay.
/// </summary>
internal sealed class PdfSelectionHighlight
{
    public PdfSelectionHighlight(double x, double y, double width, double height)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    public double X { get; }
    public double Y { get; }
    public double Width { get; }
    public double Height { get; }
}
