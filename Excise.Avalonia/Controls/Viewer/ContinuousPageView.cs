using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Text;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The pages (#1842), one below the other or one at a time (<see cref="SinglePageTurn"/>): slots, tile cache, render pass, band render, composites, scroll ↔ anchor page,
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
internal sealed class ContinuousPageView : TemplatedControl, IDisposable
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed",
        Justification = "Back-reference to the owning viewer, which disposes this view.")]
    internal PdfViewerControl _viewer = null!;
    internal IViewerState _state = null!;
    internal IDisposable? _continuousOffsetSubscription;
    internal IDisposable? _continuousViewportSubscription;
    internal IDisposable? _continuousExtentSubscription;
    private bool _renderAheadEnabled = true;
    internal readonly ContinuousRenderSchedule _schedule;
    internal readonly ContinuousTileStore _tiles;
    internal readonly ContinuousLookAheadScheduler _lookAhead;
    internal readonly ContinuousCellBatchRenderer _cells;
    private readonly ContinuousSearchHighlights _searchHighlights;
    internal readonly ContinuousFormFieldOverlay _formFields;
    internal readonly ContinuousTextSelection _selection;
    private readonly ContinuousRedactionMarks _redactionMarks;
    internal ContinuousMarkNotes MarkNotes { get; }
    private readonly ContinuousVisibleTilePass _visibleTiles;
    private readonly ContinuousSlotLayout _layout = new();
    internal readonly ContinuousScrollPosition Position;
    internal readonly ContinuousViewPipeline Pipeline;
    internal readonly ContinuousBandCompose BandCompose;
    internal readonly SinglePageTurn Turn;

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
        _redactionMarks = new ContinuousRedactionMarks(this);
        MarkNotes = new ContinuousMarkNotes(this);
        _visibleTiles = new ContinuousVisibleTilePass(this);
        Position = new ContinuousScrollPosition(_layout);
        Position.KeptReadingRestored += ShowKeptField;
        Pipeline = new ContinuousViewPipeline(this, _layout, Position);
        BandCompose = new ContinuousBandCompose(this);
        Turn = new SinglePageTurn(this, _layout);
    }

    /// <summary>The owning viewer, for the pipeline owners that read its public cache budget and photos.</summary>
    internal PdfViewerControl Viewer => _viewer;

    internal IViewerState State => _state;

    internal bool RenderAheadEnabled => _renderAheadEnabled;
    internal bool Detached => Pipeline.Detached;
    internal List<PdfPageSlot>? Slots => _layout.Slots;
    /// <summary>The page on screen where one page shows at a time; null where the pages follow each other.</summary>
    internal PdfPageSlot? ShownAlone => _layout.Only;
    internal int? PendingContinuousPage => Position.PendingPage;
    internal int PendingZoomAnchorPage => Position.PendingZoomAnchorPage;
    internal bool SlotLayoutAwaitingMeasure => _layout.AwaitsMeasure;
    internal ContinuousTileStore Tiles => _tiles;
    internal ContinuousRenderSchedule Schedule => _schedule;
    internal ContinuousLookAheadScheduler LookAhead => _lookAhead;
    internal ContinuousCellBatchRenderer Cells => _cells;
    internal bool ContinuousImageSamplesEmpty => Pipeline.ContinuousImageSamplesEmpty;
    internal Func<int, IReadOnlyList<PdfField>>? PageFormFieldsProvider =>
        _state.PageFormFieldsProvider ?? (_state.FormFields is { Count: > 0 } fields ? _ => fields : null);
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
        Position.Attach(ContinuousScrollViewer, viewer);
        Pipeline.SubscribeContinuous();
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
    internal PdfPageSpread PageSpread => _state.PageSpread;
    private InteractionMode InteractionMode => _state.InteractionMode;
    internal double EffectiveRenderScaling => _state.RenderScaling;
    internal bool ShowAnnotations => _state.ShowAnnotations;
    internal bool ShowCommentAnnotations => _state.ShowCommentAnnotations;
    internal bool ShowFieldAndLinkAnnotations => _state.ShowFieldAndLinkAnnotations;
    internal bool RevealHiddenAnnotations => _state.RevealHiddenAnnotations;
    internal bool HighlightFormFields => _state.HighlightFormFields;
    internal bool ShowExtendedOptionalContent => _state.ShowExtendedOptionalContent;

    internal void OnScrollViewerViewportChanged(Size viewport) => ViewportChanged?.Invoke(viewport);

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
        Pipeline.Detached = true;
        DropPreComposedBand();
        Pipeline.UnsubscribeContinuous();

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
        Pipeline.Detached = false;
        Pipeline.SubscribeContinuous();
    }

    // ── where the pointer is ─────────────────────────────────────────────────

    /// <summary>
    /// True when the pointer event came from a continuous-view field input. The root
    /// handlers listen with handledEventsToo, so without this a press in a field would
    /// also start a text-selection drag and the field would never take focus.
    /// </summary>
    public bool IsOwnOverlayEvent(PointerEventArgs e) => IsFormInputEvent(e) || PageOverlay.IsTypewriterEvent(e);

    private bool IsFormInputEvent(PointerEventArgs e)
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

    /// <summary>The page under the pointer and where on it, at <c>PointsToDip × zoom</c>; false when it is on none.</summary>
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
        var slots = Slots;
        if (Document is not { } doc || items == null || slots == null || itemsPosition is not { } itemsPoint) return false;
        var zoom = ZoomLevel;
        if (zoom <= 0) return false;

        Point pagePointDip;
        if (ShownAlone is { } only)
        {
            // Beside the page is still that page, beyond its edges.
            pageNumber = only.PageNumber;
            pagePointDip = itemsPoint - new Point(SlotLeftInItems(only), only.TopDip);
        }
        else if (!TryMapContinuousPointToPage(slots, items.Bounds.Width, itemsPoint, out pageNumber, out pagePointDip))
            return false;
        if (pageNumber < 1 || pageNumber > doc.PageCount) return false;

        point = new PdfPageRect(pageNumber, pagePointDip.X, pagePointDip.Y, 0, 0,
            PdfCoordinateSpace.ContinuousDips, PointsToDip * zoom);
        return true;
    }

    /// <summary>
    /// The page a tool pressed here works on: the page under the pointer or, beside the pages, the nearest.
    /// 0 when no page is shown.
    /// </summary>
    public int ToolPageAt(PointerEventArgs e)
    {
        if (ContinuousItems is not { } items || Slots is not { } slots)
            return 0;
        var at = e.GetPosition(items);
        double FarFrom(PdfPageSlot slot)
        {
            var page = new Rect(SlotLeftInItems(slot), slot.TopDip, slot.DisplayWidth, slot.DisplayHeight);
            var beside = Math.Max(0, Math.Max(page.X - at.X, at.X - page.Right));
            var above = Math.Max(0, Math.Max(page.Y - at.Y, at.Y - page.Bottom));
            return (beside * beside) + (above * above);
        }
        return RealizedSlots().MinBy(FarFrom)?.PageNumber ?? 0;
    }

    /// <summary>
    /// Where the pointer is on a page, in the page's viewer DIPs, which don't change with the zoom. It may
    /// lie beyond the page's edges.
    /// </summary>
    public Point ToolPointOn(PointerEventArgs e, int pageNumber)
    {
        if (OverlayOn(pageNumber) is not { } overlay)
            return default;
        var slot = Slots![pageNumber - 1];
        var at = e.GetPosition(ContinuousItems) - new Point(SlotLeftInItems(slot), slot.TopDip);
        return new Point(at.X / overlay.Scale, at.Y / overlay.Scale);
    }

    /// <summary>Where a page's overlays are drawn, in the same DIPs.</summary>
    public Canvas? LayerOn(int pageNumber, PageLayer layer) => OverlayOn(pageNumber)?.Layer(layer);

    /// <summary>The page's overlay, made on first use.</summary>
    internal PageOverlay? OverlayOn(int pageNumber)
    {
        if (Document is not { } doc || Slots is not { } slots || pageNumber < 1 || pageNumber > Math.Min(doc.PageCount, slots.Count))
            return null;
        var slot = slots[pageNumber - 1];
        return slot.Overlay ??= new PageOverlay(_state.ShownPage(doc, pageNumber), ZoomLevel);
    }

    /// <summary>
    /// The inverse of <see cref="TryMapPointToPage"/> for a whole rect (#2455): where a
    /// page-space rect lands in the viewer's own coordinates, through the same slot geometry,
    /// so a host can lay its own editor over it. Null when the page has no slot yet.
    /// </summary>
    internal Rect? PdfRectToViewerDips(Excise.Core.Primitives.PdfRectangle rect, int pageNumber)
    {
        var items = ContinuousItems;
        var slots = Slots;
        if (Document is not { } doc || items == null || slots == null) return null;
        if (pageNumber < 1 || pageNumber > doc.PageCount || pageNumber > slots.Count) return null;
        var zoom = ZoomLevel;
        if (zoom <= 0) return null;

        var slot = slots[pageNumber - 1];
        if (slot.PageNumber != pageNumber || (ShownAlone is { } only && pageNumber != only.PageNumber && pageNumber != CurrentPage))
            return null;

        var dips = PdfCoordinateMapper.ToContinuousDips(
            _state.ShownPage(doc, pageNumber), PdfPageRect.FromContentPoints(pageNumber, rect), PointsToDip * zoom);
        var itemsPoint = new Point(dips.X + SlotLeftInItems(slot), dips.Y + slot.TopDip);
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

    internal void KeepPageOfFocusedField(object? sender, FocusChangedEventArgs e) =>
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

    internal void ShowKeptField() => _formFields.ShowKeptField();
    internal void RaiseCachesInvalidated() => CachesInvalidated?.Invoke();
    internal void RaiseAnchorPageChanged(int page) => AnchorPageChanged?.Invoke(page);

    internal bool RevealField(string name, int pageNumber) =>
        _formFields.RevealField(name, pageNumber);

    // ── search highlights (#2523): the job lives on ContinuousSearchHighlights ─

    internal void SetSearchHighlights(Func<int, IReadOnlyList<PdfPageRect>>? pageHighlights, IReadOnlyList<PdfPageRect> current) =>
        _searchHighlights.SetSearchHighlights(pageHighlights, current);

    internal void SetAddedSearchHighlights(IEnumerable<PdfPageRect> areas, IEnumerable<PdfPageRect> current) =>
        _searchHighlights.SetAdded(areas, current);

    internal void AddSearchHighlight(PdfPageRect area, bool isCurrent) => _searchHighlights.Add(area, isCurrent);

    internal void SyncContinuousSlotSearchHighlights(PdfPageSlot slot) =>
        _searchHighlights.SyncContinuousSlotSearchHighlights(slot);

    internal void RevealAreaContinuous(PdfPageRect area, double coveredTop = 0) =>
        _searchHighlights.RevealAreaContinuous(area, coveredTop);

    internal List<Letter> ReadingLetters(int pageNumber) => _selection.ReadingLetters(pageNumber);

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

    /// <summary>Forget the selected text and take its highlight away.</summary>
    internal void DropSelection()
    {
        ClearContinuousSelectionHighlight();
        _selection.ForgetSelection();
    }

    internal void DrawContinuousSelectionSpan() =>
        _selection.DrawContinuousSelectionSpan();

    /// <summary>Form fields, search highlights and redaction marks for one realized slot.</summary>
    internal void SetRedactionMarks(Func<int, IReadOnlyList<PdfPageRect>>? pageMarks) =>
        _redactionMarks.SetRedactionMarks(pageMarks);

    internal void AddRedactionMark(PdfPageRect area) => _redactionMarks.Add(area);

    internal void ClearAddedRedactionMarks() => _redactionMarks.ClearAdded();

    internal void SyncContinuousSlotRedactionMarks(PdfPageSlot slot) =>
        _redactionMarks.SyncContinuousSlotRedactionMarks(slot);

    internal void SyncRealizedSlotOverlays(PdfPageSlot slot)
    {
        SyncContinuousSlotFormFields(slot);
        SyncContinuousSlotSearchHighlights(slot);
        SyncContinuousSlotRedactionMarks(slot);
        MarkNotes.Sync(slot);
    }

    internal void RunVisibleTilePass() => _visibleTiles.Run();

    /// <summary>The pages whose decoded samples render-ahead keeps (tests).</summary>
    internal IReadOnlyCollection<int> ContinuousLookAheadSamplePagesForTests => _lookAhead.SamplePagesForTests;

    internal int ContinuousLookAheadStartCount => _lookAhead.StartCount;
    internal int ContinuousLookAheadCompletedCount => _lookAhead.CompletedCount;
    internal int ContinuousLookAheadCancellationCount => _lookAhead.CancellationCount;

    /// <summary>True while a look-ahead band render is queued or running (tests).</summary>
    internal bool ContinuousLookAheadInFlight => _lookAhead.InFlight;

    /// <summary>True when the in-flight look-ahead render has been told to stop (tests).</summary>
    internal bool ContinuousLookAheadCancellationRequested => _lookAhead.CancellationRequested;

    /// <summary>The cached tiles no visible pass has used yet (tests).</summary>
    internal IReadOnlyCollection<ContinuousTileKey> ContinuousLookAheadTilesForTests => _lookAhead.TilesForTests;

    internal void MaybeScheduleContinuousLookAhead() => _lookAhead.MaybeSchedule();

    /// <summary>
    /// The offset <see cref="ScrollToPageContinuous(int)"/> lands on for
    /// <paramref name="targetPage"/>: the slot's top, clamped the way the
    /// ScrollViewer clamps it. Pure; unit-tested.
    /// </summary>
    internal static Vector PredictedContinuousOffset(
        IReadOnlyList<PdfPageSlot> slots, int targetPage, Vector offset, Size viewport, double extentHeight) =>
        ContinuousLookAheadScheduler.PredictedContinuousOffset(slots, targetPage, offset, viewport, extentHeight);

    /// <summary>
    /// Cancel the look-ahead render whatever it holds (document change,
    /// detach, disable). Its in-flight claims end in its own finally.
    /// </summary>
    internal void CancelContinuousLookAhead() => _lookAhead.CancelContinuousLookAhead();

    /// <summary>
    /// A trim released the look-ahead tiles: cancel a look-ahead render that
    /// the current bands do not need, and do not plan again at this position.
    /// </summary>
    internal void SuppressContinuousLookAheadAfterTrim() => _lookAhead.SuppressContinuousLookAheadAfterTrim();


    /// <summary>The host-configured tile budget, behind the viewer's <c>ContinuousTileCacheByteBudget</c>.</summary>
    internal long ContinuousCacheByteBudgetSetting
    {
        get => _tiles.ByteBudgetSetting;
        set => _tiles.ByteBudgetSetting = value;
    }

    /// <summary>How many band renders may run at once, behind the viewer's <c>ContinuousRenderConcurrency</c>.</summary>
    internal int ContinuousRenderConcurrency
    {
        get => _schedule.Concurrency;
        set => _schedule.Concurrency = value;
    }

    /// <summary>Tiles in the LRU now.</summary>
    internal int ContinuousCacheCount => _tiles.Count;

    /// <summary>The page slots, for tests.</summary>
    internal List<PdfPageSlot>? ContinuousSlots => Slots;

    /// <summary>
    /// A shared budget needs <paramref name="bytesWanted"/> for another
    /// viewer: evict render-ahead tiles, then other tiles outside the current
    /// bands, least recently used first, and with
    /// <paramref name="includeBands"/> the band tiles last.
    /// </summary>
    internal (int Tiles, long Bytes) EvictTilesForSharedBudget(long bytesWanted, bool includeBands) =>
        _tiles.EvictForSharedBudget(bytesWanted, includeBands);

    /// <summary>
    /// Evict tiles until the cache fits the current budget, skipping every tile
    /// of the current bands. Returns how many tiles were disposed.
    /// </summary>
    internal int EnforceContinuousCacheBudget() => _tiles.EnforceBudget();

    /// <summary>
    /// Unlink and dispose every tile whose key is not in <paramref name="keep"/>
    /// (all of them when it is null).
    /// </summary>
    internal (int Count, long Bytes, int LookAhead) TrimContinuousTiles(IReadOnlySet<ContinuousTileKey>? keep) =>
        _tiles.Trim(keep);

    /// <summary>
    /// Clear the composite of every page whose band no longer intersects the
    /// viewport — the realized slot outside the #1466 bound, which keeps its
    /// last composite until its container is recycled. Visible pages keep
    /// theirs. Released via <see cref="PdfPageSlot.ClearComposite"/>, never
    /// disposed directly.
    /// </summary>
    internal (int Count, long Bytes) ClearCompositesOutsideViewport()
    {
        if (Slots == null)
            return default;

        var viewport = ContinuousScrollViewer?.Viewport ?? default;
        var offset = ContinuousScrollViewer?.Offset ?? default;
        int count = 0;
        long bytes = 0;
        foreach (var slot in Slots)
        {
            if (slot.Bitmap is not { } composite || SlotIntersectsViewport(slot, offset, viewport))
                continue;
            bytes += ContinuousTileByteSize(composite.PixelSize.Width, composite.PixelSize.Height);
            slot.ClearComposite();
            count++;
        }
        return (count, bytes);
    }

    /// <summary>
    /// Every band tile of the pages that have a band render in flight. A Critical
    /// trim keeps these (#2304): the render completes its band from them when it
    /// lands, and nothing asks for them again if they are gone, because a trim
    /// must not cause a render (#1478). At most the visible bands' tiles.
    /// </summary>
    internal HashSet<ContinuousTileKey> ContinuousBandKeysWithRenderInFlight()
    {
        var pages = new HashSet<int>();
        foreach (var key in _schedule.InFlight)
        {
            if (_schedule.RequiredKeys.Contains(key))
                pages.Add(key.Page);
        }
        var keys = new HashSet<ContinuousTileKey>();
        if (pages.Count == 0) return keys;
        foreach (var key in _schedule.RequiredKeys)
        {
            if (pages.Contains(key.Page))
                keys.Add(key);
        }
        return keys;
    }

    /// <summary>Snapshot of the tile LRU, most recent first (tests only).</summary>
    internal IReadOnlyList<(ContinuousTileKey Key, WriteableBitmap Bitmap)> ContinuousCacheEntriesForTests() =>
        _tiles.EntriesForTests();

    /// <summary>
    /// The pages of the current bands with at least one required tile not in
    /// the cache: a band render of each is still to come (#2071).
    /// </summary>
    internal HashSet<int> ContinuousBandPagesAwaitingTiles()
    {
        var pages = new HashSet<int>();
        foreach (var key in _schedule.RequiredKeys)
        {
            if (!pages.Contains(key.Page) && _tiles.Peek(key) == null)
                pages.Add(key.Page);
        }
        return pages;
    }

    /// <summary>The band keys the last continuous render pass required (tests only).</summary>
    internal IReadOnlySet<ContinuousTileKey> ContinuousRequiredKeysForTests => _schedule.RequiredKeys;

    /// <summary>
    /// #1479 measurement: how many continuous-view tile bytes are also baked into
    /// a live page composite.
    /// </summary>
    internal ContinuousBitmapOverlap MeasureContinuousBitmapOverlap()
    {
        long tileBytes = 0, bakedBytes = 0;
        int baked = 0;
        int q = ContinuousTileQuantumDip;
        foreach (var (key, bitmap) in _tiles.Entries)
        {
            long bytes = ContinuousTileByteSize(bitmap.PixelSize.Width, bitmap.PixelSize.Height);
            tileBytes += bytes;
            if (Slots == null || key.Page < 1 || key.Page > Slots.Count) continue;
            var slot = Slots[key.Page - 1];
            var composite = slot.CompositeKey;
            if (slot.Bitmap == null || composite.Dpi != key.Dpi ||
                composite.PageWidthDip != key.PageWidthDip || composite.PageHeightDip != key.PageHeightDip)
                continue;
            int lastCol = (int)Math.Floor((slot.TileDisplayX + slot.TileDisplayWidth - 0.5) / q);
            int lastRow = (int)Math.Floor((slot.TileDisplayY + slot.TileDisplayHeight - 0.5) / q);
            if (key.Col < composite.Col || key.Col > lastCol || key.Row < composite.Row || key.Row > lastRow)
                continue;
            bakedBytes += bytes;
            baked++;
        }
        return new ContinuousBitmapOverlap(
            _tiles.Count, tileBytes, baked, bakedBytes, Pipeline.ContinuousCompositeResidentBytes());
    }

    // #1491 gauge sources. ViewerMetrics reads these from the listener's thread,
    // so the byte totals (which walk UI-thread collections) are mirrors refreshed
    // on the UI thread; the counts are single int reads.
    private long _metricsContinuousTileBytes;
    private long _metricsContinuousCompositeBytes;
    internal long MetricsContinuousTileBytes => Volatile.Read(ref _metricsContinuousTileBytes);
    internal long MetricsContinuousCompositeBytes => Volatile.Read(ref _metricsContinuousCompositeBytes);
    internal int MetricsContinuousTileCount => _tiles.Count;
    internal int MetricsContinuousInFlightCount => _schedule.InFlightCount;
    internal int MetricsContinuousCacheHits => Pipeline.ContinuousRenderCacheHitCount;

    /// <summary>
    /// Refresh the continuous byte mirrors after the tile cache or the slot
    /// composites change. UI thread only; a no-op unless a byte gauge is enabled.
    /// </summary>
    internal void RefreshContinuousByteMirrors()
    {
        if (!ViewerMetrics.ByteGaugesEnabled) return;
        Volatile.Write(ref _metricsContinuousTileBytes, Pipeline.ContinuousCacheResidentBytes());
        Volatile.Write(ref _metricsContinuousCompositeBytes, Pipeline.ContinuousCompositeResidentBytes());
    }


    // ── pipeline, cache, look-ahead, compose and preview: jobs live on owners ──

    internal int ContinuousRenderDpi => Pipeline.ContinuousRenderDpi;
    internal double ContinuousExactDpi => Pipeline.ContinuousExactDpi;
    internal double ContinuousPxPerDip => Pipeline.ContinuousPxPerDip;
    internal long? ContinuousCacheByteBudgetOverride { get => Pipeline.ContinuousCacheByteBudgetOverride; set => Pipeline.ContinuousCacheByteBudgetOverride = value; }
    internal long? ContinuousCompositeByteBoundOverride { get => Pipeline.ContinuousCompositeByteBoundOverride; set => Pipeline.ContinuousCompositeByteBoundOverride = value; }
    internal int ContinuousCompositeOverBoundCount => Pipeline.ContinuousCompositeOverBoundCount;
    internal int ContinuousRenderCacheHitCount => Pipeline.ContinuousRenderCacheHitCount;
    internal int ContinuousRenderStartCount => Pipeline.ContinuousRenderStartCount;
    internal int ContinuousRenderCancellationCount => Pipeline.ContinuousRenderCancellationCount;
    internal int ContinuousRenderCoalescedRequestCount => Pipeline.ContinuousRenderCoalescedRequestCount;
    internal int ContinuousRenderCompletedCount => Pipeline.ContinuousRenderCompletedCount;
    internal long ContinuousRenderWallMs => Pipeline.ContinuousRenderWallMs;
    internal int ContinuousRequiredCellCount => Pipeline.ContinuousRequiredCellCount;
    internal int ContinuousInFlightCount => Pipeline.ContinuousInFlightCount;
    internal int ContinuousEffectiveRenderDpi => Pipeline.ContinuousEffectiveRenderDpi;
    internal string ContinuousDiagnostics() => Pipeline.ContinuousDiagnostics();
    internal double ContinuousIntraPageFraction(bool allowNegative = false) => Position.IntraPageFraction(allowNegative);
    internal void RebuildContinuous() => Pipeline.RebuildContinuous();
    internal void ClearContinuous() => Pipeline.ClearContinuous();
    internal void CancelContinuousCellRenders() => Pipeline.CancelContinuousCellRenders();
    internal void InvalidateContinuousCache(bool? keepComposites = null) => Pipeline.InvalidateContinuousCache(keepComposites);
    internal void RecordContinuousImageSamples(Excise.Core.Document.PdfDocument renderedDocument, int pageNumber, IReadOnlyCollection<Excise.Core.Primitives.PdfStream> streams) =>
        Pipeline.RecordContinuousImageSamples(renderedDocument, pageNumber, streams);
    internal void ReleaseImageSamplesOfUnrealizedPages(IReadOnlySet<int>? realizedPages = null) =>
        Pipeline.ReleaseImageSamplesOfUnrealizedPages(realizedPages);
    internal (int Streams, long Bytes) ReleaseContinuousImageSamples(IReadOnlySet<int> keepPages, string reason) =>
        Pipeline.ReleaseContinuousImageSamples(keepPages, reason);
    internal DecodedImageSampleRetention ContinuousImageSamplesForTests => Pipeline.ContinuousImageSamplesForTests;
    internal Action<int>? ContinuousBandRenderStartingForTests { get => Pipeline.ContinuousBandRenderStartingForTests; set => Pipeline.ContinuousBandRenderStartingForTests = value; }
    internal void ApplyContinuousZoom() => Pipeline.ApplyContinuousZoom();
    internal void ScrollWithFinger(Vector moved) => Position.ScrollWithFinger(moved);
    internal bool DeferTileRenders { get => Pipeline.DeferTileRenders; set => Pipeline.DeferTileRenders = value; }
    internal void RefreshContinuousLayout() => Pipeline.RefreshContinuousLayout();
    internal void KeepPagesOnScreenUntilRendered(Excise.Core.Document.PdfDocument reloaded) => Pipeline.KeepPagesOnScreenUntilRendered(reloaded);
    internal bool TakeKeepPagesOnScreenRequest() => Pipeline.TakeKeepPagesOnScreenRequest();
    internal void PreserveContinuousReadingPositionOnNextRebuild() => Position.KeepReadingOnNextRebuild();
    internal static void ApplySpreadLayout(IReadOnlyList<PdfSpreadRow> rows, double zoom, double scale = 1) =>
        ContinuousSlotLayout.ApplySpreadLayout(rows, zoom, scale);
    internal void OnPageSpreadChanged() => Pipeline.OnPageSpreadChanged();
    internal IEnumerable<PdfPageSlot> RealizedSlots() => Pipeline.RealizedSlots();
    internal bool IsSlotRealized(PdfPageSlot slot) => Pipeline.IsSlotRealized(slot);
    internal double SlotLeftInItems(PdfPageSlot slot) => Pipeline.SlotLeftInItems(slot);

    internal void OnViewModeChanged() => Pipeline.OnViewModeChanged();

    /// <summary>Go to a page: to its top, or where one page shows at a time to the place the last one was at.</summary>
    internal void ScrollToPageContinuous(int pageNumber)
    {
        if (ShownAlone != null)
            Turn.To(pageNumber, null);
        else
            Position.GoTo(pageNumber);
    }

    internal void ScrollToPageContinuous(int pageNumber, double intraPageFraction)
    {
        if (ShownAlone != null)
            Turn.To(pageNumber, intraPageFraction);
        else
            Position.GoTo(pageNumber, intraPageFraction);
    }

    /// <summary>Go to a place in a page's own units (#2781). A missing part is the page's top left corner as shown.</summary>
    internal void GoToPlace(int pageNumber, double? left, double? top)
    {
        if (Document is not { } doc || pageNumber < 1 || pageNumber > doc.PageCount)
            return;
        var page = _state.ShownPage(doc, pageNumber);
        var corner = PdfCoordinateMapper.ToContentPoints(page, PdfPageRect.VisualPoints(pageNumber, 0, 0, 0, 0));
        var place = new PdfPageRect(pageNumber, left ?? corner.X, top ?? corner.Y, 0, 0, PdfCoordinateSpace.ContentPoints);
        var fraction = PdfCoordinateMapper.ToVisualPoints(page, _state.FromDocumentPage(place)).Y / page.VisualHeight;
        // The foot of the page at the top of the view shows another page: some files say 0 where they mean nothing.
        ScrollToPageContinuous(pageNumber, fraction is > 0 and < 0.99 ? fraction : 0);
    }

    internal void RenderVisibleContinuousTiles() => Pipeline.RenderVisibleContinuousTiles();
    internal int MostVisiblePage => Position.MostVisiblePage;
    internal void RecomposeSlot(PdfPageSlot slot) => Pipeline.RecomposeSlot(slot);
    internal bool RecomposeFromCacheOnLayoutPending => Pipeline.RecomposeFromCacheOnLayoutPending;
    internal static bool SlotShowsAnotherZoom(PdfPageSlot slot, int dpi) => ContinuousViewPipeline.SlotShowsAnotherZoom(slot, dpi);
    internal HashSet<ContinuousTileKey> VisibleCellKeys(PdfPageSlot slot, Vector offset, Size viewport, int dpi) =>
        Pipeline.VisibleCellKeys(slot, offset, viewport, dpi);
    internal bool AddToContinuousCache(ContinuousTileKey key, WriteableBitmap bmp, bool lookAhead = false) =>
        Pipeline.AddToContinuousCache(key, bmp, lookAhead);
    internal long ContinuousCacheResidentBytes() => Pipeline.ContinuousCacheResidentBytes();
    internal long ContinuousCompositeResidentBytes() => Pipeline.ContinuousCompositeResidentBytes();

    internal int PreComposedTakenCount => BandCompose.PreComposedTakenCount;
    internal int PreComposedBuiltCount => BandCompose.PreComposedBuiltCount;
    internal long PreComposedBytes => BandCompose.PreComposedBytes;
    internal void PreComposeNextPage(Vector offset, Size viewport, int dpi) => BandCompose.PreComposeNextPage(offset, viewport, dpi);
    internal void DropPreComposedBand() => BandCompose.DropPreComposedBand();
    internal ContinuousBandCompose.BandParts? GatherBand(PdfPageSlot slot, IReadOnlyList<GridCell> cells, int dpi, double pxPerDip, Func<ContinuousTileKey, bool>? mayBeMissing) =>
        BandCompose.GatherBand(slot, cells, dpi, pxPerDip, mayBeMissing);
    internal static WriteableBitmap? ComposeBand(ContinuousBandCompose.BandParts band) => ContinuousBandCompose.ComposeBand(band);
    internal WriteableBitmap? TakePreComposedBand(ContinuousBandCompose.BandParts band) => BandCompose.TakePreComposedBand(band);
}
