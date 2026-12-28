using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Avalonia.Controls;

/// <summary>Text selection from the pointer (#2320, #2387, #2462).</summary>
internal sealed class ViewerSelectionPointer
{
    private readonly PdfViewerControl _viewer;
    private readonly ViewerPointerMapping _mapping;
    internal ViewerSelectionPointer(PdfViewerControl viewer, ViewerPointerMapping mapping)
    {
        _viewer = viewer;
        _mapping = mapping;
    }



    internal static bool IsWithinClick(Vector moved) => Math.Abs(moved.X) + Math.Abs(moved.Y) < ViewerWheelPan.LeftPanStartDistance;



    /// <summary>A left press on selected text that has not yet moved far enough to drag it (#2462).</summary>
    private PointerPressedEventArgs? _selectionDragPress;



    /// <summary>#2462: a press on selected text may be a drag of it; the move or the release decides.</summary>
    internal bool TryBeginDrag(PointerPressedEventArgs e)
    {
        _selectionDragPress = null;
        if (!MayDragSelection(e))
            return false;
        _selectionDragPress = e;
        e.Handled = true;
        return true;
    }



    /// <summary>True while selected text is pressed, so nothing else takes the move.</summary>
    internal bool TryContinueDrag(PointerEventArgs e)
    {
        if (_selectionDragPress is not { } dragPress)
            return false;
        if (!e.GetCurrentPoint(_viewer).Properties.IsLeftButtonPressed)
        {
            _selectionDragPress = null; // the release went elsewhere
            return false;
        }

        e.Handled = true;
        var moved = e.GetPosition(_viewer) - dragPress.GetPosition(_viewer);
        if (Math.Abs(moved.X) + Math.Abs(moved.Y) < ViewerWheelPan.LeftPanStartDistance)
            return true;
        _selectionDragPress = null;
        _viewer.RaiseSelectionDragRequested( dragPress);
        return true;
    }



    /// <summary>A click on the selection, not a drag of it: clear it, as in other readers.</summary>
    internal bool TryEndDrag(PointerReleasedEventArgs e)
    {
        if (_selectionDragPress == null)
            return false;
        _selectionDragPress = null;
        ClearTextSelectionAfterClick();
        e.Handled = true;
        return true;
    }



    internal bool CanStartSelectionDrag =>
        _viewer.IsSelectionDragEnabled && _viewer.HasSelectionDragRequested &&
        _viewer.InteractionMode is InteractionMode.None or InteractionMode.TextSelection;



    /// <summary>
    /// Whether a press is on selected text, and so may drag it. The second press of a double-click
    /// selects again instead.
    /// </summary>
    internal bool MayDragSelection(PointerPressedEventArgs e) =>
        CanStartSelectionDrag && e.ClickCount == 1 &&
        e.GetCurrentPoint(_viewer).Properties.IsLeftButtonPressed && IsPointerOverSelection(e);



    /// <summary>Whether the pointer is on the highlight of the selected text, in either view.</summary>
    internal bool IsPointerOverSelection(PointerEventArgs e) =>
        _viewer.ViewMode == PdfViewMode.Continuous
            ? _mapping.TryMapPointerToContent(e, out var pageNumber, out var pdfX, out var pdfY) &&
              _viewer.ContinuousPart.IsOverSelection(pageNumber, pdfX, pdfY)
            : _viewer.SinglePagePart.IsOverSelection(e);



    /// <summary>
    /// Whether <paramref name="point"/> is on one of a selection's glyph boxes, or in a word gap
    /// between two of them on a line.
    /// </summary>
    internal static bool IsOnHighlight(IEnumerable<Rect> glyphs, Point point)
    {
        bool before = false, after = false;
        foreach (var r in glyphs)
        {
            if (point.Y < r.Top || point.Y > r.Bottom) continue;
            if (point.X >= r.Left && point.X <= r.Right) return true;
            if (point.X > r.Right) before |= point.X - r.Right <= r.Height;
            else after |= r.Left - point.X <= r.Height;
        }
        return before && after;
    }



    /// <summary>Where a no-tool press off text went down; a release near it is a click (#2387).</summary>
    private Point? _noToolClickStart;



    /// <summary>#2387: a click (not a pan) off text clears the selection; decided on release.</summary>
    internal void PressOffText(PointerPressedEventArgs e) => _noToolClickStart = e.GetPosition(_viewer);



    /// <summary>The release of a press that <see cref="PressOffText"/> was told of, if there was one.</summary>
    internal void ReleaseOffText(PointerReleasedEventArgs e)
    {
        if (_noToolClickStart is not { } clickStart)
            return;
        _noToolClickStart = null;
        if (IsWithinClick(e.GetPosition(_viewer) - clickStart))
            ClearTextSelectionAfterClick();
    }



    /// <summary>
    /// A click off text with no tool active clears the selection, as in other readers (#2387):
    /// both views' highlights, and an empty <see cref="TextSelected"/> so the host drops its copy.
    /// </summary>
    internal void ClearTextSelectionAfterClick() => ClearTextSelection();



    /// <summary>Select nothing: both views' highlights go, and an empty <see cref="TextSelected"/> tells the host.</summary>
    public void ClearTextSelection()
    {
        _viewer.ForgetFingerSelection();
        _viewer.ClearSelectionHighlight();
        _viewer.ClearContinuousSelectionHighlight();
        _viewer.RaiseTextSelected( new TextSelectedEventArgs(string.Empty, null, System.Array.Empty<PdfRectangle>()));
    }



    /// <summary>
    /// Whether the pointer is on a line of text: inside a glyph, or between glyphs of one line
    /// (a word space), so a drag started between two words still selects (#2320). Never throws:
    /// it runs on every pointer move with no tool active. <paramref name="cachedLettersOnly"/>
    /// is for the hover cursor: it never extracts a page's letters on a pointer move, so a heavy
    /// page the pointer crosses cannot stall input; a press extracts them as the selection tool does.
    /// </summary>
    internal bool IsPointerOverText(PointerEventArgs e, bool cachedLettersOnly = false)
    {
        try
        {
            return _mapping.TryMapPointerToContent(e, out var pageNumber, out var pdfX, out var pdfY) &&
                   IsOverText(pageNumber, pdfX, pdfY, cachedLettersOnly);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return false;
        }
    }



    internal bool IsOverText(int pageNumber, double pdfX, double pdfY, bool cachedLettersOnly)
    {
        var page = _viewer.Document!.GetPage(pageNumber);
        var letters = cachedLettersOnly ? page.CachedLettersOrNull : page.Letters;
        if (letters == null || letters.Count == 0)
            return false;
        var nearest = TextSelectionEngine.HitTest(letters, pdfX, pdfY);
        if (nearest == null)
            return false;
        var r = nearest.GlyphRectangle;
        var slack = Math.Max(1.0, r.Top - r.Bottom) * 0.5;
        return pdfY >= r.Bottom && pdfY <= r.Top &&
               pdfX >= r.Left - slack && pdfX <= r.Right + slack;
    }
}
