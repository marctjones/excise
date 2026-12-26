using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Core.Primitives;
using System;
using System.Linq;

namespace Excise.App.Views;

/// <summary>
/// The open sticky-note card over the page: lays it where its page rectangle is on the screen
/// (#1788, #1797), and handles dragging its top strip to move it and its corner to resize it (#1647).
/// </summary>
internal partial class MainWindow
{
    /// <summary>The smallest card a drag of the corner makes: a couple of short lines of text.</summary>
    private const double MinimumCardWidth = 120;
    private const double MinimumCardHeight = 70;

    private enum CardDrag { None, Move, Resize }

    private CardDrag _cardDrag;
    private Point _cardDragPress;
    private Rect _cardDragStart;

    private void WireStickyNoteCard()
    {
        StickyNotePopupHost.PointerPressed += OnCardPressed;
        StickyNotePopupHost.PointerMoved += OnCardPointerMoved;
        StickyNotePopupHost.PointerReleased += (_, e) => EndCardDrag(e.Pointer);
        StickyNotePopupHost.PointerCaptureLost += (_, _) => EndCardDrag(null);
        // A smaller window must not leave a moved card out of reach.
        StickyNoteLayer.SizeChanged += (_, _) =>
        {
            if (DataContext is MainWindowViewModel viewModel)
                RepositionStickyNotePopup(viewModel);
        };
    }

