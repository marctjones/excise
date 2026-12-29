using System;
using System.Collections.Generic;
using global::Avalonia;
using global::Avalonia.Controls;
using global::Avalonia.Threading;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Where the continuous view stands and where it is going: a page gone to that layout has not let it
/// reach, the reading position a zoom or a rebuild must keep, and the left edge a page is held at. The
/// only code that sets this view's offset for one of these reasons, so that they give way to each other
/// here: a page gone to wins over a zoom's position, which wins over a finger's plain scroll. The
/// scroller itself, its scrollbars and a pan also move the offset; <c>OnContinuousScrolled</c> hears of
/// every move.
/// </summary>
internal sealed class ContinuousScrollPosition
{
    private readonly ContinuousSlotLayout _layout;
    private ScrollViewer? _scroller;
    private IViewerState _state = null!;

    internal ContinuousScrollPosition(ContinuousSlotLayout layout) => _layout = layout;

    internal void Attach(ScrollViewer scroller, IViewerState state)
    {
        _scroller = scroller;
        _state = state;
    }

    /// <summary>A page gone to is on screen at once. One that had to wait for layout does not raise this.</summary>
    internal event Action? Landed;

    /// <summary>A zoom's or a rebuild's reading position is back on screen.</summary>
    internal event Action? KeptReadingRestored;

    // ---- What the reader is on ------------------------------------------

    /// <summary>
    /// Page a programmatic navigation is trying to reach but has not reached yet
    /// (the ScrollViewer clamps Offset to a not-yet-computed extent). While this
    /// is set, scroll events must not derive CurrentPage from the stale offset.
    /// </summary>
    internal int? PendingPage => _pendingPage;
    private int? _pendingPage;

    /// <summary>Hold the reader's page while the pages are laid out anew. The caller goes to it afterwards.</summary>
    internal void Await(int page)
    {
        _pendingPage = page;
        _pendingAttempts = 0;
    }

    /// <summary>
    /// The page last gone to and the offset that landed at. Until the reader scrolls, it is the reader's page when
    /// it is as wholly in view as any other: where two short pages show together at the end of a document, going to
    /// the last one used to name the one above it, and Bookmark This Page took that one (#2692).
    /// </summary>
    private (int Page, double OffsetY)? _landed;

    private void Land(int page)
    {
        _pendingPage = null;
        _landed = (page, _scroller!.Offset.Y);
    }

    /// <summary>The reader's page now; the caller has checked that there are slots and a scroller.</summary>
    private int PageRead(IReadOnlyList<PdfPageSlot> slots)
    {
        var offsetY = _scroller!.Offset.Y;
        var viewportHeight = _scroller.Viewport.Height;
        var reading = FindReadingContinuousPage(slots, offsetY, viewportHeight);
        if (_landed is not { } landed || landed.Page > slots.Count || Math.Abs(landed.OffsetY - offsetY) >= 1)
            return reading;
        return ShareInView(landed.Page) >= ShareInView(reading) ? landed.Page : reading;

        double ShareInView(int page)
        {
            var slot = slots[page - 1];
            var visible = Math.Min(slot.TopDip + slot.RowHeightDip, offsetY + viewportHeight) - Math.Max(slot.TopDip, offsetY);
            // To within a dip, as FindReadingContinuousPage compares them.
            return visible >= slot.RowHeightDip - 1 ? 1 : visible / slot.RowHeightDip;
        }
    }

