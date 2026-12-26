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
    private readonly ViewerPointerInteraction _pointer;
    internal ViewerSelectionPointer(PdfViewerControl viewer, ViewerPointerInteraction pointer)
    {
        _viewer = viewer;
        _pointer = pointer;
    }



    /// <summary>
    /// True while a drag selects text: in the text-selection tool, or with no tool active when the
    /// press landed on text (#2320).
    /// </summary>
    internal bool IsSelectingText =>
        _viewer.InteractionMode == InteractionMode.TextSelection || _ambientTextSelection;



    /// <summary>Where the press that began selecting text was.</summary>
    internal Point _textSelectionPress;



    internal static bool IsWithinClick(Vector moved) => Math.Abs(moved.X) + Math.Abs(moved.Y) < ViewerWheelPan.LeftPanStartDistance;



    /// <summary>A no-tool press landed on text and is selecting it (#2320).</summary>
    internal bool _ambientTextSelection;



    /// <summary>A left press on selected text that has not yet moved far enough to drag it (#2462).</summary>
    internal PointerPressedEventArgs? _selectionDragPress;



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
            ? _pointer.TryMapPointerToContent(e, out var pageNumber, out var pdfX, out var pdfY) &&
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
    internal Point? _noToolClickStart;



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
            return _pointer.TryMapPointerToContent(e, out var pageNumber, out var pdfX, out var pdfY) &&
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
