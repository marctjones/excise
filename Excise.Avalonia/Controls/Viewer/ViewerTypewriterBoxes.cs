using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Excise.Core.Document;
using Excise.Core.Editing;
using Excise.Core.Primitives;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The typewriter's boxes (#780, #1648): the pending ones on every page the view on screen has, which one
/// is being edited, and the mapping between a page's viewer DIPs and the PDF that their bounds go through.
/// </summary>
internal sealed class ViewerTypewriterBoxes : ITypewriterEditSink
{
    private const double DefaultWidthDips = 220;
    private const double DefaultHeightDips = 42;

    private readonly PdfViewerControl _viewer;
    private Guid? _focused;
    private readonly Dictionary<Guid, Action<bool>> _chrome = new();
    private readonly HashSet<Canvas> _drawnOn = new();

    internal ViewerTypewriterBoxes(PdfViewerControl viewer) => _viewer = viewer;

    internal void ClearFocus() => _focused = null;

    internal void DiscardEmpty(Guid? except = null)
    {
        if (_viewer.TypewriterTextOperations is not { } operations)
            return;
        foreach (var operation in operations.Where(o => o.IsPending && string.IsNullOrEmpty(o.Text) && o.Id != except).ToList())
            _viewer.RaiseTypewriterTextDeleted(new TypewriterTextDeletedEventArgs(operation.Id, operation.PageNumber));
    }

    internal void Redraw()
    {
        foreach (var layer in _drawnOn)
            layer.Children.Clear();
        _drawnOn.Clear();
        _chrome.Clear();

        if (_viewer.Document == null || _viewer.TypewriterTextOperations is not { } operations)
            return;

        foreach (var operation in operations.Where(o => o.IsPending))
        {
            if (_viewer.Pointer.Mapping.ActiveHitSurface.LayerOn(operation.PageNumber, PageLayer.Typewriter) is not { } layer)
                continue;
            var rect = ToDips(operation.Bounds, operation.PageNumber);
            var editor = CreateEditor(operation, rect, layer);
            Canvas.SetLeft(editor, rect.X);
            Canvas.SetTop(editor, rect.Y);
            layer.Children.Add(editor);
            _drawnOn.Add(layer);
        }
    }

    private Grid CreateEditor(PdfTypewriterTextOperation operation, Rect rect, Canvas layer)
    {
        var inTypewriterMode = _viewer.InteractionMode == InteractionMode.Typewriter;
        var box = new TypewriterEditorBox(operation, rect, UnitsPerPoint(operation.PageNumber), layer, this);

        _chrome[operation.Id] = box.ApplyChrome;
        box.ApplyChrome(inTypewriterMode && _focused == operation.Id);
        box.Shell.IsHitTestVisible = inTypewriterMode;

        if (inTypewriterMode && string.IsNullOrEmpty(operation.Text))
            Dispatcher.UIThread.Post(() => box.Editor.Focus(), DispatcherPriority.Background);
        return box.Shell;
    }

    /// <summary>The tool was dragged, or clicked, on a page: ask the host for a box there.</summary>
    internal void Create(Point start, Point end, int pageNumber)
    {
        if (_viewer.Document == null)
            return;
        var rect = KeepOnPage(ViewerPointerMapping.CreateRect(start, end), pageNumber);
        _viewer.RaiseTypewriterTextCreated(new TypewriterTextCreatedEventArgs(ToPdf(rect, pageNumber), pageNumber));
    }

    /// <summary>A box as it may be: on the page, no smaller than the smallest, and of the usual size after a click.</summary>
    internal Rect KeepOnPage(Rect rect, int pageNumber)
    {
        var width = rect.Width < 4 ? DefaultWidthDips : rect.Width;
        var height = rect.Height < 4 ? DefaultHeightDips : rect.Height;
        if (!HasPage(pageNumber))
            return new Rect(rect.X, rect.Y, width, height);

        var page = _viewer.ShownPage(_viewer.Document!, pageNumber);
        var pageWidth = page.VisualWidth * UnitsPerPoint(pageNumber);
        var pageHeight = page.VisualHeight * UnitsPerPoint(pageNumber);
        width = Math.Clamp(width, TypewriterEditorBox.MinimumWidthDips, Math.Max(TypewriterEditorBox.MinimumWidthDips, pageWidth));
        height = Math.Clamp(height, TypewriterEditorBox.MinimumHeightDips, Math.Max(TypewriterEditorBox.MinimumHeightDips, pageHeight));
        return new Rect(
            Math.Clamp(rect.X, 0, Math.Max(0, pageWidth - width)),
            Math.Clamp(rect.Y, 0, Math.Max(0, pageHeight - height)),
            width, height);
    }

    internal PdfRectangle ToPdf(Rect rect, int pageNumber) =>
        !HasPage(pageNumber)
            ? new PdfRectangle(0, 0, 0, 0)
            : PdfCoordinateMapper
                .ToContentPoints(_viewer.ShownPage(_viewer.Document!, pageNumber), _viewer.ToolRect(rect, pageNumber))
                .ToPdfRectangle()
                .Normalize();

    internal Rect ToDips(PdfRectangle bounds, int pageNumber) =>
        !HasPage(pageNumber)
            ? KeepOnPage(default, pageNumber)
            : KeepOnPage(_viewer.PageRectToOverlay(PdfPageRect.FromContentPoints(pageNumber, bounds)), pageNumber);

    private bool HasPage(int pageNumber) =>
        _viewer.Document is { } document && pageNumber >= 1 && pageNumber <= document.PageCount;

    private double UnitsPerPoint(int pageNumber) =>
        PdfViewerControl.EffectiveSinglePageRenderDpi(_viewer.ShownPage(_viewer.Document!, pageNumber)) / PdfPageRect.PdfPointsPerInch;

    // ── what the user does to a box ──────────────────────────────────────────

    void ITypewriterEditSink.TextEdited(PdfTypewriterTextOperation operation, string text) =>
        _viewer.RaiseTypewriterTextEdited(new TypewriterTextEditedEventArgs(operation.Id, text, operation.PageNumber));

    void ITypewriterEditSink.DeleteRequested(PdfTypewriterTextOperation operation) =>
        _viewer.RaiseTypewriterTextDeleted(new TypewriterTextDeletedEventArgs(operation.Id, operation.PageNumber));

    void ITypewriterEditSink.BoundsChanged(PdfTypewriterTextOperation operation, Rect dipRect) =>
        _viewer.RaiseTypewriterTextBoundsChanged(new TypewriterTextBoundsChangedEventArgs(
            operation.Id, ToPdf(KeepOnPage(dipRect, operation.PageNumber), operation.PageNumber), operation.PageNumber));

    Rect ITypewriterEditSink.NormalizeDipRect(PdfTypewriterTextOperation operation, Rect dipRect) =>
        KeepOnPage(dipRect, operation.PageNumber);

    void ITypewriterEditSink.FocusEntered(PdfTypewriterTextOperation operation)
    {
        _focused = operation.Id;
        foreach (var (id, apply) in _chrome)
            apply(id == operation.Id);
    }

    void ITypewriterEditSink.FocusLeft(PdfTypewriterTextOperation operation)
    {
        if (_focused == operation.Id)
            _focused = null;
    }

    void ITypewriterEditSink.ReleaseEditorFocus() => _viewer.Focus();
}
