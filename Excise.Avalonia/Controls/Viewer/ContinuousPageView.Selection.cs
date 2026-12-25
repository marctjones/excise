using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;

using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Text selection in the continuous (reading) view (#815).
///
/// Single-page selection draws onto the <c>TextSelectionLayer</c> overlay above
/// the one rendered page. The continuous view has no such single overlay — it is
/// a virtualized stack of page bitmaps — so the highlight is drawn per page: each
/// <see cref="PdfPageSlot"/> carries an observable list of highlight rectangles
/// (page-local DIPs) that the DataTemplate binds to a Canvas overlay on that
/// page's Border.
///
/// The gesture reuses the exact single-page engine (<see cref="TextSelectionEngine"/>)
/// and the exact continuous pointer→page mapping the link hit-test uses
/// (<see cref="TryMapContinuousPointToPage"/> +
/// <see cref="PdfCoordinateMapper"/>'s ContinuousDips space). Nothing is
/// duplicated.
///
/// Cross-page selection (#832): the anchor (press) and focus (drag) may sit on
/// DIFFERENT pages. The span is decomposed per page — the anchor page from the
/// anchor glyph to its last reading-order glyph, every intervening page in full,
/// the focus page from its first glyph to the focus glyph (direction-aware) —
/// and each page's slot is highlighted independently via the same per-slot
/// SelectionRects overlay. The combined copied text joins the pages in reading
/// (page-number) order. Per-page reading order and word spacing still come from
/// <see cref="TextSelectionEngine"/>; a paragraph that flows across a page break
/// gets a hard line break at the boundary in the selected text. What is copied is made from
/// the same parts by <see cref="CopiedFormatting"/>, which puts it back together (#2772).
/// </summary>
internal sealed partial class ContinuousPageView
{
    private int _continuousSelectionPage;        // anchor (press) page, 1-based
    private Letter? _continuousSelectionAnchor;
    private int _continuousSelectionFocusPage;   // focus (current drag) page, 1-based
    private Letter? _continuousSelectionFocus;

    /// <summary>
    /// Per-page letter caches for continuous selection, cleared with the tile
    /// cache. Bounded to the Core per-document letter bound plus the live
    /// selection span (#1485, see <see cref="BoundedPageCache{T}"/>).
    /// </summary>
    private readonly BoundedPageCache<ContinuousPageLetters> _continuousPageLetterCache =
        new(PdfDocument.PageLetterCacheCapacity);

    private sealed record ContinuousPageLetters(
        IReadOnlyList<Letter> Raw, List<Letter> Reading, double ColumnGap)
    {
        public static readonly ContinuousPageLetters Empty =
            new(System.Array.Empty<Letter>(), new List<Letter>(), double.PositiveInfinity);
    }

    private ContinuousPageLetters GetContinuousPageLetters(int pageNumber)
    {
        if (_continuousPageLetterCache.TryGet(pageNumber, out var cached))
            return cached;

        ContinuousPageLetters result;
        try
        {
            var page = Document!.GetPage(pageNumber);
            var raw = page.Letters?.ToList() ?? new List<Letter>();
            var reading = TextSelectionEngine.SortReadingOrder(raw, ReadingOrderStrategy);
            var gap = TextSelectionEngine.EstimateColumnGap(reading);
            result = new ContinuousPageLetters(raw, reading, gap);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            result = ContinuousPageLetters.Empty;
        }

        // The anchor→focus span stays cached: its endpoints are held by
        // reference (see BoundedPageCache). No live selection pins nothing.
        int pinnedFirst = 1, pinnedLast = 0;
        if (_continuousSelectionPage > 0)
        {
            var focusPage = _continuousSelectionFocusPage > 0
                ? _continuousSelectionFocusPage
                : _continuousSelectionPage;
            pinnedFirst = Math.Min(_continuousSelectionPage, focusPage);
            pinnedLast = Math.Max(_continuousSelectionPage, focusPage);
        }
        _continuousPageLetterCache.Add(pageNumber, result, pinnedFirst, pinnedLast);
        return result;
    }

    /// <summary>
    /// Map a continuous-view pointer event to the page under it and the letter (if
    /// any) at that point, plus that page's cached letters. Uses the same slot
    /// geometry + ContinuousDips content mapping as the link hit-test (#667).
    /// </summary>
    private bool TryContinuousPointToLetter(
        PointerEventArgs e, out int pageNumber, out Letter? letter, out ContinuousPageLetters letters)
    {
        pageNumber = 0;
        letter = null;
        letters = ContinuousPageLetters.Empty;

        // The same funnel as the link hit-test (#667), on the continuous surface.
        if (!_viewer.TryMapPointerToContent(this, e, out pageNumber, out var pdfX, out var pdfY))
            return false;

        letters = GetContinuousPageLetters(pageNumber);
        letter = TextSelectionEngine.HitTest(letters.Raw, pdfX, pdfY);
        return true;
    }

    internal void BeginContinuousTextSelection(PointerEventArgs e)
    {
        ClearContinuousSelectionHighlight();
        _continuousSelectionAnchor = null;
        _continuousSelectionFocus = null;
        _continuousSelectionPage = 0;
        _continuousSelectionFocusPage = 0;

        if (!TryContinuousPointToLetter(e, out var page, out var letter, out _))
            return;

        // Remember the page even if the press missed a glyph, so a drag that
        // starts in a margin and moves onto text can still begin.
        _continuousSelectionPage = page;
        _continuousSelectionFocusPage = page;
        if (letter == null) return;

        _continuousSelectionAnchor = letter;
        _continuousSelectionFocus = letter;
        DrawContinuousSelectionSpan();
    }

    internal void UpdateContinuousTextSelection(PointerEventArgs e)
    {
        if (!TryContinuousPointToLetter(e, out var page, out var letter, out _))
            return;

        if (_continuousSelectionAnchor == null)
        {
            // The press missed a glyph but latched a page; adopt the first glyph
            // the drag reaches (on ANY page, #832) as the anchor.
            if (letter == null) return;
            _continuousSelectionPage = page;
            _continuousSelectionAnchor = letter;
            _continuousSelectionFocusPage = page;
            _continuousSelectionFocus = letter;
            DrawContinuousSelectionSpan();
            return;
        }

        // A move over a gap/margin (no glyph) keeps the current selection rather
        // than collapsing it — avoids flicker while crossing a page boundary.
        if (letter == null) return;
        if (page == _continuousSelectionFocusPage && ReferenceEquals(letter, _continuousSelectionFocus)) return;

        _continuousSelectionFocusPage = page;
        _continuousSelectionFocus = letter;
        DrawContinuousSelectionSpan();
    }

    /// <summary>
    /// Decompose the current anchor→focus selection into per-page (from, to)
    /// reading-order endpoints, in page order (#832). Same page → a single
    /// entry; a span → anchor-page tail, whole intervening pages, focus-page head
    /// (ordered so the lower page number is the start regardless of drag
    /// direction). Empty pages are skipped.
    /// </summary>
    private List<(int Page, Letter From, Letter To)> ComputeContinuousSpanEndpoints()
    {
        var result = new List<(int, Letter, Letter)>();
        if (_continuousSelectionAnchor == null || _continuousSelectionFocus == null)
            return result;

        int aPage = _continuousSelectionPage, fPage = _continuousSelectionFocusPage;
        Letter a = _continuousSelectionAnchor, f = _continuousSelectionFocus;

        if (aPage == fPage)
        {
            result.Add((aPage, a, f));
            return result;
        }

        int startPage; Letter startLet; int endPage; Letter endLet;
        if (aPage < fPage) { startPage = aPage; startLet = a; endPage = fPage; endLet = f; }
        else { startPage = fPage; startLet = f; endPage = aPage; endLet = a; }

        for (int p = startPage; p <= endPage; p++)
        {
            var lp = GetContinuousPageLetters(p);
            if (lp.Reading.Count == 0) continue;
            Letter from = p == startPage ? startLet : lp.Reading[0];
            Letter to = p == endPage ? endLet : lp.Reading[lp.Reading.Count - 1];
            result.Add((p, from, to));
        }
        return result;
    }

    // ── selecting with a finger (#2680) ─────────────────────────────────────

    /// <summary>The word a long press selected, all of which stays selected while that finger extends the selection.</summary>
    private (int Page, Letter First, Letter Last)? _pressedWord;

    /// <summary>
    /// Select the word at a content point of a page and draw it; the caller reports it. False when there is
    /// none. <see cref="ExtendSelectionTo"/> then goes on from the word, either way.
    /// </summary>
    internal bool SelectWordAt(int pageNumber, double pdfX, double pdfY)
    {
        var letters = GetContinuousPageLetters(pageNumber);
        if (TextSelectionEngine.HitTest(letters.Raw, pdfX, pdfY) is not { } hit ||
            TextSelectionEngine.WordAt(letters.Reading, hit) is not { } word)
            return false;
        _continuousSelectionPage = _continuousSelectionFocusPage = pageNumber;
        _continuousSelectionAnchor = word.First;
        _continuousSelectionFocus = word.Last;
        _pressedWord = (pageNumber, word.First, word.Last);
        DrawContinuousSelectionSpan();
        return true;
    }

    /// <summary>
    /// The selection's first and last letter in reading order, each with its page; null with nothing selected
    /// on screen.
    /// </summary>
    internal ((int Page, Letter Letter) First, (int Page, Letter Letter) Last)? SelectionEnds()
    {
        if (_continuousSelectionAnchor is not { } anchor || _continuousSelectionFocus is not { } focus ||
            _continuousSlots?.Any(s => s.SelectionRects.Count > 0) != true)
            return null;
        var a = (_continuousSelectionPage, anchor);
        var f = (_continuousSelectionFocusPage, focus);
        var anchorFirst = _continuousSelectionPage != _continuousSelectionFocusPage
            ? _continuousSelectionPage < _continuousSelectionFocusPage
            : GetContinuousPageLetters(_continuousSelectionPage).Reading is var reading &&
              reading.IndexOf(anchor) <= reading.IndexOf(focus);
        return anchorFirst ? (a, f) : (f, a);
    }

    /// <summary>Hold one end of the selection still, so that <see cref="ExtendSelectionTo"/> moves the other.</summary>
    internal void HoldSelectionEnd(bool first)
    {
        if (SelectionEnds() is not { } ends)
            return;
        _pressedWord = null;
        var (held, moving) = first ? (ends.First, ends.Last) : (ends.Last, ends.First);
        (_continuousSelectionPage, _continuousSelectionAnchor) = held;
        (_continuousSelectionFocusPage, _continuousSelectionFocus) = moving;
    }

    internal void ExtendSelectionTo(int pageNumber, double pdfX, double pdfY)
    {
        if (_continuousSelectionAnchor == null ||
            TextSelectionEngine.HitTest(GetContinuousPageLetters(pageNumber).Raw, pdfX, pdfY) is not { } letter)
            return;
        var focus = (Page: pageNumber, Letter: letter);
        if (_pressedWord is { } word)
        {
            var reading = GetContinuousPageLetters(pageNumber).Reading;
            var before = pageNumber < word.Page ||
                         (pageNumber == word.Page && reading.IndexOf(letter) < reading.IndexOf(word.First));
            var after = pageNumber > word.Page ||
                        (pageNumber == word.Page && reading.IndexOf(letter) > reading.IndexOf(word.Last));
            (_continuousSelectionPage, _continuousSelectionAnchor) = (word.Page, before ? word.Last : word.First);
            if (!before && !after)
                focus = (word.Page, word.Last);
        }
        if (focus.Page == _continuousSelectionFocusPage && ReferenceEquals(focus.Letter, _continuousSelectionFocus))
            return;
        (_continuousSelectionFocusPage, _continuousSelectionFocus) = focus;
        DrawContinuousSelectionSpan();
    }

    internal void EndContinuousTextSelection()
    {
        if (Document == null ||
            _continuousSelectionAnchor == null || _continuousSelectionFocus == null ||
            _continuousSelectionPage < 1)
            return;

        var endpoints = ComputeContinuousSpanEndpoints();
        if (endpoints.Count == 0) return;

        var parts = new List<CopiedPart>(endpoints.Count);
        var singlePageRects = new List<Rect>();
        IReadOnlyList<PdfRectangle> lineRectangles = Array.Empty<PdfRectangle>();
        var singlePageNumber = 0;

        foreach (var (p, from, to) in endpoints)
        {
            var lp = GetContinuousPageLetters(p);
            var selection = TextSelectionEngine.BuildSelection(
                lp.Reading, lp.Raw, from, to, lp.ColumnGap, WhitespaceMode);
            if (!string.IsNullOrEmpty(selection.Text)) parts.Add(new CopiedPart(Document.GetPage(p), selection.Text, selection.TextLetters));

            // The rects are page-local, so they are only meaningful for a
            // single-page selection (they give the event's PageArea, which is
            // bound to one page). For a cross-page span leave them empty —
            // the highlight lives in the per-slot overlay, and the copied Text is
            // what a multi-page selection is for.
            if (endpoints.Count == 1)
            {
                singlePageNumber = p;
                var page = _state.ShownPage(Document, p);
                singlePageRects = selection.VisualRange
                    .Select(l => ContinuousGlyphToPageLocalRect(page, l.GlyphRectangle))
                    .ToList();
                lineRectangles = TextSelectionEngine.LineRectangles(selection.VisualRange);
            }
        }

        var text = string.Join("\n", parts.Select(part => part.Text));
        Rect? bbox = singlePageRects.Count > 0 ? UnionRects(singlePageRects) : null;
        // Same space and scale ContinuousGlyphToPageLocalRect produced the rects in.
        var pageArea = bbox is { Width: > 0, Height: > 0 } b
            ? _state.ToDocumentPage(new PdfPageRect(singlePageNumber, b.X, b.Y, b.Width, b.Height,
                PdfCoordinateSpace.ContinuousDips, PointsToDip * ZoomLevel))
            : (PdfPageRect?)null;
        TextSelected?.Invoke(this, new TextSelectedEventArgs(text, pageArea, lineRectangles)
        {
            Format = SelectionFormat.For(parts, WhitespaceMode),
        });
    }

    /// <summary>Redraw the whole anchor→focus span, clearing every page first.</summary>
    private void DrawContinuousSelectionSpan()
    {
        ClearContinuousSelectionHighlight();
        if (Document == null || _continuousSlots == null) return;

        foreach (var (p, from, to) in ComputeContinuousSpanEndpoints())
        {
            var lp = GetContinuousPageLetters(p);
            var range = TextSelectionEngine.ColumnAwareRange(lp.Reading, from, to, lp.ColumnGap);
            AddContinuousPageHighlights(p, range);
        }
    }

    /// <summary>Append highlight rects for one page's selected letters (no clear).</summary>
    private void AddContinuousPageHighlights(int pageNumber, IReadOnlyList<Letter> letters)
    {
        if (_continuousSlots == null || pageNumber < 1 || pageNumber > _continuousSlots.Count)
            return;

        var slot = _continuousSlots[pageNumber - 1];
        PdfPage page;
        try { page = _state.ShownPage(Document!, pageNumber); }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { return; }

        for (int i = 0; i < letters.Count; i++)
        {
            // #833: widen degenerate ~0-width glyphs to their advance so the
            // highlight is visible on fonts that report no glyph width.
            var glyph = TextSelectionEngine.EffectiveHighlightRect(letters, i);
            var r = ContinuousGlyphToPageLocalRect(page, glyph);
            slot.SelectionRects.Add(new PdfSelectionHighlight(r.X, r.Y, r.Width, r.Height));
        }
    }

    /// <summary>A glyph's content rectangle as page-local continuous-view DIPs (the slot Border's space).</summary>
    private Rect ContinuousGlyphToPageLocalRect(PdfPage page, PdfRectangle glyph) =>
        PageRectToSlot(page, PdfPageRect.FromContentPoints(page.PageNumber, glyph));

    /// <summary>
    /// A rectangle of the document's page, in any space, as page-local continuous-view DIPs (the slot's
    /// panel). <paramref name="page"/> is the page as shown.
    /// </summary>
    internal Rect PageRectToSlot(PdfPage page, PdfPageRect rect)
    {
        var dips = PdfCoordinateMapper.ToContinuousDips(page, _state.FromDocumentPage(rect), PointsToDip * ZoomLevel);
        return new Rect(dips.X, dips.Y, dips.Width, dips.Height);
    }

    /// <summary>
    /// The panel inside <paramref name="pageNumber"/>'s slot border, whose origin is the
    /// page's top-left corner in <see cref="PageRectToSlot"/>'s space, or null while the
    /// page is not realized (scrolled out of the virtualized window).
    /// </summary>
    internal Visual? PageSurface(int pageNumber)
    {
        if (ContinuousItems == null)
            return null;
        foreach (var visual in ContinuousItems.GetVisualDescendants())
        {
            if (visual is Border { DataContext: PdfPageSlot slot, Child: Visual child } && slot.PageNumber == pageNumber)
                return child;
        }
        return null;
    }

    /// <summary>Whether a content point of a page is on the selected text's highlight there (#2462).</summary>
    internal bool IsOverSelection(int pageNumber, double pdfX, double pdfY)
    {
        if (_continuousSlots == null || pageNumber < 1 || pageNumber > _continuousSlots.Count) return false;
        var rects = _continuousSlots[pageNumber - 1].SelectionRects;
        if (rects.Count == 0) return false;
        var at = PageRectToSlot(_state.ShownPage(Document!, pageNumber),
            PdfPageRect.FromContentPoints(pageNumber, new PdfRectangle(pdfX, pdfY, pdfX, pdfY))).Position;
        return IsOnHighlight(rects.Select(r => new Rect(r.X, r.Y, r.Width, r.Height)), at);
    }

    /// <summary>Clear every page's continuous selection highlight.</summary>
    internal void ClearContinuousSelectionHighlight()
    {
        if (_continuousSlots == null) return;
        foreach (var slot in _continuousSlots)
            if (slot.SelectionRects.Count > 0)
                slot.SelectionRects.Clear();
    }
}

/// <summary>
/// One text-selection highlight rectangle in a continuous-view page's local DIP
/// space (#815). Immutable; bound by the DataTemplate to a Rectangle on the
/// page's Canvas overlay.
/// </summary>
internal sealed class PdfSelectionHighlight
{
    public PdfSelectionHighlight(double x, double y, double width, double height)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    public double X { get; }
    public double Y { get; }
    public double Width { get; }
    public double Height { get; }
}
