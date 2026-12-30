using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Excise.App.ViewModels;
using Excise.Objects.Primitives;
using System;
using System.Linq;

namespace Excise.App.Views;

/// <summary>
/// The open sticky-note card over the page: lays it where its page rectangle is on the screen
/// (#1788, #1797), and handles dragging its top strip to move it and its corner to resize it (#1647).
/// </summary>
internal sealed class MainWindowStickyNoteCard
{
    private readonly MainWindow _window;

    internal MainWindowStickyNoteCard(MainWindow window) => _window = window;

    private Border PopupHost => _window.FindControl<Border>("StickyNotePopupHost")!;
    private Panel Layer => _window.FindControl<Panel>("StickyNoteLayer")!;
    private Border DocumentArea => _window.FindControl<Border>("DocumentArea")!;
    private StackPanel? NoticeOverlay => _window.FindControl<StackPanel>("NoticeOverlay");

    /// <summary>The smallest card a drag of the corner makes: a couple of short lines of text.</summary>
    private const double MinimumCardWidth = 120;
    private const double MinimumCardHeight = 70;

    private enum CardDrag { None, Move, Resize }

    private CardDrag _cardDrag;
    private Point _cardDragPress;
    private Rect _cardDragStart;

    internal void WireStickyNoteCard()
    {
        PopupHost.PointerPressed += OnCardPressed;
        PopupHost.PointerMoved += OnCardPointerMoved;
        PopupHost.PointerReleased += (_, e) => EndCardDrag(e.Pointer);
        PopupHost.PointerCaptureLost += (_, _) => EndCardDrag(null);
        Layer.SizeChanged += (_, _) =>
        {
            if (_window.DataContext is MainWindowViewModel viewModel)
                RepositionStickyNotePopup(viewModel);
        };
    }

    internal void RepositionStickyNotePopup(MainWindowViewModel viewModel)
    {
        var popup = viewModel.StickyNotes.StickyNotePopup;
        if (popup == null)
            _cardDrag = CardDrag.None;
        if (popup == null || _window.Viewer == null || _cardDrag != CardDrag.None)
            return;

        var dips = _window.Viewer.GetViewerPositionForPageRect(popup.PageNumber, popup.DisplayRect);
        if (dips == null)
            return;

        var anchor = new Point(dips.Value.Left, dips.Value.Top);
        var inDocumentArea = _window.Viewer.TranslatePoint(anchor, DocumentArea) ?? anchor;

        var area = DocumentArea.Bounds.Size;
        if (popup.NeedsBringIntoView && area.Width > 0 && area.Height > 0 &&
            popup.DisplayRect.Width > 0 && popup.DisplayRect.Height > 0)
        {
            popup.NeedsBringIntoView = false;
            const double edge = 8;
            var dx = IntoView(inDocumentArea.X - edge, dips.Value.Width, area.Width - 2 * edge);
            var dy = IntoView(inDocumentArea.Y - edge, dips.Value.Height, area.Height - 2 * edge);
            if (dx != 0 || dy != 0)
            {
                var dipsPerPoint = dips.Value.Width / popup.DisplayRect.Width;
                popup.MoveNewCardBy(dx / dipsPerPoint, -dy / dipsPerPoint);
                RepositionStickyNotePopup(viewModel);
                return;
            }
        }

        popup.CardWidthDips = Math.Max(1, dips.Value.Width);
        popup.CardHeightDips = Math.Max(1, dips.Value.Height);

        if (popup.FloatingAt is { } floating)
        {
            Layer.Clip = null;
            PlaceCard(KeepInLayer(new Point(floating.X, floating.Y), popup));
            return;
        }

        var top = Math.Max(0, inDocumentArea.Y);
        if (NoticeOverlay is { IsVisible: true } notices &&
            notices.Bounds.Height > 0 &&
            notices.TranslatePoint(new Point(0, notices.Bounds.Height), DocumentArea) is { } noticesBottom &&
            top < noticesBottom.Y)
        {
            top = noticesBottom.Y + 4;
        }

        var areaInLayer = DocumentArea.TranslatePoint(default, Layer) ?? default;
        Layer.Clip = new RectangleGeometry(new Rect(areaInLayer, area));
        PlaceCard(new Point(areaInLayer.X + Math.Max(0, inDocumentArea.X), areaInLayer.Y + top));
    }

    private void PlaceCard(Point inLayer) => PopupHost.Margin = new Thickness(inLayer.X, inLayer.Y, 0, 0);

    private Point KeepInLayer(Point at, StickyNotePopupViewModel popup)
    {
        var layer = Layer.Bounds.Size;
        return new Point(
            Math.Clamp(at.X, 0, Math.Max(0, layer.Width - popup.CardWidthDips)),
            Math.Clamp(at.Y, 0, Math.Max(0, layer.Height - popup.CardHeightDips)));
    }

    private static double IntoView(double start, double length, double limit)
    {
        var shift = start + length > limit ? limit - (start + length) : 0;
        return start + shift < 0 ? -start : shift;
    }

