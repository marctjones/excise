using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>What is drawn over a page, from the bottom up.</summary>
internal enum PageLayer
{
    /// <summary>The black boxes of redactions already applied.</summary>
    AppliedRedactions,

    /// <summary>Text found behind something that covers it.</summary>
    HiddenText,

    /// <summary>The rubber band or path of the tool in use.</summary>
    Tool,

    /// <summary>The boxes of the typewriter tool, which take input.</summary>
    Typewriter,
}

/// <summary>
/// What the tools draw on one page. It is laid out in the page's viewer DIPs, which don't change with the
/// zoom, and scaled to the page on screen, so a gesture and what it draws keep their coordinates when the
/// view zooms.
/// </summary>
internal sealed class PageOverlay : Canvas
{
    private readonly ScaleTransform _scale = new();
    private readonly int _dpi;

    /// <param name="page">The page as shown.</param>
    internal PageOverlay(PdfPage page, double zoom)
    {
        _dpi = PdfViewerControl.EffectiveSinglePageRenderDpi(page);
        Width = page.VisualWidth * _dpi / PdfPageRect.PdfPointsPerInch;
        Height = page.VisualHeight * _dpi / PdfPageRect.PdfPointsPerInch;
        RenderTransformOrigin = RelativePoint.TopLeft;
        RenderTransform = _scale;
        foreach (var layer in System.Enum.GetValues<PageLayer>())
            Children.Add(new Canvas { IsHitTestVisible = layer == PageLayer.Typewriter });
        ApplyZoom(zoom);
    }

    internal Canvas Layer(PageLayer layer) => (Canvas)Children[(int)layer];

    /// <summary>Whether the event came from a typewriter box on any page.</summary>
    internal static bool IsTypewriterEvent(RoutedEventArgs e)
    {
        for (var current = e.Source as StyledElement; current != null; current = current.Parent)
        {
            if (current.Parent is Canvas layer && layer.Parent is PageOverlay overlay && ReferenceEquals(overlay.Layer(PageLayer.Typewriter), layer))
                return true;
        }
        return false;
    }

    /// <summary>How many DIPs on the screen one of this overlay's is.</summary>
    internal double Scale => _scale.ScaleX;

    internal void ApplyZoom(double zoom) =>
        _scale.ScaleX = _scale.ScaleY = zoom * PdfViewerControl.ContinuousBaseDpi / _dpi;
}

/// <summary>
/// Shows a page's overlay in the page list. The list reuses its containers, so a page can appear in a new
/// one while the old one still holds its overlay; the newest takes it.
/// </summary>
internal sealed class PageOverlayHost : Canvas
{
    public static readonly StyledProperty<PageOverlay?> OverlayProperty =
        AvaloniaProperty.Register<PageOverlayHost, PageOverlay?>(nameof(Overlay));

    public PageOverlay? Overlay
    {
        get => GetValue(OverlayProperty);
        set => SetValue(OverlayProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == OverlayProperty)
            Take();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Take();
    }

    private void Take()
    {
        if (Overlay is { } overlay && ReferenceEquals(overlay.Parent, this))
            return;
        Children.Clear();
        if (Overlay is not { } taken)
            return;
        (taken.Parent as Panel)?.Children.Remove(taken);
        Children.Add(taken);
    }
}
