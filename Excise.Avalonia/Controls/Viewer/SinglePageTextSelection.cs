using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Single-page letter selection: the page's letters, the hit-test, the highlight and the
/// finished selection (#373, #815), and the pointer basis every single-page gesture uses.
/// </summary>
internal sealed class SinglePageTextSelection
{
    private readonly SinglePageView _view;

    private int _lettersPageNumber = -1;
    private List<Letter>? _currentPageLetters;
    private List<Letter>? _readingOrderedLetters;
    private double _columnGapThreshold = double.PositiveInfinity;
    private Letter? _selectionAnchor;
    private Letter? _selectionFocus;

    internal SinglePageTextSelection(SinglePageView view) => _view = view;

    internal bool HasLetterSelection =>
        _selectionAnchor != null && _selectionFocus != null && _readingOrderedLetters != null;

    internal void RaiseSinglePageTextSelected()
    {
        if (_selectionAnchor == null || _selectionFocus == null || _readingOrderedLetters == null)
            return;

        var selection = TextSelectionEngine.BuildSelection(
            _readingOrderedLetters,
            _currentPageLetters ?? _readingOrderedLetters,
            _selectionAnchor, _selectionFocus, _columnGapThreshold, _view.WhitespaceMode);
        var text = selection.Text;
        var letterDips = selection.VisualRange
            .Select(l => PdfRectangleToDips(l.GlyphRectangle))
            .ToList();
        Rect? bbox = letterDips.Count > 0
            ? UnionRects(letterDips)
            : null;
        _view.RaiseTextSelected(new TextSelectedEventArgs(
            text, bbox is { Width: > 0, Height: > 0 } b ? _view.State.ToDocumentPage(_view.ViewerDipsRect(b, _view.CurrentPage)) : null,
            TextSelectionEngine.LineRectangles(selection.VisualRange))
        {
            Format = _view.Document?.GetPage(_view.CurrentPage) is { } page
                ? SelectionFormat.For([new CopiedPart(page, selection.Text, selection.TextLetters)], _view.WhitespaceMode)
                : null,
        });
    }

    internal void EnsurePageLettersLoaded()
    {
        if (_view.Document == null) return;
        if (_lettersPageNumber == _view.CurrentPage && _currentPageLetters != null) return;
        try
        {
            var page = _view.Document.GetPage(_view.CurrentPage);
            _currentPageLetters = page.Letters?.ToList() ?? new List<Letter>();
            _readingOrderedLetters = TextSelectionEngine.SortReadingOrder(_currentPageLetters, _view.ReadingOrderStrategy);
            _columnGapThreshold = TextSelectionEngine.EstimateColumnGap(_readingOrderedLetters);
            _lettersPageNumber = _view.CurrentPage;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _currentPageLetters = new List<Letter>();
            _readingOrderedLetters = new List<Letter>();
            _columnGapThreshold = double.PositiveInfinity;
            _lettersPageNumber = _view.CurrentPage;
        }
    }

    internal Point GetPressPoint(PointerEventArgs e)
    {
        if (_view.OverlayCanvas != null)
        {
            var p = e.GetPosition(_view.OverlayCanvas);
            Trace($"PressPoint basis=overlay p=({p.X:F0},{p.Y:F0}) zoom={_view.ZoomLevel:F3}");
            return p;
        }
        if (_view.PdfImage != null)
        {
            var p = e.GetPosition(_view.PdfImage);
            Trace($"PressPoint basis=IMAGE-FALLBACK p=({p.X:F0},{p.Y:F0}) zoom={_view.ZoomLevel:F3}");
            return p;
        }
        var root = e.GetPosition(_view);
        Trace($"PressPoint basis=ROOT-FALLBACK p=({root.X:F0},{root.Y:F0}) zoom={_view.ZoomLevel:F3}");
        return root;
    }

    private Letter? HitTestLetterAt(Point dipPoint)
    {
        if (_currentPageLetters == null || _currentPageLetters.Count == 0) return null;
        if (_view.Document == null) return null;
        var page = _view.State.ShownPage(_view.Document, _view.CurrentPage);
        var contentPoint = PdfCoordinateMapper.ToContentPoints(
            page,
            PdfPageRect.ViewerDips(_view.CurrentPage, dipPoint.X, dipPoint.Y, 0, 0, _view.CurrentSinglePageRenderDpi));
        return TextSelectionEngine.HitTest(_currentPageLetters, contentPoint.X, contentPoint.Y);
    }

