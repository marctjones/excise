using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Draws one page's search-match highlights in a single render pass (#2516): yellow with an
/// orange edge, the current match stronger. It replaces one Rectangle control per match, which
/// stalled the UI when a short search ("e") put thousands of matches on the page shown.
/// </summary>
/// <remarks>
/// Each highlight is in the layer's own DIP space. The edge is drawn inside the rectangle, as
/// a <see cref="global::Avalonia.Controls.Shapes.Rectangle"/> draws its stroke, so the look
/// did not change. Hit-test-transparent: it never takes the selection or link gestures.
/// </remarks>
internal sealed class SearchHighlightLayer : Control
{
    /// <summary>The highlights drawn, in layer-local DIPs; never null.</summary>
    public static readonly DirectProperty<SearchHighlightLayer, IReadOnlyList<PdfSearchHighlight>> HighlightsProperty =
        AvaloniaProperty.RegisterDirect<SearchHighlightLayer, IReadOnlyList<PdfSearchHighlight>>(
            nameof(Highlights), o => o.Highlights, (o, v) => o.Highlights = v);

    private static readonly IBrush MatchFill = new ImmutableSolidColorBrush(Color.FromArgb(0x60, 0xFF, 0xFF, 0x00));
    private static readonly IPen MatchEdge = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0x98, 0x00)), 1);
    private static readonly IBrush CurrentFill = new ImmutableSolidColorBrush(Color.FromArgb(0x90, 0xFF, 0x98, 0x00));
    private static readonly IPen CurrentEdge = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(0xFF, 0xE6, 0x51, 0x00)), 2);

    private IReadOnlyList<PdfSearchHighlight> _highlights = Array.Empty<PdfSearchHighlight>();

    static SearchHighlightLayer()
    {
        IsHitTestVisibleProperty.OverrideDefaultValue<SearchHighlightLayer>(false);
        AffectsRender<SearchHighlightLayer>(HighlightsProperty);
    }

    public IReadOnlyList<PdfSearchHighlight> Highlights
    {
        get => _highlights;
        set => SetAndRaise(HighlightsProperty, ref _highlights, value ?? Array.Empty<PdfSearchHighlight>());
    }

    public override void Render(DrawingContext context)
    {
        var scale = UseLayoutRounding ? TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0 : 0;
        // The current match last, so its stronger edge is never under a neighbour's.
        // It has one highlight for each line it runs over (#2612).
        List<PdfSearchHighlight>? current = null;
        foreach (var h in _highlights)
        {
            if (!h.IsCurrent)
                Draw(context, h, MatchFill, MatchEdge, scale);
            else if (current is null)
                current = [h];
            // Two matches in one word have the same box; drawn twice it would look stronger.
            else if (!current.Exists(c => c.X.Equals(h.X) && c.Y.Equals(h.Y) && c.Width.Equals(h.Width) && c.Height.Equals(h.Height)))
                current.Add(h);
        }
        foreach (var h in current ?? [])
            Draw(context, h, CurrentFill, CurrentEdge, scale);
    }

    private static void Draw(DrawingContext context, PdfSearchHighlight h, IBrush fill, IPen edge, double scale)
    {
        // A Rectangle on a Canvas was placed and sized on the device-pixel grid by layout
        // rounding; round the same way, so the edges stay as crisp as they were.
        // (the origin to the nearest pixel, the size up to whole pixels).
        if (!(h.Width > 0) || !(h.Height > 0))
            return;
        var rect = scale > 0
            ? new Rect(
                new Point(LayoutHelper.RoundLayoutValue(h.X, scale), LayoutHelper.RoundLayoutValue(h.Y, scale)),
                LayoutHelper.RoundLayoutSizeUp(new Size(h.Width, h.Height), scale))
            : new Rect(h.X, h.Y, h.Width, h.Height);
        // On a page shown as small as a phone shows it, the full edge would cover the word (#2692).
        if (edge.Thickness > MatchEdge.Thickness && rect.Height / 8 < edge.Thickness)
            edge = new ImmutablePen(edge.Brush?.ToImmutable(), Math.Max(rect.Height / 8, MatchEdge.Thickness));
        // A Shape's stroke sits inside its bounds and is drawn on its geometry: the same here.
        context.DrawGeometry(fill, edge, new RectangleGeometry(rect.Deflate(edge.Thickness / 2)));
    }
}