    /// <summary>
    /// The page a command that says "current page" must act on (#1650): in
    /// continuous mode the page with the greatest visible area in the viewport,
    /// otherwise the displayed page.
    /// </summary>
    /// <remarks>
    /// The same answer the scroll handler gives <see cref="PdfViewerControl.CurrentPage"/>, read from the
    /// offset now: this is what the reader would point at and say "this page", which is
    /// what Remove Current Page, Extract, Export, Move and Rotate must use, and what the
    /// page box shows.
    /// </remarks>
    internal int MostVisiblePage
    {
        get
        {
            if (_layout.Only != null || _scroller == null || _layout.Slots is not { Count: > 0 } slots)
                return _state.CurrentPage;

            // ⚠️ A navigation still in flight must NOT be overridden. Setting
            // CurrentPage (Go To Page, a clicked link, a thumbnail) scrolls
            // asynchronously, so for a moment the anchor names the destination
            // while the offset still describes where the reader came from.
            // Answering from that offset would make a command act on the page
            // the user just navigated AWAY from — caught by
            // PageOrganizationCommandTests, which set a page and act at once.
            //
            // _pendingPage is that signal, and it is sufficient: an
            // externally set CurrentPage reaches GoTo through
            // OnCurrentPageChanged, which sets it. A second guard ("the anchor
            // page has no pixels on screen") was written and MEASURED INERT —
            // removing it left PageOrganizationCommandTests and
            // CurrentPageCommandTargetTests green — so it is not here.
            if (_pendingPage is not null)
                return _state.CurrentPage;

            return PageRead(slots);
        }
    }

    /// <summary>The reader's page by the offset now. Null while a page gone to is not reached, without pages, or with one page shown at a time.</summary>
    internal int? ReadingPage =>
        _pendingPage is null && _layout.Only == null && _scroller != null && _layout.Slots is { } slots ? PageRead(slots) : null;

    /// <summary>
    /// Fraction of the current page above the viewport top in continuous view. Negative when
    /// the page's top is below the viewport's top (the reader's page is the most visible one,
    /// so the page above can still show a strip); <paramref name="allowNegative"/> false clamps
    /// that to the page's top, for a view that can only start at a page.
    /// </summary>
    internal double IntraPageFraction(bool allowNegative = false)
    {
        if (_scroller == null || _layout.Slots == null) return 0;
        int idx = _state.CurrentPage - 1;
        if (idx < 0 || idx >= _layout.Slots.Count) return 0;
        var slot = _layout.Slots[idx];
        if (slot.DisplayHeight <= 0) return 0;
        return Math.Clamp(
            (_scroller.Offset.Y - slot.TopDip) / slot.DisplayHeight, allowNegative ? -1 : 0, 0.99);
    }

    // ---- Moves --------------------------------------------------------------

    /// <summary>To the top left. The view is losing its pages.</summary>
    internal void ScrollToStart()
    {
        if (_scroller != null) _scroller.Offset = default;
    }

    /// <summary>To <paramref name="x"/> from the left edge, for a search match off to the side.</summary>
    internal void ScrollSideways(double x) => _scroller!.Offset = new Vector(x, _scroller.Offset.Y);

    /// <summary>The pages are being replaced: drop a page gone to, and the page last landed on.</summary>
    internal void Forget()
    {
        _pendingPage = null;
        _landed = null;
    }

    /// <summary>
    /// What stays at the left edge of the view, so that a page wider than the view scrolls up and down
    /// only (#2695): see <see cref="PdfViewerControl.HeldLeft"/>.
    /// </summary>
    internal double? HeldLeft
    {
        get => _heldLeft;
        set
        {
            _heldLeft = value;
            KeepHeldLeft();
        }
    }

    private double? _heldLeft;

    /// <summary>
    /// The scroller has a new extent: whatever waits for layout can go on.
    /// </summary>
    internal void OnExtentChanged()
    {
        // Re-apply a pending zoom anchor once layout gives the
        // ScrollViewer its post-re-layout extent. POSTED, not applied
        // synchronously — an Offset write inside the extent-change
        // notification is re-clamped by the ScrollViewer's own layout
        // coercion and silently lost (#700).
        if (_pendingZoomAnchorPage > 0)
            Dispatcher.UIThread.Post(ApplyPendingZoomAnchor, DispatcherPriority.Loaded);
        // #2393: a navigation waiting for the layout at a new zoom.
        if (_pendingPage is not null)
            Dispatcher.UIThread.Post(RetryPendingScroll, DispatcherPriority.Loaded);
        if (_heldLeft is not null)
            Dispatcher.UIThread.Post(() => KeepHeldLeft(), DispatcherPriority.Loaded);
    }

    /// <summary>
    /// The page list was laid out. A zoom anchor waits for this pass (#2390); the extent may not have
    /// changed, so nothing else would apply it.
    /// </summary>
    internal void OnLayoutPass()
    {
        if (_pendingZoomAnchorPage > 0)
            Dispatcher.UIThread.Post(ApplyPendingZoomAnchor, DispatcherPriority.Loaded);
    }