    private void OnCardPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_window.DataContext is not MainWindowViewModel { StickyNotes.StickyNotePopup: { } popup } viewModel ||
            !e.GetCurrentPoint(_window).Properties.IsLeftButtonPressed || e.Source is not Visual source)
        {
            return;
        }

        var part = source.GetSelfAndVisualAncestors().OfType<Control>()
            .Select(control => control.Name)
            .FirstOrDefault(name => name is "NoteMoveStrip" or "NoteResizeGrip");
        if (part == null)
            return;
        e.Handled = true;
        if (part == "NoteResizeGrip" && !viewModel.StickyNotes.MayResizeOpenCard())
            return;

        _cardDrag = part == "NoteMoveStrip" ? CardDrag.Move : CardDrag.Resize;
        _cardDragPress = e.GetPosition(Layer);
        _cardDragStart = new Rect(
            PopupHost.Margin.Left, PopupHost.Margin.Top, popup.CardWidthDips, popup.CardHeightDips);
        e.Pointer.Capture(PopupHost);
    }

    private void OnCardPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_cardDrag == CardDrag.None || _window.DataContext is not MainWindowViewModel { StickyNotes.StickyNotePopup: { } popup })
            return;

        e.Handled = true;
        var by = e.GetPosition(Layer) - _cardDragPress;
        if (_cardDrag == CardDrag.Move)
        {
            if (by == default)
                return;
            Layer.Clip = null;
            var at = KeepInLayer(_cardDragStart.Position + by, popup);
            popup.FloatingAt = (at.X, at.Y);
            PlaceCard(at);
            return;
        }

        var layer = Layer.Bounds.Size;
        var page = PageInViewer(popup)?.Dips.Size ?? layer;
        popup.CardWidthDips = Limit(
            _cardDragStart.Width, by.X, MinimumCardWidth, Math.Min(page.Width, layer.Width - _cardDragStart.X));
        popup.CardHeightDips = Limit(
            _cardDragStart.Height, by.Y, MinimumCardHeight, Math.Min(page.Height, layer.Height - _cardDragStart.Y));
    }

    private static double Limit(double start, double by, double minimum, double maximum) =>
        Math.Clamp(start + by, Math.Min(start, minimum), Math.Max(start, maximum));

    private void EndCardDrag(IPointer? pointer)
    {
        var drag = _cardDrag;
        if (drag == CardDrag.None)
            return;
        _cardDrag = CardDrag.None;
        pointer?.Capture(null);
        if (_window.DataContext is not MainWindowViewModel { StickyNotes.StickyNotePopup: { } popup } viewModel)
            return;

        if (drag == CardDrag.Resize)
            KeepCardSize(viewModel, popup);
        PopupHost.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.Focus();
    }

    private void KeepCardSize(MainWindowViewModel viewModel, StickyNotePopupViewModel popup)
    {
        if ((popup.CardWidthDips == _cardDragStart.Width && popup.CardHeightDips == _cardDragStart.Height) ||
            PageInViewer(popup) is not { } page)
        {
            return;
        }

        popup.Resize(ResizedCard(
            popup.DisplayRect, popup.CardWidthDips / page.DipsPerPoint, popup.CardHeightDips / page.DipsPerPoint, page.Rotation));
        viewModel.RecoveryActions.NoteTyping();
        RepositionStickyNotePopup(viewModel);

        var shown = new Point(PopupHost.Margin.Left, PopupHost.Margin.Top);
        if (popup.FloatingAt == null &&
            (Math.Abs(shown.X - _cardDragStart.X) > 1 || Math.Abs(shown.Y - _cardDragStart.Y) > 1))
        {
            popup.FloatingAt = (_cardDragStart.X, _cardDragStart.Y);
            RepositionStickyNotePopup(viewModel);
        }
    }

    private (Rect Dips, double DipsPerPoint, int Rotation)? PageInViewer(StickyNotePopupViewModel popup)
    {
        if (_window.Viewer is not { Document: { } document } viewer ||
            popup.PageNumber < 1 || popup.PageNumber > document.PageCount)
        {
            return null;
        }

        var box = document.GetPage(popup.PageNumber).EffectiveCropBox.Normalize();
        var lowerLeft = new PdfRectangle(box.Left, box.Bottom, box.Left + box.Width / 2, box.Bottom + box.Height / 2);
        if (viewer.GetViewerPositionForPageRect(popup.PageNumber, box) is not { } page ||
            viewer.GetViewerPositionForPageRect(popup.PageNumber, lowerLeft) is not { } quarter)
        {
            return null;
        }

        var onLeft = quarter.Center.X < page.Center.X;
        var onTop = quarter.Center.Y < page.Center.Y;
        var rotation = (onLeft, onTop) switch
        {
            (true, false) => 0,
            (true, true) => 90,
            (false, true) => 180,
            (false, false) => 270,
        };
        return (page, Math.Sqrt(page.Width * page.Height / (box.Width * box.Height)), rotation);
    }

    internal static PdfRectangle ResizedCard(PdfRectangle card, double width, double height, int rotation)
    {
        var r = card.Normalize();
        return rotation switch
        {
            90 => new PdfRectangle(r.Left, r.Bottom, r.Left + height, r.Bottom + width),
            180 => new PdfRectangle(r.Right - width, r.Bottom, r.Right, r.Bottom + height),
            270 => new PdfRectangle(r.Right - height, r.Top - width, r.Right, r.Top),
            _ => new PdfRectangle(r.Left, r.Top - height, r.Left + width, r.Top),
        };
    }
}
