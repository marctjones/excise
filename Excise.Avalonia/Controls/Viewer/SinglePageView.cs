using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Excise.Core.Document;
using Excise.Core.Editing;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;
using Excise.Rendering;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The single-page view (#1842): the page render and its bitmap cache, the placeholder, render-ahead, the overlay
/// layers the host draws on, letter selection, the typewriter layer, and the loading/error
/// chrome.
/// </summary>
/// <remarks>
/// <para>The code moved from the viewer's partials as it was; the members below are the
/// seam. The view reads the viewer's state through <see cref="IViewerState"/> and declares no
/// styled property of its own. The render state it produces (loading, error) it writes into
/// the viewer's own styled properties, at the points it always did, so the viewer's API and
/// the hosts that watch those properties see no change. Finished selections and typewriter
/// edits are reported through plain events the viewer re-raises. It registers no
/// attach/detach or root input handlers: the viewer calls <see cref="Detach"/>.</para>
/// <para>The pure render-plan math, the DPI constants and the key types stay declared on
/// <see cref="PdfViewerControl"/> (tests address them as <c>PdfViewerControl.X</c>) and are
/// imported here with <c>using static</c>.</para>
/// <para>A <see cref="TemplatedControl"/> (#1842 Phase B): its template is the ControlTheme in
/// <c>SinglePageView.axaml</c>, which the viewer merges into its own resources, and its named
/// elements are the template parts below. The viewer applies the template when it constructs
/// the view (<see cref="PdfViewerControl"/>'s constructor), so the parts exist from then on,
/// as they did when the view was a <c>UserControl</c>.</para>
/// </remarks>
[TemplatePart(nameof(PdfScrollViewer), typeof(ScrollViewer), IsRequired = true)]
[TemplatePart(nameof(ZoomHost), typeof(LayoutTransformControl), IsRequired = true)]
[TemplatePart(nameof(ContentGrid), typeof(Grid), IsRequired = true)]
[TemplatePart(nameof(PdfImage), typeof(Image), IsRequired = true)]
[TemplatePart(nameof(OverlayCanvas), typeof(Canvas), IsRequired = true)]
[TemplatePart(nameof(SearchHighlightsLayer), typeof(SearchHighlightLayer), IsRequired = true)]
[TemplatePart(nameof(AppliedRedactionsLayer), typeof(Canvas), IsRequired = true)]
[TemplatePart(nameof(PendingRedactionsLayer), typeof(Canvas), IsRequired = true)]
[TemplatePart(nameof(TextSelectionLayer), typeof(Canvas), IsRequired = true)]
[TemplatePart(nameof(HiddenTextRevealLayer), typeof(Canvas), IsRequired = true)]
[TemplatePart(nameof(FormFieldsLayer), typeof(Canvas), IsRequired = true)]
[TemplatePart(nameof(InteractionLayer), typeof(Canvas), IsRequired = true)]
[TemplatePart(nameof(TypewriterLayer), typeof(Canvas), IsRequired = true)]
[TemplatePart(nameof(LoadingProgressBar), typeof(ProgressBar), IsRequired = true)]
[TemplatePart(nameof(LoadingOverlay), typeof(Grid), IsRequired = true)]
[TemplatePart(nameof(ErrorOverlay), typeof(Grid), IsRequired = true)]
[TemplatePart(nameof(ErrorMessageText), typeof(TextBlock), IsRequired = true)]
internal sealed partial class SinglePageView : TemplatedControl, IPageHitSurface, IReadingPositionSource, ITypewriterEditSink, IDisposable
{
    public SinglePageView()
    {
        Renderer = new SinglePageRenderer(this);
        LookAhead = new SinglePageLookAheadPass(this);
        _formFields = new SinglePageFormOverlay(this);
        _hiddenText = new SinglePageHiddenTextOverlays(this);
        _searchHighlights = new SinglePageSearchHighlights(this);
        _redactionMarks = new SinglePageRedactionMarks(this);
        _selection = new SinglePageTextSelection(this);
        _typewriter = new SinglePageTypewriterLayer(this);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed",
        Justification = "Back-reference to the owning viewer, which disposes this view.")]
    internal PdfViewerControl _viewer = null!;
    internal IViewerState _state = null!;
    internal IPagePreviewSource _preview = null!;
    internal readonly SkiaRenderer _renderer = new();
    internal readonly SinglePageRenderer Renderer;
    internal readonly SinglePageLookAheadPass LookAhead;
    internal readonly SinglePageFormOverlay _formFields;
    internal readonly SinglePageHiddenTextOverlays _hiddenText;
    internal readonly SinglePageSearchHighlights _searchHighlights;
    internal readonly SinglePageRedactionMarks _redactionMarks;
    private readonly SinglePageTextSelection _selection;
    private readonly SinglePageTypewriterLayer _typewriter;
    internal ScaleTransform? _zoomScaleTransform;
    internal bool _renderAheadEnabled = true;
    internal long _singlePagePublishCount;
    internal long _singlePageRendersSettled;

    // ── template parts (SinglePageView.axaml) ─────────────────────────────────
    internal ScrollViewer PdfScrollViewer { get; private set; } = null!;
    internal LayoutTransformControl ZoomHost { get; private set; } = null!;
    internal Grid ContentGrid { get; private set; } = null!;
    internal Image PdfImage { get; private set; } = null!;
    internal PageInversionLayer InversionLayer { get; private set; } = null!;
    internal Canvas OverlayCanvas { get; private set; } = null!;
    internal SearchHighlightLayer SearchHighlightsLayer { get; private set; } = null!;
    internal Canvas AppliedRedactionsLayer { get; private set; } = null!;
    internal Canvas PendingRedactionsLayer { get; private set; } = null!;
    internal Canvas TextSelectionLayer { get; private set; } = null!;
    internal Canvas HiddenTextRevealLayer { get; private set; } = null!;
    internal Canvas FormFieldsLayer { get; private set; } = null!;
    internal Canvas InteractionLayer { get; private set; } = null!;
    internal Canvas TypewriterLayer { get; private set; } = null!;
    internal ProgressBar LoadingProgressBar { get; private set; } = null!;
    internal Grid LoadingOverlay { get; private set; } = null!;
    internal Grid ErrorOverlay { get; private set; } = null!;
    internal TextBlock ErrorMessageText { get; private set; } = null!;
    private bool _templateApplied;

    /// <summary>
    /// Take the template parts. Once only: the viewer wires them (scroll subscriptions,
    /// the zoom transform, the overlay layers) when it constructs the view, so a second
    /// template would leave that wiring on parts no longer shown. The view is internal and
    /// its one theme is the viewer's, so nothing re-templates it; fail loudly if something does.
    /// </summary>
    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (_templateApplied)
            throw new InvalidOperationException(
                "SinglePageView was re-templated; its parts are wired once, when the viewer constructs it (#1842).");
        _templateApplied = true;

        PdfScrollViewer = e.NameScope.Get<ScrollViewer>(nameof(PdfScrollViewer));
        ZoomHost = e.NameScope.Get<LayoutTransformControl>(nameof(ZoomHost));
        ContentGrid = e.NameScope.Get<Grid>(nameof(ContentGrid));
        PdfImage = e.NameScope.Get<Image>(nameof(PdfImage));
        InversionLayer = e.NameScope.Get<PageInversionLayer>(nameof(InversionLayer));
        OverlayCanvas = e.NameScope.Get<Canvas>(nameof(OverlayCanvas));
        SearchHighlightsLayer = e.NameScope.Get<SearchHighlightLayer>(nameof(SearchHighlightsLayer));
        AppliedRedactionsLayer = e.NameScope.Get<Canvas>(nameof(AppliedRedactionsLayer));
        PendingRedactionsLayer = e.NameScope.Get<Canvas>(nameof(PendingRedactionsLayer));
        TextSelectionLayer = e.NameScope.Get<Canvas>(nameof(TextSelectionLayer));
        HiddenTextRevealLayer = e.NameScope.Get<Canvas>(nameof(HiddenTextRevealLayer));
        FormFieldsLayer = e.NameScope.Get<Canvas>(nameof(FormFieldsLayer));
        InteractionLayer = e.NameScope.Get<Canvas>(nameof(InteractionLayer));
        TypewriterLayer = e.NameScope.Get<Canvas>(nameof(TypewriterLayer));
        LoadingProgressBar = e.NameScope.Get<ProgressBar>(nameof(LoadingProgressBar));
        LoadingOverlay = e.NameScope.Get<Grid>(nameof(LoadingOverlay));
        ErrorOverlay = e.NameScope.Get<Grid>(nameof(ErrorOverlay));
        ErrorMessageText = e.NameScope.Get<TextBlock>(nameof(ErrorMessageText));
    }

    /// <summary>Wire the view to its viewer. Called once, from the viewer's template wiring.</summary>
    internal void Attach(PdfViewerControl viewer, IPagePreviewSource preview)
    {
        _viewer = viewer;
        _state = viewer;
        _preview = preview;

        // Single scale transform on the LayoutTransformControl wrapper. Both
        // the Image and the OverlayCanvas live inside it, so they scale and
        // align together — no need for two parallel RenderTransforms.
        if (ZoomHost != null)
        {
            _zoomScaleTransform = ZoomHost.LayoutTransform as ScaleTransform;
            // The XAML default is ScaleX/Y=1; apply the display-scale
            // correction (see SinglePageDisplayScale) from the start so the
            // first single-page view is already at pt × 96/72 × zoom.
            Renderer.ApplyZoomTransform();
        }
    }

    /// <summary>A single-page text selection finished (#373).</summary>
    internal event EventHandler<TextSelectedEventArgs>? TextSelected;

    internal event EventHandler<TypewriterTextCreatedEventArgs>? TypewriterTextCreated;
    internal event EventHandler<TypewriterTextEditedEventArgs>? TypewriterTextEdited;
    internal event EventHandler<TypewriterTextBoundsChangedEventArgs>? TypewriterTextBoundsChanged;
    internal event EventHandler<TypewriterTextDeletedEventArgs>? TypewriterTextDeleted;

    // ── the viewer's state, read at the point of use ──────────────────────────
    internal PdfViewerControl Viewer => _viewer;
    internal IViewerState State => _state;
    internal int CurrentSinglePageRenderDpi => Renderer.CurrentDpi;
    internal PdfDocument? Document => _state.Document;
    internal int CurrentPage => _state.CurrentPage;
    internal double ZoomLevel => _state.ZoomLevel;
    internal PdfViewMode ViewMode => _state.ViewMode;
    internal InteractionMode InteractionMode => _state.InteractionMode;
    internal double EffectiveRenderScaling => _state.RenderScaling;
    internal ReadingOrderStrategy ReadingOrderStrategy => _state.ReadingOrderStrategy;
    internal WhitespaceMode WhitespaceMode => _state.WhitespaceMode;
    internal bool ShowAnnotations => _state.ShowAnnotations;
    internal bool ShowCommentAnnotations => _state.ShowCommentAnnotations;
    internal bool ShowFieldAndLinkAnnotations => _state.ShowFieldAndLinkAnnotations;
    internal bool RevealHiddenAnnotations => _state.RevealHiddenAnnotations;
    internal bool HighlightFormFields => _state.HighlightFormFields;
    internal bool ShowExtendedOptionalContent => _state.ShowExtendedOptionalContent;
    internal IReadOnlyList<PdfField>? FormFields => _state.FormFields;
    internal IEnumerable<HiddenTextHighlight>? HiddenTextHighlights => _state.HiddenTextHighlights;
    internal IEnumerable<PdfTypewriterTextOperation>? TypewriterTextOperations => _state.TypewriterTextOperations;

    // The render state is the viewer's to publish; this view is its only writer.
    internal bool IsLoading
    {
        get => _state.IsLoading;
        set => _viewer.SetIsLoadingFromSinglePageView(value);
    }

    internal bool HasError
    {
        get => _state.HasError;
        set => _viewer.SetHasErrorFromSinglePageView(value);
    }

    internal string? ErrorMessage
    {
        get => _state.ErrorMessage;
        set => _viewer.SetErrorMessageFromSinglePageView(value);
    }

    /// <summary>
    /// End of life (#2165): unlike <see cref="Detach"/> this is final. Releases the render
    /// lifetime and its whole bitmap cache.
    /// </summary>
    public void Dispose() => Renderer.Dispose();

    /// <summary>
    /// The viewer left the visual tree. A detached single-page viewer must not publish an
    /// in-flight result into controls that are no longer attached. Release every cached
    /// bitmap except the one the Image is bound to (#1928): the viewer has no end-of-life
    /// hook, so a window closed with a document open would otherwise leave the whole LRU's
    /// native pixel memory to the finalizer. The bound bitmap stays: the control may be
    /// reattached and its Image still owns that binding. The lifetime itself is not
    /// disposed here, because a reattached viewer renders through it again.
    /// </summary>
    internal void Detach()
    {
        Renderer.Lifetime.CancelRender();
        LookAhead.CancelSinglePageLookAhead();
        IsLoading = false;
        TrimCache();
    }

    /// <summary>
    /// Turn render-ahead in this view on or off (#1564); the viewer owns the switch.
    /// Turning it off cancels this view's look-ahead in flight.
    /// </summary>
    internal void SetRenderAheadEnabled(bool enabled)
    {
        _renderAheadEnabled = enabled;
        if (!enabled)
            LookAhead.CancelSinglePageLookAhead();
    }

    /// <summary>Whether this view renders ahead; the viewer's switch reads it back from here.</summary>
    internal bool RenderAheadEnabled => _renderAheadEnabled;

    /// <summary>Zoom changed: the single scale transform gives instant visual zoom.</summary>
    internal void OnZoomLevelChanged()
    {
        if (_zoomScaleTransform != null)
        {
            Trace($"Zoom -> {ZoomLevel:F3} mode={ViewMode} page={CurrentPage} displayScale={Renderer.DisplayScale:F3}");
            Renderer.ApplyZoomTransform();
        }
    }

    // ── IReadingPositionSource (#693) ────────────────────────────────────────

    public double CaptureIntraPageFraction() => SingleIntraPageFraction();

    /// <summary>
    /// Back to single-page: make sure the current page is rendered. The carried fraction is
    /// applied from the render-completion paths, NOT posted here: a post now would burn all
    /// its retries through the dispatcher before the async render gives the ScrollViewer a
    /// real extent, then give up.
    /// </summary>
    public void ShowAt(double intraPageFraction)
    {
        _pendingSingleFraction = intraPageFraction;
        _ = Renderer.RenderCurrentPageAsync();
    }

    // ── IPageHitSurface (#1842 step 5) ──────────────────────────────────────

    /// <summary>True when the event came from the typewriter layer (a box being edited).</summary>
    public bool IsOwnOverlayEvent(PointerEventArgs e)
    {
        var layer = TypewriterLayer;
        if (layer == null || e.Source is not Control source)
            return false;

        for (Control? current = source; current != null; current = current.Parent as Control)
        {
            if (ReferenceEquals(current, layer))
                return true;
        }

        return false;
    }

    /// <summary>The overlay canvas, at the logical render DPI.</summary>
    public bool TryMapPointToPage(PointerEventArgs e, out int pageNumber, out PdfPageRect point) =>
        TryMapDipPointToPage(GetPressPoint(e), out pageNumber, out point);

    public bool TryMapPointToPage(Point viewerPoint, out int pageNumber, out PdfPageRect point)
    {
        // The overlay canvas is inside the zoom transform, as for GetPressPoint.
        if (OverlayCanvas is { } layer && _viewer.TranslatePoint(viewerPoint, layer) is { } dipPoint)
            return TryMapDipPointToPage(dipPoint, out pageNumber, out point);
        pageNumber = 0;
        point = default;
        return false;
    }

    private bool TryMapDipPointToPage(Point dipPoint, out int pageNumber, out PdfPageRect point)
    {
        point = default;
        pageNumber = CurrentPage;
        if (Document is not { } doc || pageNumber < 1 || pageNumber > doc.PageCount) return false;

        point = PdfPageRect.ViewerDips(pageNumber, dipPoint.X, dipPoint.Y, 0, 0,
            Renderer.CurrentDpi);
        return true;
    }

    public int ToolPageAt(PointerEventArgs e) => CurrentPage;
    public Point ToolPointOn(PointerEventArgs e, int pageNumber) => GetPressPoint(e);
    public Canvas? LayerOn(int pageNumber, PageLayer layer) => pageNumber != CurrentPage ? null : layer switch
    {
        PageLayer.AppliedRedactions => AppliedRedactionsLayer,
        PageLayer.HiddenText => HiddenTextRevealLayer,
        PageLayer.Typewriter => TypewriterLayer,
        _ => InteractionLayer,
    };

    // ── letter selection, for the viewer's pointer handlers and Select All ───

    /// <summary>
    /// Press in text-selection mode: hit-test letters instead of drawing a 2-D rectangle.
    /// Anchor is the letter under (or nearest to) the press point; focus tracks pointer-moved.
    /// </summary>
    internal void RaiseTextSelected(TextSelectedEventArgs e) => TextSelected?.Invoke(this, e);
    internal void RaiseTypewriterTextCreated(TypewriterTextCreatedEventArgs e) => TypewriterTextCreated?.Invoke(this, e);
    internal void RaiseTypewriterTextEdited(TypewriterTextEditedEventArgs e) => TypewriterTextEdited?.Invoke(this, e);
    internal void RaiseTypewriterTextBoundsChanged(TypewriterTextBoundsChangedEventArgs e) => TypewriterTextBoundsChanged?.Invoke(this, e);
    internal void RaiseTypewriterTextDeleted(TypewriterTextDeletedEventArgs e) => TypewriterTextDeleted?.Invoke(this, e);

    internal void BeginLetterSelection(Point point) => _selection.BeginLetterSelection(point);

    /// <summary>
    /// Drag in text-selection mode: letter-by-letter highlight from the anchor. False when
    /// there is nothing to extend, or the focus did not move to a different letter.
    /// </summary>
    internal bool ExtendLetterSelection(Point currentPoint) => _selection.ExtendLetterSelection(currentPoint);

    /// <summary>Whether a release would finish a selection: an anchor, a focus and the letters they index.</summary>
    internal bool HasLetterSelection => _selection.HasLetterSelection;

    /// <summary>Report the finished selection (<see cref="TextSelected"/>).</summary>
    internal void FinishLetterSelection() => _selection.RaiseSinglePageTextSelected();

    /// <summary>Select every letter on the displayed page (#1814). False when it has none.</summary>
    internal bool SelectAll() => _selection.SelectAll();

    /// <summary>
    /// The displayed page's letters in reading order, loading them if needed; null or empty
    /// when there are none. The accessibility tree reads the same cache (#631).
    /// </summary>
    internal List<Letter>? LoadedReadingOrderedLetters() => _selection.LoadedReadingOrderedLetters();

    /// <summary>Drop the cached letters (a different page, document or content).</summary>
    internal void ForgetPageLetters() => _selection.ForgetPageLetters();

    /// <summary>Drop only the reading order (a different reading-order strategy, #774).</summary>
    internal void ForgetReadingOrder() => _selection.ForgetReadingOrder();

    /// <summary>Drop the selection endpoints; they index letters that are gone.</summary>
    internal void ForgetLetterSelection() => _selection.ForgetLetterSelection();

    internal Point GetPressPoint(PointerEventArgs e) => _selection.GetPressPoint(e);
    internal Rect GlyphRectToViewerDipsForTest(PdfRectangle glyphRect) => _selection.GlyphRectToViewerDipsForTest(glyphRect);
    internal bool IsOverSelection(PointerEventArgs e) => _selection.IsOverSelection(e);
    internal void ClearSelectionHighlight() => _selection.ClearSelectionHighlight();

    internal void ClearTypewriterFocus() => _typewriter.ClearTypewriterFocus();
    internal void DiscardEmptyPendingTypewriterText(Guid? except = null) => _typewriter.DiscardEmptyPendingTypewriterText(except);
    internal void RedrawTypewriterLayer() => _typewriter.RedrawTypewriterLayer();
    internal void CreateTypewriterTextFromPointer(Point start, Point end) => _typewriter.CreateTypewriterTextFromPointer(start, end);
    internal Rect NormalizeTypewriterDipRect(Rect rect) => _typewriter.NormalizeTypewriterDipRect(rect);
    internal PdfRectangle ViewerDipsToPdfRect(Rect dipRect, int pageNumber) => _typewriter.ViewerDipsToPdfRect(dipRect, pageNumber);
    internal Rect PdfRectToViewerDips(PdfRectangle pdfRect, int pageNumber) => _typewriter.PdfRectToViewerDips(pdfRect, pageNumber);
    internal Rect PdfRectToExactViewerDips(PdfRectangle pdfRect, int pageNumber) => _typewriter.PdfRectToExactViewerDips(pdfRect, pageNumber);

    void ITypewriterEditSink.TextEdited(PdfTypewriterTextOperation operation, string text) => _typewriter.TextEdited(operation, text);
    void ITypewriterEditSink.DeleteRequested(PdfTypewriterTextOperation operation) => _typewriter.DeleteRequested(operation);
    void ITypewriterEditSink.BoundsChanged(PdfTypewriterTextOperation operation, Rect dipRect) => _typewriter.BoundsChanged(operation, dipRect);
    Rect ITypewriterEditSink.NormalizeDipRect(Rect dipRect) => _typewriter.NormalizeDipRect(dipRect);
    void ITypewriterEditSink.FocusEntered(PdfTypewriterTextOperation operation) => _typewriter.FocusEntered(operation);
    void ITypewriterEditSink.FocusLeft(PdfTypewriterTextOperation operation) => _typewriter.FocusLeft(operation);
    void ITypewriterEditSink.ReleaseEditorFocus() => _viewer.Focus();

    // ── cache governance and diagnostics (single-page half) ─────────────────

    /// <summary>Cancel the render in flight, if any; the viewer's document change calls this.</summary>
    internal void CancelRender() => Renderer.Lifetime.CancelRender();

    /// <summary>
    /// Hand a finished render to the cache. Eviction never drops the bitmap still bound to the
    /// Image: at a small capacity it is the LRU tail this insert would otherwise dispose before
    /// the Image moves off it.
    /// </summary>
    internal void AddToCache(int pageNumber, int dpi, WriteableBitmap bitmap, Size dipSize, int rotation = 0)
    {
        var shown = PdfImage?.Source as WriteableBitmap;
        Renderer.Lifetime.Add(pageNumber, dpi, bitmap, dipSize,
            keep: b => ReferenceEquals(b, shown), rotation: rotation);
    }

    /// <summary>
    /// Drop the cached bitmaps and the render-ahead plan. The bitmap on screen is spared until
    /// the new render replaces it (#2289): a layout pass in between measures it.
    /// </summary>
    internal void InvalidateCache(IReadOnlySet<int>? pages = null)
    {
        LookAhead.InvalidateSinglePageLookAhead();
        var shown = PdfImage?.Source as WriteableBitmap;
        Renderer.Lifetime.InvalidateCache(bitmap => ReferenceEquals(bitmap, shown), pages);
    }

    /// <summary>How many pages the cache keeps; lowering it never drops the page on screen (#1887).</summary>
    internal int CacheCapacity
    {
        get => Renderer.Lifetime.GetCacheDiagnostics().Capacity;
        set
        {
            var shown = PdfImage?.Source as WriteableBitmap;
            Renderer.Lifetime.SetCapacity(value, bitmap => ReferenceEquals(bitmap, shown));
        }
    }

    /// <summary>
    /// The cache's byte budget (#1614); lowering it disposes least-recently-used bitmaps at
    /// once, never the one on screen.
    /// </summary>
    internal long CacheByteBudget
    {
        get => Renderer.Lifetime.GetCacheDiagnostics().ByteBudget;
        set
        {
            var shown = PdfImage?.Source as WriteableBitmap;
            Renderer.Lifetime.SetByteBudget(value, bitmap => ReferenceEquals(bitmap, shown));
        }
    }

    /// <summary>
    /// Release every cached bitmap except the one on screen (#1478). Reference identity with
    /// the Image's source IS the never-drop rule. When the page has settled, that bitmap is
    /// the current page at the current device DPI; while a render is in flight it is whatever
    /// the user still sees. In continuous view the hidden Image has no source (#1473), so
    /// every entry goes.
    /// </summary>
    internal (int Count, long Bytes) TrimCache()
    {
        var shown = PdfImage?.Source as WriteableBitmap;
        return Renderer.Lifetime.Trim(
            bitmap => ReferenceEquals(bitmap, shown),
            static bitmap => ContinuousTileByteSize(bitmap.PixelSize.Width, bitmap.PixelSize.Height));
    }

    internal SinglePageRenderLifetime<WriteableBitmap>.CacheDiagnostics CacheDiagnostics() =>
        Renderer.Lifetime.GetCacheDiagnostics();

    /// <summary>
    /// Times a finished single-page render (fresh or cached) was bound to the page Image. A
    /// placeholder does not count. Report-only, for the edit-mode switch measurements.
    /// </summary>
    internal long SinglePagePublishCount => _singlePagePublishCount;

    /// <summary>
    /// Single-page renders that started and have finished, published or dropped (#2266). A
    /// test waits on it to know a superseded render has completed before asserting what it
    /// did not do.
    /// </summary>
    internal long SinglePageRendersSettled => _singlePageRendersSettled;

    /// <summary>Bytes held by the single-page LRU (BGRA, 4 bytes per pixel).</summary>
    internal long SinglePageCacheResidentBytes() => Renderer.Lifetime.ResidentBytes();

    internal Task RenderCurrentPageAsync() => Renderer.RenderCurrentPageAsync();
    internal void ClearDisplay() => Renderer.ClearDisplay();
    internal void OnLoadingStateChanged() => Renderer.OnLoadingStateChanged();
    internal void OnErrorStateChanged() => Renderer.OnErrorStateChanged();
    internal void OnErrorMessageChanged() => Renderer.OnErrorMessageChanged();
    internal void RedrawHiddenTextOverlays() => Renderer.RedrawHiddenTextOverlays();
    internal void RedrawFormFieldsLayer() => Renderer.RedrawFormFieldsLayer();
    internal void RedrawFieldPages(IReadOnlySet<int>? pages) => Renderer.RedrawFieldPages(pages);
    internal double ViewerUnitsPerPoint => Renderer.ViewerUnitsPerPoint;
    internal PdfPageRect ToViewerDips(PdfPageRect rect) => Renderer.ToViewerDips(rect);
    internal Rect PageRectToOverlay(PdfPage page, PdfPageRect rect) => Renderer.PageRectToOverlay(page, rect);
    internal PdfPageRect ViewerDipsRect(Rect rect, int pageNumber) => Renderer.ViewerDipsRect(rect, pageNumber);
    internal static PdfPageRect ContentRect(PdfRectangle rect, int pageNumber) => SinglePageRenderer.ContentRect(rect, pageNumber);
    internal void AddSearchHighlight(PdfPageRect area, bool isCurrent = false) => Renderer.AddSearchHighlight(area, isCurrent);
    internal void SetSearchHighlights(IReadOnlyList<PdfPageRect> areas, IReadOnlyList<PdfPageRect> current) => Renderer.SetSearchHighlights(areas, current);
    internal void RevealArea(PdfPageRect area, double coveredTop = 0) => Renderer.RevealArea(area, coveredTop);
    internal void ClearSearchHighlights() => Renderer.ClearSearchHighlights();
    internal void AddPendingRedaction(PdfPageRect area) => Renderer.AddPendingRedaction(area);
    internal void ClearPendingRedactions() => Renderer.ClearPendingRedactions();
    internal void AddAppliedRedaction(PdfPageRect area) => Renderer.AddAppliedRedaction(area);
    internal void ClearAppliedRedactions() => Renderer.ClearAppliedRedactions();

    internal void CancelSinglePageLookAhead() => LookAhead.CancelSinglePageLookAhead();
    internal void InvalidateSinglePageLookAhead() => LookAhead.InvalidateSinglePageLookAhead();
    internal void SuppressSinglePageLookAheadAfterTrim() => LookAhead.SuppressSinglePageLookAheadAfterTrim();
    internal void ScheduleSinglePageLookAhead() => LookAhead.ScheduleSinglePageLookAhead();
    internal Task<bool> JoinOrCancelSinglePageLookAheadAsync(PdfDocument doc, int pageNumber, int deviceDpi, long requestSequence) =>
        LookAhead.JoinOrCancelSinglePageLookAheadAsync(doc, pageNumber, deviceDpi, requestSequence);
    internal SinglePageRenderSpec ComputeSinglePageRenderSpec(PdfPage page) => LookAhead.ComputeSinglePageRenderSpec(page);
    internal Excise.Rendering.RenderOptions SinglePageRenderOptions(int deviceDpi) => LookAhead.SinglePageRenderOptions(deviceDpi);
    internal Excise.Rendering.RenderOptions SinglePageRenderOptionsForTests(int deviceDpi) => LookAhead.SinglePageRenderOptionsForTests(deviceDpi);
    internal int SinglePageLookAheadStartCount => LookAhead.SinglePageLookAheadStartCount;
    internal int SinglePageLookAheadCompletedCount => LookAhead.SinglePageLookAheadCompletedCount;
    internal int SinglePageLookAheadCancellationCount => LookAhead.SinglePageLookAheadCancellationCount;
    internal int SinglePageLookAheadJoinCount => LookAhead.SinglePageLookAheadJoinCount;
    internal Action<int>? SinglePageLookAheadStartingForTests { get => LookAhead.SinglePageLookAheadStartingForTests; set => LookAhead.SinglePageLookAheadStartingForTests = value; }
    internal bool SinglePageLookAheadInFlight => LookAhead.SinglePageLookAheadInFlight;
    internal bool SinglePageCacheContainsForTests(int page) => LookAhead.SinglePageCacheContainsForTests(page);
    internal long SinglePageRequestSequence { get => LookAhead.RequestSequence; set => LookAhead.RequestSequence = value; }
}
