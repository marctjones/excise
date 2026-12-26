using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Text;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The continuous (reading) view (#1842): slots, tile cache, render pass, band render, composites, scroll ↔ anchor page,
/// zoom anchor, render-ahead, per-slot text selection and form fields, and the continuous
/// half of the cache budget, trims and gauges.
/// </summary>
/// <remarks>
/// <para>The code moved from the viewer's partials as it was; the members below are the
/// seam. The view reads the viewer's state through <see cref="IViewerState"/> (it declares
/// no styled property of its own, so the viewer's once-per-process class handlers stay
/// single) and reports back through plain events. It registers no attach/detach or root
/// input handlers: the viewer calls <see cref="Detach"/> and <see cref="OnAttached"/>, in
/// the order its own handlers always ran.</para>
/// <para>The pure grid math, constants and key types stay declared on
/// <see cref="PdfViewerControl"/> (tests address them as <c>PdfViewerControl.X</c>) and
/// are imported here with <c>using static</c>.</para>
/// <para>A <see cref="TemplatedControl"/> (#1842 Phase B): its template is the ControlTheme in
/// <c>ContinuousPageView.axaml</c>, which the viewer merges into its own resources, and its
/// named elements are the template parts below. The viewer applies the template when it
/// constructs the view (<see cref="PdfViewerControl"/>'s constructor), so the parts exist
/// before <see cref="Attach"/> subscribes to them, as they did when the view was a
/// <c>UserControl</c>.</para>
/// </remarks>
[TemplatePart(nameof(ContinuousScrollViewer), typeof(ScrollViewer), IsRequired = true)]
[TemplatePart(nameof(ContinuousItems), typeof(ItemsControl), IsRequired = true)]
internal sealed partial class ContinuousPageView : TemplatedControl, IPageHitSurface, IReadingPositionSource
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed",
        Justification = "Back-reference to the owning viewer, which disposes this view.")]
    private PdfViewerControl _viewer = null!;
    private IViewerState _state = null!;
    private IDisposable? _continuousOffsetSubscription;
    private IDisposable? _continuousViewportSubscription;
    private IDisposable? _continuousExtentSubscription;
    private bool _renderAheadEnabled = true;
    private readonly ContinuousRenderSchedule _schedule;
    private readonly ContinuousTileStore _tiles;
    private readonly ContinuousLookAheadScheduler _lookAhead;
    private readonly ContinuousCellBatchRenderer _cells;
    private readonly ContinuousSearchHighlights _searchHighlights;
    private readonly ContinuousFormFieldOverlay _formFields;
    private readonly ContinuousTextSelection _selection;
    private readonly ContinuousVisibleTilePass _visibleTiles;

    internal const string ContinuousFormFieldClass = "continuous-form-field";

    public ContinuousPageView()
    {
        _schedule = new ContinuousRenderSchedule();
        _tiles = new ContinuousTileStore(this, _schedule);
        _lookAhead = new ContinuousLookAheadScheduler(this, _tiles, _schedule);
        _cells = new ContinuousCellBatchRenderer(this, _tiles, _schedule, _lookAhead);
        _lookAhead.Bind(_cells);
        _searchHighlights = new ContinuousSearchHighlights(this);
        _formFields = new ContinuousFormFieldOverlay(this);
        _selection = new ContinuousTextSelection(this);
        _visibleTiles = new ContinuousVisibleTilePass(this);
    }

    /// <summary>The owning viewer, for the pipeline owners that read its public cache budget and photos.</summary>
    internal PdfViewerControl Viewer => _viewer;

    internal IViewerState State => _state;

    internal bool RenderAheadEnabled => _renderAheadEnabled;
    internal bool Detached => _continuousDetached;
    internal List<PdfPageSlot>? Slots => _continuousSlots;
    internal int? PendingContinuousPage => _pendingContinuousPage;
    internal int PendingZoomAnchorPage => _pendingZoomAnchorPage;
    internal bool SlotLayoutAwaitingMeasure => _slotLayoutAwaitingMeasure;
    internal ContinuousTileStore Tiles => _tiles;
    internal ContinuousRenderSchedule Schedule => _schedule;
    internal ContinuousLookAheadScheduler LookAhead => _lookAhead;
    internal ContinuousCellBatchRenderer Cells => _cells;
    internal bool ContinuousImageSamplesEmpty => _continuousImageSamples.IsEmpty;
    internal Func<int, IReadOnlyList<PdfField>>? PageFormFieldsProvider => _state.PageFormFieldsProvider;
    internal ReadingOrderStrategy ReadingOrderStrategy => _state.ReadingOrderStrategy;
    internal WhitespaceMode WhitespaceMode => _state.WhitespaceMode;

    internal void RaiseTextSelected(object sender, TextSelectedEventArgs e) =>
        TextSelected?.Invoke(sender, e);

    internal Excise.Core.Document.PdfPage ShownPage(Excise.Core.Document.PdfDocument document, int pageNumber) =>
        _state.ShownPage(document, pageNumber);

    // ── template parts (ContinuousPageView.axaml) ─────────────────────────────
    internal ScrollViewer ContinuousScrollViewer { get; private set; } = null!;
    internal ItemsControl ContinuousItems { get; private set; } = null!;
    private bool _templateApplied;

    /// <summary>
    /// Take the template parts. Once only: <see cref="Attach"/> subscribes to the scroller
    /// and the page list, so a second template would leave those subscriptions on parts no
    /// longer shown. The view is internal and its one theme is the viewer's, so nothing
    /// re-templates it; fail loudly if something does.
    /// </summary>
    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (_templateApplied)
            throw new InvalidOperationException(
                "ContinuousPageView was re-templated; its parts are wired once, when the viewer constructs it (#1842).");
        _templateApplied = true;

        ContinuousScrollViewer = e.NameScope.Get<ScrollViewer>(nameof(ContinuousScrollViewer));
        ContinuousItems = e.NameScope.Get<ItemsControl>(nameof(ContinuousItems));
    }

    /// <summary>Wire the view to its viewer. Called once, from the viewer's template wiring.</summary>
    internal void Attach(PdfViewerControl viewer)
    {
        _viewer = viewer;
        _state = viewer;
        SubscribeContinuous();
    }

    /// <summary>The page at the viewport top changed because the reader scrolled (#1650).</summary>
    internal event Action<int>? AnchorPageChanged;

    /// <summary>The continuous viewport's size changed.</summary>
    internal event Action<Size>? ViewportChanged;

    /// <summary>A continuous-view text selection finished (#815, #832).</summary>
    internal event EventHandler<TextSelectedEventArgs>? TextSelected;

    /// <summary>
    /// The per-document caches were dropped; the viewer drops the per-page hit-test
    /// caches that share their lifetime (#667, #1074).
    /// </summary>
    internal event Action? CachesInvalidated;

    // ── the viewer's state, read at the point of use ──────────────────────────
    internal PdfDocument? Document => _state.Document;
    internal int CurrentPage => _state.CurrentPage;
    internal double ZoomLevel => _state.ZoomLevel;
    internal PdfViewMode ViewMode => _state.ViewMode;
    private PdfPageSpread PageSpread => _state.PageSpread;
    private InteractionMode InteractionMode => _state.InteractionMode;
    private double EffectiveRenderScaling => _state.RenderScaling;
    internal bool ShowAnnotations => _state.ShowAnnotations;
    internal bool ShowCommentAnnotations => _state.ShowCommentAnnotations;
    internal bool ShowFieldAndLinkAnnotations => _state.ShowFieldAndLinkAnnotations;
    internal bool RevealHiddenAnnotations => _state.RevealHiddenAnnotations;
    internal bool HighlightFormFields => _state.HighlightFormFields;
    internal bool ShowExtendedOptionalContent => _state.ShowExtendedOptionalContent;

    private void OnScrollViewerViewportChanged(Size viewport) => ViewportChanged?.Invoke(viewport);

    /// <summary>
    /// Turn render-ahead in this view on or off (#1564); the viewer owns the switch.
    /// Turning it off cancels this view's look-ahead in flight.
    /// </summary>
    internal void SetRenderAheadEnabled(bool enabled)
    {
        _renderAheadEnabled = enabled;
        if (!enabled)
            CancelContinuousLookAhead();
    }

    /// <summary>
    /// End of life (#2165): detaches, then releases the document token source and the
    /// render gate. Not for a viewer that may be re-attached.
    /// </summary>
    public void Dispose()
    {
        Detach();
        _schedule.Dispose();
        // The gate is not disposed: renders still waiting on it release it themselves, and
        // SemaphoreSlim owns no handle until AvailableWaitHandle is read, which nothing does.
    }

    /// <summary>
    /// The viewer left the visual tree: hard-stop all continuous work so a closed viewer
    /// cannot touch a disposed document (#848), drop the scroll subscriptions and the
    /// container hooks, and cancel in-flight cell renders. <see cref="OnAttached"/> restores
    /// all of it.
    /// </summary>
    internal void Detach()
    {
        _continuousDetached = true;
        DropPreComposedBand();
        UnsubscribeContinuous();

        // Cancel in-flight grid-cell renders for the now-detached control and
        // start a fresh generation, so a re-attach renders cleanly (#848).
        CancelContinuousCellRenders();
    }

    /// <summary>
    /// The viewer is in a visual tree again: lift the hard-stop, then restore what
    /// <see cref="Detach"/> dropped (#1929). In that order, because subscribing replays the
    /// scroller's current offset and viewport at once, and the handlers they reach check the
    /// hard-stop.
    /// </summary>
    internal void OnAttached()
    {
        _continuousDetached = false;
        SubscribeContinuous();
    }

    // ── IReadingPositionSource (#693) ────────────────────────────────────────

    public double CaptureIntraPageFraction() => ContinuousIntraPageFraction();

    public void ShowAt(double intraPageFraction)
    {
        RebuildContinuous();

        // Defer the scroll-to until the items panel has measured the slots —
        // but read CurrentPage when the callback RUNS, not when it is posted.
        //
        // Capturing it here (`int target = CurrentPage;`) captured a STALE page:
        // a navigation issued between the post and the callback would be
        // overwritten by this deferred scroll dragging the user back to
        // wherever they were when the view mode flipped. Switching to
        // continuous and immediately jumping to a page did exactly that.
        Dispatcher.UIThread.Post(() => ScrollToPageContinuous(CurrentPage, intraPageFraction), DispatcherPriority.Background);
    }

    // ── IPageHitSurface (#1842 step 5) ──────────────────────────────────────

    /// <summary>
    /// True when the pointer event came from a continuous-view field input. The root
    /// handlers listen with handledEventsToo, so without this a press in a field would
    /// also start a text-selection drag and the field would never take focus.
    /// </summary>
    public bool IsOwnOverlayEvent(PointerEventArgs e)
    {
        if (InteractionMode is not (InteractionMode.None or InteractionMode.TextSelection))
            return false;

        for (var current = e.Source as StyledElement; current != null; current = current.Parent)
        {
            if (current is Control control && control.Classes.Contains(ContinuousFormFieldClass))
                return true;
        }
        return false;
    }

    /// <summary>The slot under the pointer, at <c>PointsToDip × zoom</c>.</summary>
    public bool TryMapPointToPage(PointerEventArgs e, out int pageNumber, out PdfPageRect point) =>
        TryMapItemsPointToPage(ContinuousItems is { } items ? e.GetPosition(items) : null, out pageNumber, out point);

    public bool TryMapPointToPage(Point viewerPoint, out int pageNumber, out PdfPageRect point) =>
        TryMapItemsPointToPage(
            ContinuousItems is { } items ? _viewer.TranslatePoint(viewerPoint, items) : null, out pageNumber, out point);

    private bool TryMapItemsPointToPage(Point? itemsPosition, out int pageNumber, out PdfPageRect point)
    {
        pageNumber = 0;
        point = default;
        var items = ContinuousItems;
        var slots = _continuousSlots;
        if (Document is not { } doc || items == null || slots == null || itemsPosition is not { } itemsPoint) return false;
        var zoom = ZoomLevel;
        if (zoom <= 0) return false;

        if (!TryMapContinuousPointToPage(slots, items.Bounds.Width, itemsPoint, out pageNumber, out var pagePointDip))
            return false;
        if (pageNumber < 1 || pageNumber > doc.PageCount) return false;

        point = new PdfPageRect(pageNumber, pagePointDip.X, pagePointDip.Y, 0, 0,
            PdfCoordinateSpace.ContinuousDips, PointsToDip * zoom);
        return true;
    }

    /// <summary>
    /// The inverse of <see cref="TryMapPointToPage"/> for a whole rect (#2455): where a
    /// page-space rect lands in the viewer's own coordinates, through the same slot geometry,
    /// so a host can lay its own editor over it. Null when the page has no slot yet.
    /// </summary>
    internal Rect? PdfRectToViewerDips(Excise.Core.Primitives.PdfRectangle rect, int pageNumber)
    {
        var items = ContinuousItems;
        var slots = _continuousSlots;
        if (Document is not { } doc || items == null || slots == null) return null;
        if (pageNumber < 1 || pageNumber > doc.PageCount || pageNumber > slots.Count) return null;
        var zoom = ZoomLevel;
        if (zoom <= 0) return null;

        var slot = slots[pageNumber - 1];
        if (slot.PageNumber != pageNumber) return null;

        var dips = PdfCoordinateMapper.ToContinuousDips(
            _state.ShownPage(doc, pageNumber), PdfPageRect.FromContentPoints(pageNumber, rect), PointsToDip * zoom);
        var xOffset = Math.Max(0, (items.Bounds.Width - slot.RowWidthDip) / 2) + slot.RowOffsetDip;
        var itemsPoint = new Point(dips.X + xOffset, dips.Y + slot.TopDip);
        var inViewer = items.TranslatePoint(itemsPoint, _viewer);
        return inViewer is { } origin ? new Rect(origin, new Size(dips.Width, dips.Height)) : null;
    }

    /// <summary>
    /// Select every glyph on <paramref name="page"/> (#1814), draw it and report it as a
    /// finished selection. 0 means the page filling the viewport. False when the page is
    /// out of range or has no text.
    /// </summary>
    internal bool SelectAll(int page) => _selection.SelectAll(page);

    // ── form fill (#1807): the job lives on ContinuousFormFieldOverlay ─────────

    internal void SyncContinuousSlotFormFields(PdfPageSlot slot) =>
        _formFields.SyncContinuousSlotFormFields(slot);

    internal void RedrawFieldPages(IReadOnlySet<int>? pages) =>
        _formFields.RedrawFieldPages(pages);

    internal void LetFieldsTakePresses(bool take) =>
        _formFields.LetFieldsTakePresses(take);

    private void KeepPageOfFocusedField(object? sender, FocusChangedEventArgs e) =>
        _formFields.KeepPageOfFocusedField(sender, e);

    internal static void ClearContinuousFormFields(PdfPageSlot slot) =>
        ContinuousFormFieldOverlay.ClearContinuousFormFields(slot);

    internal void RefreshContinuousFormFieldsIfChanged() =>
        _formFields.RefreshContinuousFormFieldsIfChanged();

    internal int PageOfInput(Control input) => _formFields.PageOfInput(input);

    internal IEnumerable<Control> InputsOnPage(int pageNumber) =>
        _formFields.InputsOnPage(pageNumber);

    internal bool FocusFieldOnPage(int pageNumber, FormFieldInputFactory.FocusedInput field) =>
        _formFields.FocusFieldOnPage(pageNumber, field);

    internal void KeepFieldInView(FormFieldInputFactory.FocusedInput field) =>
        _formFields.KeepFieldInView(field);

    private void ShowKeptField() => _formFields.ShowKeptField();

    internal bool RevealField(string name, int pageNumber) =>
        _formFields.RevealField(name, pageNumber);

    // ── search highlights (#2523): the job lives on ContinuousSearchHighlights ─

    internal void SetSearchHighlights(Func<int, IReadOnlyList<PdfPageRect>>? pageHighlights, IReadOnlyList<PdfPageRect> current) =>
        _searchHighlights.SetSearchHighlights(pageHighlights, current);

    internal void SyncContinuousSlotSearchHighlights(PdfPageSlot slot) =>
        _searchHighlights.SyncContinuousSlotSearchHighlights(slot);

    internal void RevealAreaContinuous(PdfPageRect area, double coveredTop = 0) =>
        _searchHighlights.RevealAreaContinuous(area, coveredTop);

    // ── text selection (#815): the job lives on ContinuousTextSelection ───────

    internal void BeginContinuousTextSelection(PointerEventArgs e) =>
        _selection.BeginContinuousTextSelection(e);

    internal void UpdateContinuousTextSelection(PointerEventArgs e) =>
        _selection.UpdateContinuousTextSelection(e);

    internal bool SelectWordAt(int pageNumber, double pdfX, double pdfY) =>
        _selection.SelectWordAt(pageNumber, pdfX, pdfY);

    internal ((int Page, Letter Letter) First, (int Page, Letter Letter) Last)? SelectionEnds() =>
        _selection.SelectionEnds();

    internal void HoldSelectionEnd(bool first) =>
        _selection.HoldSelectionEnd(first);

    internal void ExtendSelectionTo(int pageNumber, double pdfX, double pdfY) =>
        _selection.ExtendSelectionTo(pageNumber, pdfX, pdfY);

    internal void EndContinuousTextSelection() =>
        _selection.EndContinuousTextSelection();

    /// <summary>
    /// A rectangle of the document's page, in any space, as page-local continuous-view DIPs (the slot's
    /// panel). <paramref name="page"/> is the page as shown.
    /// </summary>
    internal Rect PageRectToSlot(PdfPage page, PdfPageRect rect)
    {
        var dips = PdfCoordinateMapper.ToContinuousDips(page, _state.FromDocumentPage(rect), PointsToDip * ZoomLevel);
        return new Rect(dips.X, dips.Y, dips.Width, dips.Height);
    }

    internal Visual? PageSurface(int pageNumber) =>
        _selection.PageSurface(pageNumber);

    internal bool IsOverSelection(int pageNumber, double pdfX, double pdfY) =>
        _selection.IsOverSelection(pageNumber, pdfX, pdfY);

    internal void ClearContinuousSelectionHighlight() =>
        _selection.ClearContinuousSelectionHighlight();

    internal void DrawContinuousSelectionSpan() =>
        _selection.DrawContinuousSelectionSpan();

    /// <summary>Form fields, search highlights and redaction marks for one realized slot.</summary>
    internal void SyncRealizedSlotOverlays(PdfPageSlot slot)
    {
        SyncContinuousSlotFormFields(slot);
        SyncContinuousSlotSearchHighlights(slot);
        SyncContinuousSlotRedactionMarks(slot);
    }

    internal void RunVisibleTilePass() => _visibleTiles.Run();
}
