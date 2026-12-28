using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Excise.Core.Document;
using Excise.Core.Editing;
using Excise.Core.Primitives;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The typewriter layer (#780, #1648): the pending boxes on the current page, which one is being
/// edited, and the DIP ↔ PDF mapping their placement and bounds go through.
/// </summary>
internal sealed class SinglePageTypewriterLayer
{
    private const double MinimumTypewriterWidthDips = TypewriterEditorBox.MinimumWidthDips;
    private const double MinimumTypewriterHeightDips = TypewriterEditorBox.MinimumHeightDips;
    private const double DefaultTypewriterWidthDips = 220;
    private const double DefaultTypewriterHeightDips = 42;

    private readonly SinglePageView _view;
    private Guid? _focusedTypewriterId;
    private readonly Dictionary<Guid, Action<bool>> _typewriterChrome = new();

    internal SinglePageTypewriterLayer(SinglePageView view) => _view = view;

    private void FocusTypewriterBox(Guid id)
    {
        _focusedTypewriterId = id;
        foreach (var (operationId, applyChrome) in _typewriterChrome)
            applyChrome(operationId == id);
    }

    internal void ClearTypewriterFocus() => _focusedTypewriterId = null;

    internal void DiscardEmptyPendingTypewriterText(Guid? except = null)
    {
        if (_view.TypewriterTextOperations == null)
            return;

        foreach (var operation in _view.TypewriterTextOperations
                     .Where(o => o.IsPending && string.IsNullOrEmpty(o.Text) && o.Id != except)
                     .ToList())
        {
            _view.RaiseTypewriterTextDeleted(
                new TypewriterTextDeletedEventArgs(operation.Id, operation.PageNumber));
        }
    }

    internal void RedrawTypewriterLayer()
    {
        if (_view.TypewriterLayer == null)
            return;

        _view.TypewriterLayer.Children.Clear();
        _typewriterChrome.Clear();

        if (_view.Document == null || _view.TypewriterTextOperations == null)
            return;

        foreach (var operation in _view.TypewriterTextOperations
                     .Where(o => o.IsPending && o.PageNumber == _view.CurrentPage))
        {
            var rect = PdfRectToViewerDips(operation.Bounds, operation.PageNumber);
            var editor = CreateTypewriterEditor(operation, rect);

            Canvas.SetLeft(editor, rect.X);
            Canvas.SetTop(editor, rect.Y);
            _view.TypewriterLayer.Children.Add(editor);
        }
    }

    private Control CreateTypewriterEditor(PdfTypewriterTextOperation operation, Rect rect)
    {
        var inTypewriterMode = _view.InteractionMode == InteractionMode.Typewriter;
        var editing = inTypewriterMode && _focusedTypewriterId == operation.Id;
        var box = new TypewriterEditorBox(operation, rect, _view.ViewerUnitsPerPoint, _view.TypewriterLayer!, _view);

        _typewriterChrome[operation.Id] = box.ApplyChrome;
        box.ApplyChrome(editing);

        box.Shell.IsHitTestVisible = inTypewriterMode;

        if (inTypewriterMode && string.IsNullOrEmpty(operation.Text))
        {
            Dispatcher.UIThread.Post(() => box.Editor.Focus(), DispatcherPriority.Background);
        }

        return box.Shell;
    }

    internal void TextEdited(PdfTypewriterTextOperation operation, string text) =>
        _view.RaiseTypewriterTextEdited(
            new TypewriterTextEditedEventArgs(operation.Id, text, operation.PageNumber));

    internal void DeleteRequested(PdfTypewriterTextOperation operation) =>
        _view.RaiseTypewriterTextDeleted(
            new TypewriterTextDeletedEventArgs(operation.Id, operation.PageNumber));

    internal void BoundsChanged(PdfTypewriterTextOperation operation, Rect dipRect)
    {
        var rect = NormalizeTypewriterDipRect(dipRect);
        _view.RaiseTypewriterTextBoundsChanged(
            new TypewriterTextBoundsChangedEventArgs(
                operation.Id,
                ViewerDipsToPdfRect(rect, operation.PageNumber),
                operation.PageNumber));
    }

    internal Rect NormalizeDipRect(Rect dipRect) => NormalizeTypewriterDipRect(dipRect);

    internal void FocusEntered(PdfTypewriterTextOperation operation) => FocusTypewriterBox(operation.Id);

    internal void FocusLeft(PdfTypewriterTextOperation operation)
    {
        if (_focusedTypewriterId == operation.Id)
            _focusedTypewriterId = null;
    }

    internal void CreateTypewriterTextFromPointer(Point start, Point end)
    {
        if (_view.Document == null)
            return;

        var dipRect = NormalizeTypewriterDipRect(CreateRect(start, end));
        var pdfRect = ViewerDipsToPdfRect(dipRect, _view.CurrentPage);
        _view.RaiseTypewriterTextCreated(
            new TypewriterTextCreatedEventArgs(pdfRect, _view.CurrentPage));
    }

    internal Rect NormalizeTypewriterDipRect(Rect rect)
    {
        if (_view.Document == null || _view.CurrentPage < 1 || _view.CurrentPage > _view.Document.PageCount)
        {
            var fallbackWidth = rect.Width < 4 ? DefaultTypewriterWidthDips : rect.Width;
            var fallbackHeight = rect.Height < 4 ? DefaultTypewriterHeightDips : rect.Height;
            return new Rect(rect.X, rect.Y, fallbackWidth, fallbackHeight);
        }

        var page = _view.State.ShownPage(_view.Document, _view.CurrentPage);
        var pageWidth = page.VisualWidth * _view.ViewerUnitsPerPoint;
        var pageHeight = page.VisualHeight * _view.ViewerUnitsPerPoint;

        var width = rect.Width < 4 ? DefaultTypewriterWidthDips : rect.Width;
        var height = rect.Height < 4 ? DefaultTypewriterHeightDips : rect.Height;
        width = Math.Clamp(width, MinimumTypewriterWidthDips, Math.Max(MinimumTypewriterWidthDips, pageWidth));
        height = Math.Clamp(height, MinimumTypewriterHeightDips, Math.Max(MinimumTypewriterHeightDips, pageHeight));

        var maxLeft = Math.Max(0, pageWidth - width);
        var maxTop = Math.Max(0, pageHeight - height);
        var left = Math.Clamp(rect.X, 0, maxLeft);
        var top = Math.Clamp(rect.Y, 0, maxTop);
        return new Rect(left, top, width, height);
    }

    internal PdfRectangle ViewerDipsToPdfRect(Rect dipRect, int pageNumber)
    {
        if (_view.Document == null || pageNumber < 1 || pageNumber > _view.Document.PageCount)
            return new PdfRectangle(0, 0, 0, 0);

        var page = _view.State.ShownPage(_view.Document, pageNumber);
        return PdfCoordinateMapper
            .ToContentPoints(page, _view.ViewerDipsRect(dipRect, pageNumber))
            .ToPdfRectangle()
            .Normalize();
    }

    internal Rect PdfRectToViewerDips(PdfRectangle pdfRect, int pageNumber) =>
        NormalizeTypewriterDipRect(PdfRectToExactViewerDips(pdfRect, pageNumber));

    internal Rect PdfRectToExactViewerDips(PdfRectangle pdfRect, int pageNumber)
    {
        if (_view.Document == null || pageNumber < 1 || pageNumber > _view.Document.PageCount)
            return default;

        var page = _view.State.ShownPage(_view.Document, pageNumber);
        var viewerRect = PdfCoordinateMapper.ToViewerDips(
            page,
            PdfPageRect.FromContentPoints(pageNumber, pdfRect),
            _view.CurrentSinglePageRenderDpi);
        return ToAvaloniaRect(viewerRect);
    }
}