    /// <summary>
    /// Positions AND SIZES the card host at the note's /Popup /Rect, where the
    /// card opens (#1788, #1797; at rest the note is only its icon, #2455), or where the user
    /// dragged it (#1647).
    /// <see cref="Excise.Avalonia.Controls.PdfViewerControl.GetViewerPositionForPageRect"/> is the one
    /// coordinate-conversion boundary crossed here — no independent DPI/zoom
    /// math lives in this file. Best-effort: if the viewer is not
    /// ready yet (document not loaded, popup null), this simply no-ops — the
    /// host's IsVisible binding already hides it while StickyNotePopup is null.
    /// </summary>
    internal void RepositionStickyNotePopup(MainWindowViewModel viewModel)
    {
        var popup = viewModel.StickyNotePopup;
        if (popup == null)
            _cardDrag = CardDrag.None;
        if (popup == null || _pdfViewerControl == null || _cardDrag != CardDrag.None)
            return;

        // #1797: DisplayRect (the linked /Popup's own /Rect), not popup.Rect
        // (the note's TRUE anchor, which stays fixed — see StickyNotePopupViewModel).
        var dips = _pdfViewerControl.GetViewerPositionForPageRect(popup.PageNumber, popup.DisplayRect);
        if (dips == null)
            return;

        var anchor = new Point(dips.Value.Left, dips.Value.Top);
        var inDocumentArea = _pdfViewerControl.TranslatePoint(anchor, DocumentArea) ?? anchor;

        // #2455: a new card placed near the window's edge would open partly off-screen. Move
        // it, once, by the overflow, in points, so the saved card is where it was typed.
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
                // Screen y grows down, PDF y up.
                popup.MoveNewCardBy(dx / dipsPerPoint, -dy / dipsPerPoint);
                RepositionStickyNotePopup(viewModel);
                return;
            }
        }

        popup.CardWidthDips = Math.Max(1, dips.Value.Width);
        popup.CardHeightDips = Math.Max(1, dips.Value.Height);

        if (popup.FloatingAt is { } floating)
        {
            StickyNoteLayer.Clip = null;
            PlaceCard(KeepInLayer(new Point(floating.X, floating.Y), popup));
            return;
        }

        var top = Math.Max(0, inDocumentArea.Y);
        // #2524: the notices float over the top of the page (the XFA notice stays until closed),
        // above this card. Open the card below them rather than under them; the note keeps its place.
        if (NoticeOverlay is { IsVisible: true } notices &&
            notices.Bounds.Height > 0 &&
            notices.TranslatePoint(new Point(0, notices.Bounds.Height), DocumentArea) is { } noticesBottom &&
            top < noticesBottom.Y)
        {
            top = noticesBottom.Y + 4;
        }

        var areaInLayer = DocumentArea.TranslatePoint(default, StickyNoteLayer) ?? default;
        StickyNoteLayer.Clip = new RectangleGeometry(new Rect(areaInLayer, area));
        PlaceCard(new Point(areaInLayer.X + Math.Max(0, inDocumentArea.X), areaInLayer.Y + top));
    }

    private void PlaceCard(Point inLayer) => StickyNotePopupHost.Margin = new Thickness(inLayer.X, inLayer.Y, 0, 0);

    private Point KeepInLayer(Point at, StickyNotePopupViewModel popup)
    {
        var layer = StickyNoteLayer.Bounds.Size;
        return new Point(
            Math.Clamp(at.X, 0, Math.Max(0, layer.Width - popup.CardWidthDips)),
            Math.Clamp(at.Y, 0, Math.Max(0, layer.Height - popup.CardHeightDips)));
    }

    /// <summary>How far to move a span starting at <paramref name="start"/> so it lies within [0, <paramref name="limit"/>]; the start wins when it cannot fit.</summary>
    private static double IntoView(double start, double length, double limit)
    {
        var shift = start + length > limit ? limit - (start + length) : 0;
        return start + shift < 0 ? -start : shift;
    }

    private void OnCardPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { StickyNotePopup: { } popup } viewModel ||
            !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.Source is not Visual source)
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
        _cardDragPress = e.GetPosition(StickyNoteLayer);
        _cardDragStart = new Rect(
            StickyNotePopupHost.Margin.Left, StickyNotePopupHost.Margin.Top, popup.CardWidthDips, popup.CardHeightDips);
        e.Pointer.Capture(StickyNotePopupHost);
    }

    private void OnCardPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_cardDrag == CardDrag.None || DataContext is not MainWindowViewModel { StickyNotePopup: { } popup })
            return;

        e.Handled = true;
        var by = e.GetPosition(StickyNoteLayer) - _cardDragPress;
        if (_cardDrag == CardDrag.Move)
        {
            if (by == default)
                return;
            StickyNoteLayer.Clip = null;
            var at = KeepInLayer(_cardDragStart.Position + by, popup);
            popup.FloatingAt = (at.X, at.Y);
            PlaceCard(at);
            return;
        }

        // No larger than the page, nor past the window's edge, where the corner would be out of reach.
        var layer = StickyNoteLayer.Bounds.Size;
        var page = PageInViewer(popup)?.Dips.Size ?? layer;
        popup.CardWidthDips = Limit(
            _cardDragStart.Width, by.X, MinimumCardWidth, Math.Min(page.Width, layer.Width - _cardDragStart.X));
        popup.CardHeightDips = Limit(
            _cardDragStart.Height, by.Y, MinimumCardHeight, Math.Min(page.Height, layer.Height - _cardDragStart.Y));
    }

    /// <summary>A length changed by a drag, within limits that never move it on their own.</summary>
    private static double Limit(double start, double by, double minimum, double maximum) =>
        Math.Clamp(start + by, Math.Min(start, minimum), Math.Max(start, maximum));

    private void EndCardDrag(IPointer? pointer)
    {
        var drag = _cardDrag;
        if (drag == CardDrag.None)
            return;
        _cardDrag = CardDrag.None; // first: releasing the capture comes back here
        pointer?.Capture(null);
        if (DataContext is not MainWindowViewModel { StickyNotePopup: { } popup } viewModel)
            return;

        if (drag == CardDrag.Resize)
            KeepCardSize(viewModel, popup);
        // The press took the caret out of the text.
        StickyNotePopupHost.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.Focus();
    }

    /// <summary>Turns the size the card was dragged to into its rectangle on the page.</summary>
    private void KeepCardSize(MainWindowViewModel viewModel, StickyNotePopupViewModel popup)
    {
        if ((popup.CardWidthDips == _cardDragStart.Width && popup.CardHeightDips == _cardDragStart.Height) ||
            PageInViewer(popup) is not { } page)
        {
            return;
        }

        popup.Resize(ResizedCard(
            popup.DisplayRect, popup.CardWidthDips / page.DipsPerPoint, popup.CardHeightDips / page.DipsPerPoint, page.Rotation));
        viewModel.NoteTyping(); // #2664: a size not written yet is unsaved work too
        RepositionStickyNotePopup(viewModel);

        // The viewer keeps a card within the page, so one near its edge would jump as it grows.
        var shown = new Point(StickyNotePopupHost.Margin.Left, StickyNotePopupHost.Margin.Top);
        if (popup.FloatingAt == null &&
            (Math.Abs(shown.X - _cardDragStart.X) > 1 || Math.Abs(shown.Y - _cardDragStart.Y) > 1))
        {
            popup.FloatingAt = (_cardDragStart.X, _cardDragStart.Y);
            RepositionStickyNotePopup(viewModel);
        }
    }

    /// <summary>The card's page as the viewer shows it: where, at what scale, and turned how far clockwise.</summary>
    private (Rect Dips, double DipsPerPoint, int Rotation)? PageInViewer(StickyNotePopupViewModel popup)
    {
        if (_pdfViewerControl is not { Document: { } document } viewer ||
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

        // The page's lower left quarter shows how the page is turned, by its own /Rotate and the view's.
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

    /// <summary>
    /// <paramref name="card"/> with a new width and height as seen on the screen, in points, its
    /// top left corner on the screen staying where it is on a page turned by <paramref name="rotation"/>.
    /// </summary>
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