    // ---- Keeping the reading position ------------------------------------

    /// <summary>A reading position on the old layout, for <see cref="RestoreReading"/> on the new one.</summary>
    /// <param name="Anchor">The page and the place on it at the line that holds still.</param>
    /// <param name="AnchorHeight">That page's height in the old layout.</param>
    /// <param name="FocusY">The line that holds still, from the viewport's top.</param>
    /// <param name="FocusFromCentreX">A gesture's point, from the middle of the pages.</param>
    /// <param name="LandsAt">Where a gesture's point goes; null when no gesture named one.</param>
    internal readonly record struct Reading(
        ReadingAnchor Anchor, double AnchorHeight, double FocusY, double FocusFromCentreX, Point? LandsAt);

    /// <summary>The reading position to keep across a new zoom. Call before the slots are laid out again.</summary>
    internal Reading CaptureReading()
    {
        // The point to hold still: a pointer gesture (#2390) names one, every other
        // zoom keeps the viewport top. Consumed here so a later zoom does not reuse it.
        var focus = _nextZoomFocus?.From;
        var landsAt = _nextZoomFocus?.To;
        _nextZoomFocus = null;
        double focusY = focus?.Y ?? 0;

        // Anchor the viewport across the re-layout (#700). Re-laying the
        // slots at a new zoom while keeping the NUMERIC scroll offset slides
        // the viewport pages away from what the user was reading — and since
        // Offset never changes, no scroll event fires and the scroll→
        // CurrentPage sync silently freezes (live trace: four zoom-outs left
        // the label on page 17 while the screen showed page ~22). Capture
        // page + intra-page fraction at the focus line (the viewport top
        // unless a gesture named a point) against the OLD layout, re-layout,
        // then restore that reading position — the offset assignment also
        // fires the sync. A pending programmatic navigation wins over anchoring.
        ReadingAnchor anchor = ReadingAnchor.None;
        double oldAnchorHeight = 0;
        double focusFromCentreX = 0;
        if (_scroller != null && _pendingPage == null)
        {
            var oldBoxes = _layout.Boxes();
            var offset = ViewportOffsetOnceAnchored(_scroller, oldBoxes);
            // A page shown alone is the anchor, also where the line is above or below it.
            anchor = _layout.Only is { } only
                ? new ReadingAnchor(only.PageNumber, (offset.Y + focusY - only.TopDip) / only.DisplayHeight)
                : ContinuousReadingAnchor.Capture(oldBoxes, offset.Y + focusY, PageGapDip);
            if (anchor.IsValid)
                oldAnchorHeight = _layout.Only?.DisplayHeight ?? oldBoxes[anchor.Page - 1].Height;
            if (focus is { } f)
                focusFromCentreX = offset.X + f.X - (_layout.ContentWidth(_scroller.Viewport.Width) / 2);
        }

        return new Reading(anchor, oldAnchorHeight, focusY, focusFromCentreX, landsAt);
    }

    /// <summary>Go back to a position from before the slots were laid out again.</summary>
    internal void RestoreReading(Reading reading)
    {
        if (!reading.Anchor.IsValid || _scroller == null || _layout.Slots == null)
            return;

        // The ScrollViewer clamps Offset against the PRE-layout extent
        // until the next layout pass, so a zoom-IN target (which grows)
        // would silently clamp short — and dispatcher-post retries drain
        // before layout ever runs (the #693 lesson). Apply via the
        // Extent observable instead.
        _pendingZoomAnchorPage = reading.Anchor.Page;
        _pendingZoomAnchorFraction = reading.Anchor.Fraction;
        _pendingZoomFocusY = reading.LandsAt?.Y ?? reading.FocusY;
        _pendingZoomFocus = null;
        if (reading.LandsAt is { } to && reading.AnchorHeight > 0)
        {
            // Horizontally the pages are centred in the scrolled content, so a point's
            // distance from the centre scales with the zoom (#2390).
            double ratio = _layout.Slots[reading.Anchor.Page - 1].RowHeightDip / reading.AnchorHeight;
            _pendingZoomFocus = (to.X, reading.FocusFromCentreX * ratio);
        }
        ApplyPendingZoomAnchor();
    }

