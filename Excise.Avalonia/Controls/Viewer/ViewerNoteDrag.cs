using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Avalonia.Controls;

/// <summary>
/// A press on a sticky note: a click that opens it or a drag that moves it (#1788, #1794). The one
/// owner of that press, which no tool takes part in, from the button going down to its release.
/// </summary>
internal sealed class ViewerNoteDrag
{
    private readonly PdfViewerControl _viewer;
    private readonly ViewerPointerMapping _mapping;
    private readonly ViewerAnnotationPointer _annotations;
    internal ViewerNoteDrag(PdfViewerControl viewer, ViewerPointerMapping mapping, ViewerAnnotationPointer annotations)
    {
        _viewer = viewer;
        _mapping = mapping;
        _annotations = annotations;
    }

    /// <summary>
    /// Click-vs-drag disambiguation for an ambient press on an existing,
    /// resting sticky note (#1794) — staged on press, resolved on release.
    /// </summary>
    /// <param name="IconRect">The note's own /Rect — its identity, unaffected by a move (#1797).</param>
    /// <param name="CardRect">The card's current /Rect (linked /Popup's own /Rect) — what a drag actually repositions.</param>
    private readonly record struct NotePress(
        int PageNumber, PdfRectangle IconRect, PdfRectangle CardRect, Point PressDips, double PressPdfX, double PressPdfY);

    private NotePress? _press;

    /// <summary>
    /// A note is pressed and not yet released (#1794). The design is "apply on release", not a live
    /// drag-follow, so a move has nothing to draw.
    /// </summary>
    internal bool IsPressed => _press != null;

    /// <summary>
    /// True while the current press is on a sticky-note icon that sits over a form-field input
    /// (#2524). Set by <see cref="OnNoteOverFormFieldPressedTunnel"/>.
    /// </summary>
    internal bool TookPressFromField { get; private set; }

    /// <summary>
    /// Mode-agnostic (#1788, drag added #1794): an existing sticky note's card is ambient —
    /// reachable regardless of which tool is active.
    /// </summary>
    internal bool TryPress(PointerPressedEventArgs e)
    {
        var note = _annotations.HitTestStickyNoteForEvent(e, out var pageNumber);
        if (note == null)
            return false;
        if (_viewer.InteractionMode == InteractionMode.None)
            _viewer.SelectAnnotation(pageNumber, note);
        var cardRect = note.PopupRect ?? note.Rect;
        _press = _mapping.TryMapPointerToContent(e, out _, out var pressPdfX, out var pressPdfY)
            ? new NotePress(pageNumber, note.Rect, cardRect, _viewer.GetPressPoint(e), pressPdfX, pressPdfY)
            : null;
        if (_press == null)
            _viewer.RaiseStickyNoteClicked(new StickyNoteClickedEventArgs(pageNumber, note.Rect));
        e.Handled = true;
        return true;
    }

    /// <summary>Resolve the press, if a note has it.</summary>
    internal bool TryRelease(PointerReleasedEventArgs e)
    {
        if (_press is not { } press)
            return false;
        _press = null;
        TookPressFromField = false;
        ResolveDragOrClick(press, e);
        e.Handled = true;
        return true;
    }

    /// <summary>
    /// How far, in DIPs, a press on a note may move and still be a click (open the note);
    /// past it, a drag (move the note). Matches the "4-6 DIPs" a plain click
    /// with an unsteady hand still produces, without so wide a deadzone that a
    /// real short drag reads as a click.
    /// </summary>
    internal const double StickyNoteDragThreshold = 5.0;