    private Rect PdfRectangleToDips(PdfRectangle r)
    {
        if (_view.Document == null) return default;
        var page = _view.Document.GetPage(_view.CurrentPage);
        return ToAvaloniaRect(_view.ToViewerDips(PdfPageRect.FromContentPoints(page.PageNumber, r)));
    }

    internal Rect GlyphRectToViewerDipsForTest(PdfRectangle glyphRect) => PdfRectangleToDips(glyphRect);

    private void DrawSelectionRange(IReadOnlyList<Letter> letters)
    {
        var layer = _view.TextSelectionLayer;
        if (layer == null) return;
        layer.Children.Clear();
        if (letters.Count > 0)
        {
            var first = PdfRectangleToDips(letters[0].GlyphRectangle);
            var imgO = _view.PdfImage?.TranslatePoint(new Point(0, 0), _view);
            var layO = layer.TranslatePoint(new Point(0, 0), _view);
            Trace($"DrawSelection n={letters.Count} first=({first.X:F0},{first.Y:F0} {first.Width:F0}x{first.Height:F0}) " +
                  $"page={_view.CurrentPage} zoom={_view.ZoomLevel:F3} " +
                  $"imgOrigin=({imgO?.X:F0},{imgO?.Y:F0}) layerOrigin=({layO?.X:F0},{layO?.Y:F0}) " +
                  $"imgW={_view.PdfImage?.Width:F0} layerW={layer.Bounds.Width:F0}");
        }
        var fill = new SolidColorBrush(Color.FromArgb(0x60, 0x33, 0x99, 0xFF));
        for (int i = 0; i < letters.Count; i++)
        {
            var glyph = TextSelectionEngine.EffectiveHighlightRect(letters, i);
            var r = PdfRectangleToDips(glyph);
            var rect = new Rectangle
            {
                Fill = fill,
                Width = r.Width,
                Height = r.Height
            };
            Canvas.SetLeft(rect, r.X);
            Canvas.SetTop(rect, r.Y);
            layer.Children.Add(rect);
        }
    }

    internal bool IsOverSelection(PointerEventArgs e) =>
        _view.TextSelectionLayer is { Children.Count: > 0 } layer &&
        IsOnHighlight(
            layer.Children.Select(c => new Rect(Canvas.GetLeft(c), Canvas.GetTop(c), c.Width, c.Height)),
            e.GetPosition(layer));

    internal void ClearSelectionHighlight()
    {
        _view.TextSelectionLayer?.Children.Clear();
    }

    internal void BeginLetterSelection(Point point)
    {
        EnsurePageLettersLoaded();
        _selectionAnchor = HitTestLetterAt(point);
        _selectionFocus = _selectionAnchor;
        ClearSelectionHighlight();
        if (_selectionAnchor != null)
            DrawSelectionRange(new[] { _selectionAnchor });
    }

    internal bool ExtendLetterSelection(Point currentPoint)
    {
        if (_selectionAnchor == null || _readingOrderedLetters == null) return false;
        var hit = HitTestLetterAt(currentPoint);
        if (hit == null) return false;
        if (ReferenceEquals(hit, _selectionFocus)) return false;
        _selectionFocus = hit;
        var range = TextSelectionEngine.ColumnAwareRange(
            _readingOrderedLetters, _selectionAnchor, _selectionFocus, _columnGapThreshold);
        DrawSelectionRange(range);
        return true;
    }

    internal bool SelectAll()
    {
        EnsurePageLettersLoaded();
        if (_readingOrderedLetters == null || _readingOrderedLetters.Count == 0) return false;

        _selectionAnchor = _readingOrderedLetters[0];
        _selectionFocus = _readingOrderedLetters[^1];
        DrawSelectionRange(TextSelectionEngine.ColumnAwareRange(
            _readingOrderedLetters, _selectionAnchor, _selectionFocus, _columnGapThreshold));
        RaiseSinglePageTextSelected();
        return true;
    }

    internal List<Letter>? LoadedReadingOrderedLetters()
    {
        EnsurePageLettersLoaded();
        return _readingOrderedLetters;
    }

    internal void ForgetPageLetters()
    {
        _currentPageLetters = null;
        _readingOrderedLetters = null;
        _lettersPageNumber = -1;
    }

    internal void ForgetReadingOrder()
    {
        _readingOrderedLetters = null;
        _lettersPageNumber = -1;
    }

    internal void ForgetLetterSelection()
    {
        _selectionAnchor = null;
        _selectionFocus = null;
    }
}