    /// <summary>
    /// The scroll offset the viewport has once any pending zoom anchor has landed, in the
    /// current slot layout. A pinch or a trackpad's Ctrl+wheel delivers several zooms
    /// between layout passes, and the live offset still shows the zoom before the last
    /// one: anchoring the next zoom on it would drift (#2390).
    /// </summary>
    private Vector ViewportOffsetOnceAnchored(ScrollViewer scroller, IReadOnlyList<SlotBox> boxes)
    {
        if (_pendingZoomAnchorPage <= 0 || _pendingZoomAnchorPage > boxes.Count)
            return scroller.Offset;

        var viewport = scroller.Viewport;
        var y = ContinuousReadingAnchor.ResolveTarget(
                    boxes, new ReadingAnchor(_pendingZoomAnchorPage, _pendingZoomAnchorFraction))
                - _pendingZoomFocusY;
        y = ContinuousReadingAnchor.ClampToExtent(y, _layout.ContentHeight(), viewport.Height);
        var x = scroller.Offset.X;
        if (_pendingZoomFocus is { } focus)
            x = PendingFocusOffsetX(focus, _layout.ContentWidth(viewport.Width), viewport.Width);
        return new Vector(x, y);
    }

    private static double PendingFocusOffsetX((double ViewportX, double FromCentre) focus, double contentWidth, double viewportWidth) =>
        Math.Clamp((contentWidth / 2) + focus.FromCentre - focus.ViewportX, 0, Math.Max(0, contentWidth - viewportWidth));

    internal int PendingZoomAnchorPage => _pendingZoomAnchorPage;
    private int _pendingZoomAnchorPage;
    private double _pendingZoomAnchorFraction;

    /// <summary>The viewport line the pending anchor lands on: 0 (the top) unless a pointer gesture zoomed (#2390).</summary>
    private double _pendingZoomFocusY;

    /// <summary>
    /// A pointer gesture's horizontal anchor (#2390): the pointer's viewport X and the focus
    /// point's distance from the content centre at the new zoom. Null keeps the horizontal offset.
    /// </summary>
    private (double ViewportX, double FromCentre)? _pendingZoomFocus;

    /// <summary>
    /// The viewport point the next <see cref="CaptureReading"/> zooms around (#2390), and where it
    /// puts it: the same place, except in a pinch whose fingers also moved (#2680).
    /// </summary>
    private (Point From, Point To)? _nextZoomFocus;

    /// <summary>
    /// Make the next zoom change put the document point under <paramref name="from"/> (in the
    /// scroller's coordinates) at <paramref name="to"/>, instead of keeping the viewport top (#2390).
    /// The zoom may bring any part of the page there, so nothing holds its left edge any more.
    /// </summary>
    internal void ZoomNextAround(Point from, Point to)
    {
        HeldLeft = null;
        _nextZoomFocus = (from, to);
    }

    /// <summary>
    /// Scroll sideways back to <see cref="PdfViewerControl.HeldLeft"/> (#2695), whatever scrolled: a finger, a
    /// search match, or a page of another width that was laid out. False when it is there already.
    /// </summary>
    internal bool KeepHeldLeft()
    {
        if (_heldLeft is not { } left || _layout.Slots == null || _scroller is not { } scroller)
            return false;
        var offset = scroller.Offset;
        var width = Math.Max(scroller.Extent.Width, scroller.Viewport.Width);
        var x = Math.Clamp((width / 2) + (left * _state.ZoomLevel), 0, width - scroller.Viewport.Width);
        if (Math.Abs(x - offset.X) < 0.5)
            return false;
        scroller.Offset = new Vector(x, offset.Y);
        return scroller.Offset != offset;
    }

    /// <summary>Scroll by a finger's movement, also between a zoom and the layout pass that applies it (#2680).</summary>
    internal void ScrollWithFinger(Vector moved)
    {
        if (_pendingZoomAnchorPage > 0)
        {
            _pendingZoomFocusY += moved.Y;
            if (_pendingZoomFocus is { } focus)
                _pendingZoomFocus = (focus.ViewportX + moved.X, focus.FromCentre);
            ApplyPendingZoomAnchor();
        }
        else if (_scroller is { } scroller)
        {
            scroller.Offset -= moved;
        }
    }