    /// <summary>
    /// Resolve the sticky-note candidate <see cref="TryPress"/>
    /// staged: a plain click re-fires the existing #1788 <see cref="StickyNoteClicked"/>
    /// behavior; a drag past <see cref="StickyNoteDragThreshold"/> fires
    /// <see cref="StickyNoteMoved"/> instead (#1794).
    /// </summary>
    /// <remarks>
    /// Maps BOTH the press and release points through <see cref="ViewerPointerMapping.TryMapPointerToContent(PointerEventArgs, out int, out double, out double)"/>
    /// rather than scaling a DIPs delta — that one call already carries the
    /// y-flip and zoom the "convert once at the boundary" rule exists for, so
    /// subtracting its two outputs handles both for free. If the release maps
    /// to no page, or a DIFFERENT page than the press, the move is cancelled
    /// (treated as neither a click nor a move) rather than silently
    /// relocating the note across pages or off the document entirely.
    /// </remarks>
    private void ResolveDragOrClick(NotePress candidate, PointerEventArgs e)
    {
        var releaseDips = _viewer.GetPressPoint(e);
        var movedPastThreshold =
            Math.Abs(releaseDips.X - candidate.PressDips.X) > StickyNoteDragThreshold ||
            Math.Abs(releaseDips.Y - candidate.PressDips.Y) > StickyNoteDragThreshold;

        if (!movedPastThreshold)
        {
            _viewer.RaiseStickyNoteClicked(new StickyNoteClickedEventArgs(candidate.PageNumber, candidate.IconRect));
            return;
        }

        if (!_mapping.TryMapPointerToContent(e, out var releasePageNumber, out var releasePdfX, out var releasePdfY) ||
            releasePageNumber != candidate.PageNumber ||
            _viewer.Document == null)
        {
            return;
        }

        // #2455: at rest a note is its icon, so a drag moves the note: its own /Rect, kept on the
        // page, and its card by the same distance, so the card still opens beside the icon.
        var page = _viewer.Document.GetPage(candidate.PageNumber);
        var dx = releasePdfX - candidate.PressPdfX;
        var dy = releasePdfY - candidate.PressPdfY;
        var newIconRect = ClampRectToPage(Translate(candidate.IconRect, dx, dy), page);
        dx = newIconRect.Left - candidate.IconRect.Left;
        dy = newIconRect.Bottom - candidate.IconRect.Bottom;
        var newCardRect = ClampRectToPage(Translate(candidate.CardRect, dx, dy), page);

        _viewer.RaiseStickyNoteMoved(new StickyNoteMovedEventArgs(candidate.PageNumber, candidate.IconRect, newIconRect, newCardRect));
    }

    internal static PdfRectangle Translate(PdfRectangle rect, double dx, double dy) =>
        new(rect.Left + dx, rect.Bottom + dy, rect.Right + dx, rect.Top + dy);

    /// <summary>
    /// Keep a moved note's rect inside its page's /MediaBox by translating it
    /// (never resizing) — the drag counterpart of
    /// <c>MainWindowViewModel.ClampRectToPage</c>, which does the same for a
    /// freshly-placed note. Not shared code: the two live on opposite sides of
    /// the ViewModel/Control boundary and each is a few lines.
    /// </summary>
    private static PdfRectangle ClampRectToPage(PdfRectangle rect, PdfPage page)
    {
        var box = page.MediaBox.Normalize();
        var width = rect.Right - rect.Left;
        var height = rect.Top - rect.Bottom;

        var left = Math.Clamp(rect.Left, box.Left, Math.Max(box.Left, box.Right - width));
        var bottom = Math.Clamp(rect.Bottom, box.Bottom, Math.Max(box.Bottom, box.Top - height));

        return new PdfRectangle(left, bottom, left + width, bottom + height);
    }

    /// <summary>
    /// A note's icon drawn over a form field belongs to the note (#2524): the field's input is a
    /// control above the page, so without this the press focused the field and the note never
    /// opened. Runs on the tunnel pass, before the input sees the press, and takes the press from
    /// it; the bubble handler then stages the note's click or drag as for any other note.
    /// </summary>
    internal void OnNoteOverFormFieldPressedTunnel(object? sender, PointerPressedEventArgs e)
    {
        TookPressFromField = false;
        if (!e.GetCurrentPoint(_viewer).Properties.IsLeftButtonPressed || !IsFormFieldInputEvent(e))
            return;
        if (_annotations.HitTestStickyNoteForEvent(e, out _) == null)
            return;
        TookPressFromField = true;
        e.Handled = true;
    }

    /// <summary>Whether the event comes from a form field's input, in either view.</summary>
    internal static bool IsFormFieldInputEvent(RoutedEventArgs e)
    {
        for (var current = e.Source as StyledElement; current != null; current = current.Parent)
        {
            if (current is Control { Tag: PdfField })
                return true;
        }
        return false;
    }
}
