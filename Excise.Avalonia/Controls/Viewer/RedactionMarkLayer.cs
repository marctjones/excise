using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Excise.Avalonia.Controls;

/// <summary>Draws one page's redaction marks in one pass: the dashed red outline the single-page view draws.</summary>
internal sealed class RedactionMarkLayer : Control
{
    /// <summary>The marks drawn, in layer-local DIPs; never null.</summary>
    public static readonly DirectProperty<RedactionMarkLayer, IReadOnlyList<Rect>> MarksProperty =
        AvaloniaProperty.RegisterDirect<RedactionMarkLayer, IReadOnlyList<Rect>>(
            nameof(Marks), o => o.Marks, (o, v) => o.Marks = v);

    private static readonly IPen Edge = new ImmutablePen(
        new ImmutableSolidColorBrush(Colors.Red), 2, new ImmutableDashStyle([5, 3], 0));

    private IReadOnlyList<Rect> _marks = [];

    static RedactionMarkLayer()
    {
        IsHitTestVisibleProperty.OverrideDefaultValue<RedactionMarkLayer>(false);
        AffectsRender<RedactionMarkLayer>(MarksProperty);
    }

    public IReadOnlyList<Rect> Marks
    {
        get => _marks;
        set => SetAndRaise(MarksProperty, ref _marks, value ?? []);
    }

    public override void Render(DrawingContext context)
    {
        foreach (var mark in _marks)
            if (mark is { Width: > 0, Height: > 0 })
                context.DrawRectangle(null, Edge, mark.Deflate(Edge.Thickness / 2));
    }
}