    private bool _preserveReadingOnNextRebuild;
    private double _preservedReadingFraction;

    /// <summary>The pending anchor is a rebuild's preserved reading position, not a zoom's.</summary>
    private bool _anchorKeepsReadingPosition;

    internal void KeepReadingOnNextRebuild()
    {
        // A page shown alone keeps the scroll position by itself.
        if (_layout.Only != null || _scroller == null || _layout.Slots == null)
            return;
        // Snapshot the fraction of the reader's page (CurrentPage) NOW, while slots
        // and CurrentPage still describe the pre-mutation world. RebuildContinuous
        // re-applies it against the post-mutation CurrentPage, so page identity is
        // handled by the VM's CurrentPage tracking rather than inferred here.
        _preservedReadingFraction = IntraPageFraction(allowNegative: true);
        _preserveReadingOnNextRebuild = true;
    }

    /// <summary>
    /// The page list was rebuilt: go to the reading position kept for it. False when none was kept.
    /// </summary>
    internal bool RestoreKeptReading()
    {
        if (_preserveReadingOnNextRebuild)
        {
            // #846: a structural mutation (rotate) asked to keep the reader in
            // place. Restore CurrentPage + the snapshotted fraction through the
            // ROBUST extent-settle anchor loop (the mechanism the zoom path uses),
            // not the one-shot below — the one-shot lands once against a
            // not-yet-settled extent and is then displaced as tiles render, which
            // is the #846 "former top off-screen / bounce".
            _preserveReadingOnNextRebuild = false;
            // Anchor to CurrentPage (VM identity-tracked across rotate/remove/move)
            // at the fraction snapshotted pre-mutation. Because the fraction is
            // page-relative and the VM keeps CurrentPage on the reader's content,
            // it transfers to the page's new number for free.
            _pendingZoomAnchorPage = _state.CurrentPage;
            _pendingZoomAnchorFraction = _preservedReadingFraction;
            _pendingZoomFocusY = 0;
            _pendingZoomFocus = null;
            _anchorKeepsReadingPosition = true;
            ApplyPendingZoomAnchor();
            return true;
        }

        if (_anchorKeepsReadingPosition && _pendingZoomAnchorPage > 0)
        {
            // #2635: rebuilt again before that position was reached. A form entry does this: the pages changed,
            // then they are drawn again. Scrolling to the page here put the view at its top.
            ApplyPendingZoomAnchor();
            return true;
        }

        return false;
    }

    private void ApplyPendingZoomAnchor()
    {
        if (_pendingZoomAnchorPage <= 0 || _scroller == null || _layout.Slots == null ||
            _pendingZoomAnchorPage > _layout.Slots.Count)
        {
            return;
        }

        var boxes = _layout.Boxes();
        var anchor = new ReadingAnchor(_pendingZoomAnchorPage, _pendingZoomAnchorFraction);
        var target = ContinuousReadingAnchor.ResolveTarget(boxes, anchor) - _pendingZoomFocusY;
        // Clamp to the reachable range. If the target lies beyond it (deep
        // zoom-out near the end of the document), pinning to the max IS the anchor
        // — the viewport now covers proportionally more document. A pointer
        // anchor near the top can ask for less than 0, which pins to 0.
        var reachable = ContinuousReadingAnchor.ClampToExtent(
            target, _scroller.Extent.Height, _scroller.Viewport.Height);
        var x = _scroller.Offset.X;
        if (_pendingZoomFocus is { } focus)
            x = PendingFocusOffsetX(focus, _layout.ContentWidth(_scroller.Viewport.Width), _scroller.Viewport.Width);
        _scroller.Offset = new Vector(x, reachable);

        // A pointer anchor (#2390) has also landed horizontally: on its target, or, once the
        // panel has measured the new layout, as near as the real extent allows.
        bool xLanded = _pendingZoomFocus is null ||
                       Math.Abs(_scroller.Offset.X - x) <= 1.0 ||
                       (!_layout.AwaitsMeasure && Math.Abs(_scroller.Offset.X - Math.Clamp(x, 0,
                           Math.Max(0, _scroller.Extent.Width - _scroller.Viewport.Width))) <= 1.0);

        // Never before the panel has measured the new slot sizes: its own scroll anchoring
        // then shifts the offset by however much the pages above grew or shrank, so an
        // anchor that "landed" against the old layout ends up that far off (#2390).
        if (!_layout.AwaitsMeasure && xLanded && (Math.Abs(_scroller.Offset.Y - target) <= 1.0 ||
            (reachable < 0.5 && target < 0 && Math.Abs(_scroller.Offset.Y) <= 1.0) ||
            (reachable < target && Math.Abs(_scroller.Offset.Y - reachable) <= 1.0 && ExtentReflectsSlots())))
        {
            // Anchored (or correctly pinned at the true max). Done — the
            // permanent extent subscription stops re-posting once this is 0.
            _pendingZoomAnchorPage = 0;
            _anchorKeepsReadingPosition = false;
            KeptReadingRestored?.Invoke();
        }
        // else: the extent still reflects the pre-re-layout world; the extent
        // subscription (OnExtentChanged) posts us again when it updates.
    }

