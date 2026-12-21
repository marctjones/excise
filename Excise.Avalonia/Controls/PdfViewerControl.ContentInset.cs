using System;
using global::Avalonia;
using global::Avalonia.Controls;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Room above the first page for notices that float over the viewer (#2404, #2524).
/// </summary>
/// <remarks>
/// The host's lasting notices (the XFA notice, the attachments notice) float over the document
/// rather than taking a layout row, so opening or closing one never re-lays out the window
/// (#1619, #1646). Floating alone hid the top of the page under them: a note icon, a search
/// match on the title line, reachable only by closing the notice. The inset is scrollable
/// space above the first page, so the top of the document starts below the notices while the
/// rest of the document scrolls under them as before, and the fit zooms fit the page into the
/// space below them.
/// </remarks>
public partial class PdfViewerControl
{
    /// <summary>Scrollable space above the first page, in DIPs (#2524). 0 by default.</summary>
    public static readonly StyledProperty<double> TopContentInsetProperty =
        AvaloniaProperty.Register<PdfViewerControl, double>(nameof(TopContentInset));

    /// <inheritdoc cref="TopContentInsetProperty"/>
    public double TopContentInset
    {
        get => GetValue(TopContentInsetProperty);
        set => SetValue(TopContentInsetProperty, value);
    }

    /// <summary>The viewport the fit zooms see: the scroller's, less the inset.</summary>
    private Size InsetViewport(Size viewport) =>
        viewport.Width > 0 && viewport.Height > 0
            ? new Size(viewport.Width, Math.Max(1, viewport.Height - Math.Max(0, TopContentInset)))
            : viewport;

    private void ApplyTopContentInset(double oldInset, double newInset)
    {
        oldInset = Math.Max(0, oldInset);
        newInset = Math.Max(0, newInset);
        var delta = newInset - oldInset;
        foreach (var scroller in new[] { ContinuousPart.ContinuousScrollViewer, SinglePagePart.PdfScrollViewer })
        {
            if (scroller == null)
                continue;
            var offset = scroller.Offset;
            scroller.Padding = new Thickness(0, newInset, 0, 0);
            // At the top of the document the page moves below the notice: that is the point.
            // Anywhere else the page stays where the reader has it; the change only adds or
            // removes room above the first page.
            if (offset.Y > 0 && delta != 0)
                scroller.Offset = new Vector(offset.X, Math.Max(0, offset.Y + delta));
        }
        ReportActiveViewport();
    }
}
