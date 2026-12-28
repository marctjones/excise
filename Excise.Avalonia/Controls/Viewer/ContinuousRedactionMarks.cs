using System;
using System.Collections.Generic;
using Avalonia;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>Areas marked for redaction, on every page the continuous view shows (#2568).</summary>
internal sealed class ContinuousRedactionMarks
{
    private readonly ContinuousPageView _view;
    private Func<int, IReadOnlyList<PdfPageRect>>? _redactionMarks;
    private int _redactionMarksVersion;

    internal ContinuousRedactionMarks(ContinuousPageView view) => _view = view;

    /// <summary>Replace the marks: <paramref name="pageMarks"/> gives one page's (1-based page number), null for none.</summary>
    internal void SetRedactionMarks(Func<int, IReadOnlyList<PdfPageRect>>? pageMarks)
    {
        _redactionMarks = pageMarks;
        _redactionMarksVersion++;
        if (_view.Slots == null)
            return;
        foreach (var slot in _view.RealizedSlots())
            SyncContinuousSlotRedactionMarks(slot);
    }

    /// <summary>Build (or keep) one realized slot's marks at the current zoom.</summary>
    internal void SyncContinuousSlotRedactionMarks(PdfPageSlot slot)
    {
        if (slot.RedactionMarksVersion == _redactionMarksVersion && slot.RedactionMarksZoom.Equals(_view.ZoomLevel))
            return;
        slot.RedactionMarksVersion = _redactionMarksVersion;
        slot.RedactionMarksZoom = _view.ZoomLevel;
        slot.RedactionMarks = RedactionMarksOn(slot);
    }

    private IReadOnlyList<Rect> RedactionMarksOn(PdfPageSlot slot)
    {
        if (_redactionMarks is not { } provider || _view.Document is not { } doc || _view.ZoomLevel <= 0 ||
            slot.PageNumber < 1 || slot.PageNumber > doc.PageCount)
            return [];
        try
        {
            var areas = provider(slot.PageNumber);
            if (areas.Count == 0)
                return [];
            var page = _view.ShownPage(doc, slot.PageNumber);
            var rects = new Rect[areas.Count];
            for (var i = 0; i < rects.Length; i++)
                rects[i] = _view.PageRectToSlot(page, areas[i]);
            return rects;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return [];
        }
    }
}