    /// <summary>The ScrollViewer's extent matches the freshly-laid-out slots.</summary>
    internal bool ExtentReflectsSlots()
    {
        if (_scroller == null || _layout.Slots == null || _layout.Slots.Count == 0)
            return true;
        return Math.Abs(_scroller.Extent.Height - _layout.ContentHeight()) < 2.0;
    }

    // ---- Going to a page --------------------------------------------------

    // Intra-page position carried across a view-mode switch (#693): the
    // fraction of the current page sitting at the viewport top.
    private double _pendingFraction;

    private int _pendingAttempts;

    internal void GoTo(int pageNumber) => GoTo(pageNumber, 0);

    /// <param name="intraPageFraction">Fraction of the page to place above the
    /// viewport top — 0 for plain navigation (outline, page number, search);
    /// the mode switch passes the carried reading position (#693).</param>
    internal void GoTo(int pageNumber, double intraPageFraction)
    {
        if (pageNumber < 1) return;
        _pendingFraction = intraPageFraction;
        // #2393: an explicit navigation supersedes the reading anchor a zoom change left
        // pending. Restoring a document sets its zoom and then its page in one turn; the
        // zoom's anchor (page 1) then landed after the page and took the reader back.
        _pendingZoomAnchorPage = 0;
        _anchorKeepsReadingPosition = false;

        // The slots may not exist yet: the document has loaded but the items panel
        // has not measured. Dropping the navigation here (the old early return) is
        // what silently swallowed "go to page N" issued right after open — the
        // caller's CurrentPage was then overwritten by the first scroll event.
        // Remember it and retry once the slots arrive.
        if (_scroller == null || _layout.Slots == null)
        {
            _pendingPage = pageNumber;
            _pendingAttempts = 0;
            Dispatcher.UIThread.Post(RetryPendingScroll, DispatcherPriority.Loaded);
            return;
        }

        if (pageNumber > _layout.Slots.Count) return;

        // #2393: the slots are laid out at a new zoom but the scroller has not measured
        // them. An offset set now clamps to the old, shorter extent and leaves the items
        // panel realizing the last page against a collapsed extent: a white page area and a
        // scroll position that matched neither. Wait for the extent instead.
        if (_layout.AwaitsMeasure)
        {
            _pendingPage = pageNumber;
            _pendingAttempts = 0;
            Dispatcher.UIThread.Post(RetryPendingScroll, DispatcherPriority.Loaded);
            return;
        }

        var slot = _layout.Slots[pageNumber - 1];
        var targetY = slot.TopDip + intraPageFraction * slot.DisplayHeight;
        var x = _scroller.Offset.X;
        _pendingPage = pageNumber; // setting the offset calls OnContinuousScrolled before it returns
        _scroller.Offset = new Vector(x, targetY);

        // A ScrollViewer CLAMPS Offset to its extent. Before layout has run the
        // extent is 0, so the assignment above silently becomes Offset.Y = 0 —
        // and OnContinuousScrolled then computes "topmost visible page = 1" and
        // overwrites CurrentPage, swallowing the navigation entirely.
        //
        // That is not a theoretical race. Open a document and immediately click
        // an outline entry, type a page number, or jump to a search hit, and the
        // jump is lost with no feedback. It only became reachable when continuous
        // scroll became the default view mode.
        //
        // So: remember where we were actually trying to go. Until we get there,
        // OnContinuousScrolled must not overwrite CurrentPage with the stale
        // offset, and we retry once layout gives the viewer a real extent.
        if (!Reached(targetY))
        {
            Dispatcher.UIThread.Post(RetryPendingScroll, DispatcherPriority.Loaded);
        }
        else
        {
            Land(pageNumber);
            Landed?.Invoke();
        }
    }

