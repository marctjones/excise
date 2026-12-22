using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>Areas marked for redaction, on every page the continuous view shows (#2568).</summary>
internal sealed partial class ContinuousPageView
{
    private Func<int, IReadOnlyList<PdfPageRect>>? _redactionMarks;
    private int _redactionMarksVersion;

    /// <summary>Replace the marks: <paramref name="pageMarks"/> gives one page's (1-based page number), null for none.</summary>
    internal void SetRedactionMarks(Func<int, IReadOnlyList<PdfPageRect>>? pageMarks)
    {
        _redactionMarks = pageMarks;
        _redactionMarksVersion++;
        if (_continuousSlots == null)
            return;
        foreach (var slot in RealizedSlots())
            SyncContinuousSlotRedactionMarks(slot);
    }

    /// <summary>Build (or keep) one realized slot's marks at the current zoom.</summary>
    private void SyncContinuousSlotRedactionMarks(PdfPageSlot slot)
    {
        if (slot.RedactionMarksVersion == _redactionMarksVersion && slot.RedactionMarksZoom.Equals(ZoomLevel))
            return;
        slot.RedactionMarksVersion = _redactionMarksVersion;
        slot.RedactionMarksZoom = ZoomLevel;
        slot.RedactionMarks = RedactionMarksOn(slot);
    }

    private IReadOnlyList<Rect> RedactionMarksOn(PdfPageSlot slot)
    {
        if (_redactionMarks is not { } provider || Document is not { } doc || ZoomLevel <= 0 ||
            slot.PageNumber < 1 || slot.PageNumber > doc.PageCount)
            return [];
        try
        {
            var areas = provider(slot.PageNumber);
            if (areas.Count == 0)
                return [];
            var page = _state.ShownPage(doc, slot.PageNumber);
            var rects = new Rect[areas.Count];
            for (var i = 0; i < rects.Length; i++)
                rects[i] = PageRectToSlot(page, areas[i]);
            return rects;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return [];
        }
    }
}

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
