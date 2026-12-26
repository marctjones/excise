namespace Excise.Avalonia.Controls;

/// <summary>
/// One search-match highlight in a continuous-view page's local DIP space (#2523). Immutable;
/// bound by the DataTemplate to a Rectangle on the page's Canvas overlay.
/// </summary>
internal sealed class PdfSearchHighlight
{
    public PdfSearchHighlight(double x, double y, double width, double height, bool isCurrent)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
        IsCurrent = isCurrent;
    }

    public double X { get; }
    public double Y { get; }
    public double Width { get; }
    public double Height { get; }

    /// <summary>The match Find Next is on, drawn stronger than the rest.</summary>
    public bool IsCurrent { get; }
}