    /// <summary>
    /// Bounded so a document that never lays out cannot leave the pending page set
    /// forever — that would permanently disable the scroll -> CurrentPage sync and
    /// freeze the page number while the user scrolls.
    /// </summary>
    private const int MaxPendingAttempts = 16;

    private void RetryPendingScroll()
    {
        if (_pendingPage is not { } page) return;

        if (++_pendingAttempts > MaxPendingAttempts)
        {
            // Give up rather than spin. CurrentPage keeps the value the caller
            // asked for; only the scroll position failed to follow.
            _pendingPage = null;
            return;
        }

        // Slots still not built — the items panel hasn't measured yet. Wait.
        if (_scroller == null || _layout.Slots == null)
        {
            Dispatcher.UIThread.Post(RetryPendingScroll, DispatcherPriority.Loaded);
            return;
        }

        if (page < 1 || page > _layout.Slots.Count) { _pendingPage = null; return; }

        // #2393: still waiting for the layout pass at the new zoom. The extent subscription posts
        // the next try; this one is bounded by the attempt count like the rest.
        if (_layout.AwaitsMeasure && _pendingAttempts < MaxPendingAttempts)
        {
            Dispatcher.UIThread.Post(RetryPendingScroll, DispatcherPriority.Loaded);
            return;
        }

        var slot = _layout.Slots[page - 1];
        var targetY = slot.TopDip + _pendingFraction * slot.DisplayHeight;
        if (Reached(targetY))
        {
            Land(page);
            return;
        }

        var before = _scroller.Offset.Y;
        _scroller.Offset = new Vector(_scroller.Offset.X, targetY);

        if (Reached(targetY))
        {
            Land(page);
        }
        else if (!_scroller.Offset.Y.Equals(before))
        {
            // We moved but haven't arrived — layout is still settling. Try again.
            Dispatcher.UIThread.Post(RetryPendingScroll, DispatcherPriority.Loaded);
        }
        else
        {
            // The offset didn't budge. Either the target is genuinely unreachable
            // (a short document whose last page sits above the max scroll) or the
            // extent is still zero. Give up rather than spin: CurrentPage stays
            // where the caller asked for it, which is the honest outcome.
            _pendingPage = null;
        }
    }

    private bool Reached(double targetY)
    {
        if (_scroller == null) return false;

        // No extent yet => layout has not run => the Offset assignment was clamped
        // to 0 and we have arrived NOWHERE.
        //
        // This check is the whole fix. Without it, "clamped to max" reads as
        // arrival, and with extent 0 the max is 0 — so EVERY target looks reached
        // at offset 0. The pending-navigation latch cleared itself immediately, and
        // the scroll handler was then free to derive CurrentPage from the stale
        // offset and snap the user back to page 1. The guard was disarming itself.
        var extentHeight = _scroller.Extent.Height;
        if (extentHeight <= 0) return false;

        // With a real extent, clamped-to-max DOES count as arrival: the last page's
        // top can legitimately exceed the maximum scroll offset, and demanding exact
        // equality there would spin forever.
        var offsetY = _scroller.Offset.Y;
        var maxY = Math.Max(0, extentHeight - _scroller.Viewport.Height);
        var effectiveTarget = Math.Min(targetY, maxY);

        return Math.Abs(offsetY - effectiveTarget) < 1.0;
    }
}
