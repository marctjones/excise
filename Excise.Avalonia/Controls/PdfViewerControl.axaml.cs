using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Data;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Excise.Core.Document;
using Excise.Core.Editing;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;
using Excise.Rendering;
using Excise.Avalonia.Imaging;
using SkiaSharp;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Reusable PDF viewer control with zoom, pan, and overlay support.
/// Viewing is one control: continuous and single-page modes share this type's
/// document, zoom and selection (#2814). The continuous pipeline is the
/// render-virtualized scroll of that same view.
/// </summary>
public partial class PdfViewerControl : UserControl, IFormFieldEditSink, IViewerState, IDisposable
{
    #region Dependency Properties

    /// <summary>
    /// The PDF document to display.
    /// </summary>
    /// <summary>
    /// Told about each page render while it runs (#2384), so the host can wait for the
    /// renders of a replaced document before reclaiming its memory. Optional.
    /// </summary>
    public IDocumentWorkTracker? DocumentWorkTracker { get; set; }

    /// <summary>Begin tracked work on <paramref name="document"/>; null when nothing tracks it.</summary>
    internal IDisposable? BeginDocumentWork(PdfDocument document) => DocumentWorkTracker?.BeginWork(document);

    public static readonly StyledProperty<PdfDocument?> DocumentProperty =
        AvaloniaProperty.Register<PdfViewerControl, PdfDocument?>(nameof(Document));

    public PdfDocument? Document
    {
        get => GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    /// <summary>
    /// Current page number (1-based).
    /// </summary>
    public static readonly StyledProperty<int> CurrentPageProperty =
        AvaloniaProperty.Register<PdfViewerControl, int>(nameof(CurrentPage), defaultValue: 1);

    public int CurrentPage
    {
        get => GetValue(CurrentPageProperty);
        set => SetValue(CurrentPageProperty, value);
    }

    /// <summary>
    /// Zoom level (1.0 = 100%).
    /// </summary>
    public static readonly StyledProperty<double> ZoomLevelProperty =
        AvaloniaProperty.Register<PdfViewerControl, double>(nameof(ZoomLevel), defaultValue: 1.0);

    public double ZoomLevel
    {
        get => GetValue(ZoomLevelProperty);
        set => SetValue(ZoomLevelProperty, value);
    }

    /// <summary>
    /// Interaction mode: what a pointer drag on the page does.
    /// </summary>
    public static readonly StyledProperty<InteractionMode> InteractionModeProperty =
        AvaloniaProperty.Register<PdfViewerControl, InteractionMode>(nameof(InteractionMode));

    public InteractionMode InteractionMode
    {
        get => GetValue(InteractionModeProperty);
        set => SetValue(InteractionModeProperty, value);
    }

    /// <summary>
    /// How <see cref="InteractionMode.PathAnnotation"/> collects points —
    /// a freehand stroke or a two-point segment (#934 D, E).
    /// </summary>
    public static readonly StyledProperty<PathCaptureKind> PathCaptureKindProperty =
        AvaloniaProperty.Register<PdfViewerControl, PathCaptureKind>(nameof(PathCaptureKind));

    public PathCaptureKind PathCaptureKind
    {
        get => GetValue(PathCaptureKindProperty);
        set => SetValue(PathCaptureKindProperty, value);
    }

    /// <summary>
    /// View mode: <see cref="PdfViewMode.SinglePage"/> (this control's own default — one page at
    /// a time, with all editing/redaction/selection interactions) or
    /// <see cref="PdfViewMode.Continuous"/> (a scrollable reading view of all
    /// pages, render-virtualized, with NO editing). Entering an editing
    /// interaction mode auto-switches back to SinglePage so the editing overlays
    /// (which are single-page by design, incl. security-critical redaction) are
    /// never driven against a continuous layout. The application does not rely on the control's
    /// default: <c>DocumentViewportSession</c> starts every document in Continuous.
    /// </summary>
    public static readonly StyledProperty<PdfViewMode> ViewModeProperty =
        AvaloniaProperty.Register<PdfViewerControl, PdfViewMode>(nameof(ViewMode), defaultValue: PdfViewMode.SinglePage);

    public PdfViewMode ViewMode
    {
        get => GetValue(ViewModeProperty);
        set => SetValue(ViewModeProperty, value);
    }

    /// <summary>
    /// One or two pages across in the continuous view (#2313). The single-page view, which
    /// every editing tool uses, always shows one page.
    /// </summary>
    public static readonly StyledProperty<PdfPageSpread> PageSpreadProperty =
        AvaloniaProperty.Register<PdfViewerControl, PdfPageSpread>(nameof(PageSpread), defaultValue: PdfPageSpread.Single);

    public PdfPageSpread PageSpread
    {
        get => GetValue(PageSpreadProperty);
        set => SetValue(PageSpreadProperty, value);
    }

    /// <summary>
    /// How selected/copied text is linearised into reading order (#774).
    /// Defaults to <see cref="ReadingOrderStrategy.ColumnAware"/> — the
    /// highest-quality multi-column copy. Changing it drops the cached
    /// per-page letter ordering so the next selection uses the new strategy.
    /// </summary>
    public static readonly StyledProperty<ReadingOrderStrategy> ReadingOrderStrategyProperty =
        AvaloniaProperty.Register<PdfViewerControl, ReadingOrderStrategy>(
            nameof(ReadingOrderStrategy), defaultValue: ReadingOrderStrategy.ColumnAware);

    public ReadingOrderStrategy ReadingOrderStrategy
    {
        get => GetValue(ReadingOrderStrategyProperty);
        set => SetValue(ReadingOrderStrategyProperty, value);
    }

    /// <summary>
    /// How copied text is whitespaced between lines — paragraph/list-aware
    /// <see cref="WhitespaceMode.Smart"/> (default) or the older
    /// line-faithful mode. Independent of reading order: this only affects the
    /// separators <see cref="TextSelectionEngine.JoinText(System.Collections.Generic.IReadOnlyList{Excise.Core.Graphics.Letter}, WhitespaceMode)"/>
    /// inserts, so changing it needs no re-sort — only the accessible-text cache
    /// is dropped.
    /// </summary>
    public static readonly StyledProperty<WhitespaceMode> WhitespaceModeProperty =
        AvaloniaProperty.Register<PdfViewerControl, WhitespaceMode>(
            nameof(WhitespaceMode), defaultValue: WhitespaceMode.Smart);

    public WhitespaceMode WhitespaceMode
    {
        get => GetValue(WhitespaceModeProperty);
        set => SetValue(WhitespaceModeProperty, value);
    }

    /// <summary>
    /// Monotonic host-provided content version. Increment when the same
    /// document instance has visually changed and the viewer should invalidate
    /// page caches and render the current view again.
    /// </summary>
    public static readonly StyledProperty<long> RenderVersionProperty =
        AvaloniaProperty.Register<PdfViewerControl, long>(nameof(RenderVersion));

    public long RenderVersion
    {
        get => GetValue(RenderVersionProperty);
        set => SetValue(RenderVersionProperty, value);
    }

    /// <summary>
    /// Is page currently loading?
    /// </summary>
    public static readonly StyledProperty<bool> IsLoadingProperty =
        AvaloniaProperty.Register<PdfViewerControl, bool>(nameof(IsLoading));

    public bool IsLoading
    {
        get => GetValue(IsLoadingProperty);
        private set => SetValue(IsLoadingProperty, value);
    }

    /// <summary>
    /// Whether the page's annotations are drawn. Default is <c>true</c>.
    ///
    /// Off renders the page content stream alone. Annotations are genuinely
    /// part of what a conforming viewer shows (§12.5), so this is not a
    /// fidelity switch — it answers a different question: what is IN the page
    /// versus what is overlaid on it. For a redaction tool that distinction
    /// matters, because a FreeText annotation looks like page content and is
    /// not, and a Widget's value is real text living outside the content
    /// stream entirely.
    /// </summary>
    public static readonly StyledProperty<bool> ShowAnnotationsProperty =
        AvaloniaProperty.Register<PdfViewerControl, bool>(nameof(ShowAnnotations), defaultValue: true);

    public bool ShowAnnotations
    {
        get => GetValue(ShowAnnotationsProperty);
        set => SetValue(ShowAnnotationsProperty, value);
    }


    /// <summary>
    /// Show COMMENT annotations — notes, FreeText, text markup, shapes, Ink,
    /// Stamp, FileAttachment, Caret (#1021).
    /// </summary>
    public static readonly StyledProperty<bool> ShowCommentAnnotationsProperty =
        AvaloniaProperty.Register<PdfViewerControl, bool>(nameof(ShowCommentAnnotations), defaultValue: true);

    public bool ShowCommentAnnotations
    {
        get => GetValue(ShowCommentAnnotationsProperty);
        set => SetValue(ShowCommentAnnotationsProperty, value);
    }

    /// <summary>
    /// Show FORM FIELDS and LINKS. Separate from comments because a field's
    /// value is page content a reviewer must see even with markup hidden.
    /// </summary>
    public static readonly StyledProperty<bool> ShowFieldAndLinkAnnotationsProperty =
        AvaloniaProperty.Register<PdfViewerControl, bool>(nameof(ShowFieldAndLinkAnnotations), defaultValue: true);

    public bool ShowFieldAndLinkAnnotations
    {
        get => GetValue(ShowFieldAndLinkAnnotationsProperty);
        set => SetValue(ShowFieldAndLinkAnnotationsProperty, value);
    }

    /// <summary>
    /// AUDIT MODE — reveal annotations that <c>/F</c> Hidden or NoView
    /// suppresses. Off by default; it draws what no conforming viewer shows.
    /// </summary>
    public static readonly StyledProperty<bool> RevealHiddenAnnotationsProperty =
        AvaloniaProperty.Register<PdfViewerControl, bool>(nameof(RevealHiddenAnnotations));

    public bool RevealHiddenAnnotations
    {
        get => GetValue(RevealHiddenAnnotationsProperty);
        set => SetValue(RevealHiddenAnnotationsProperty, value);
    }

    /// <summary>
    /// EXTENDED VIEW (#2088): paint optional content that any reading of a form
    /// XObject's unbalanced marked content paints, not only the §14.6 reading.
    /// Off by default. See <see cref="Excise.Rendering.RenderOptions.ShowExtendedOptionalContent"/>.
    /// </summary>
    public static readonly StyledProperty<bool> ShowExtendedOptionalContentProperty =
        AvaloniaProperty.Register<PdfViewerControl, bool>(nameof(ShowExtendedOptionalContent));

    public bool ShowExtendedOptionalContent
    {
        get => GetValue(ShowExtendedOptionalContentProperty);
        set => SetValue(ShowExtendedOptionalContentProperty, value);
    }

    /// <summary>
    /// Tint fillable form fields. Off by default — viewer chrome, never
    /// exported.
    /// </summary>
    public static readonly StyledProperty<bool> HighlightFormFieldsProperty =
        AvaloniaProperty.Register<PdfViewerControl, bool>(nameof(HighlightFormFields));

    public bool HighlightFormFields
    {
        get => GetValue(HighlightFormFieldsProperty);
        set => SetValue(HighlightFormFieldsProperty, value);
    }

    /// <summary>
    /// Show pages with their colours inverted, for reading in the dark. Viewer chrome: nothing is
    /// rendered again, and copies and exports keep the page's colours.
    /// </summary>
    public static readonly StyledProperty<bool> InvertPagesProperty =
        AvaloniaProperty.Register<PdfViewerControl, bool>(nameof(InvertPages), inherits: true);

    public bool InvertPages
    {
        get => GetValue(InvertPagesProperty);
        set => SetValue(InvertPagesProperty, value);
    }

    /// <summary>
    /// Does the control have an error?
    /// </summary>
    public static readonly StyledProperty<bool> HasErrorProperty =
        AvaloniaProperty.Register<PdfViewerControl, bool>(nameof(HasError));

    public bool HasError
    {
        get => GetValue(HasErrorProperty);
        private set => SetValue(HasErrorProperty, value);
    }

    /// <summary>
    /// Error message to display.
    /// </summary>
    public static readonly StyledProperty<string?> ErrorMessageProperty =
        AvaloniaProperty.Register<PdfViewerControl, string?>(nameof(ErrorMessage));

    public string? ErrorMessage
    {
        get => GetValue(ErrorMessageProperty);
        private set => SetValue(ErrorMessageProperty, value);
    }

    /// <summary>
    /// PDF annotations from the current page. The page's own drawing shows them; the viewer lays
    /// nothing over them.
    /// </summary>
    public static readonly StyledProperty<System.Collections.Generic.IEnumerable<Excise.Core.Document.PdfAnnotation>?> AnnotationsProperty =
        AvaloniaProperty.Register<PdfViewerControl, System.Collections.Generic.IEnumerable<Excise.Core.Document.PdfAnnotation>?>(nameof(Annotations));

    public System.Collections.Generic.IEnumerable<Excise.Core.Document.PdfAnnotation>? Annotations
    {
        get => GetValue(AnnotationsProperty);
        set => SetValue(AnnotationsProperty, value);
    }

    /// <summary>
    /// AcroForm fields on the current page. When set, the FormFieldsLayer
    /// canvas paints a clickable text input for each text/choice field and a
    /// checkbox for each button field. Mutating an input fires
    /// <see cref="FormFieldEdited"/>.
    /// </summary>
    public static readonly StyledProperty<System.Collections.Generic.IReadOnlyList<Excise.Core.Document.PdfField>?> FormFieldsProperty =
        AvaloniaProperty.Register<PdfViewerControl, System.Collections.Generic.IReadOnlyList<Excise.Core.Document.PdfField>?>(nameof(FormFields));

    public System.Collections.Generic.IReadOnlyList<Excise.Core.Document.PdfField>? FormFields
    {
        get => GetValue(FormFieldsProperty);
        set => SetValue(FormFieldsProperty, value);
    }

    /// <summary>
    /// The 1-based page under the pointer at the moment a right-click opened the context menu, or 0
    /// when no menu is open (#1817). "Current page" commands run from that menu act on THIS page:
    /// in continuous view the page under the pointer is not the page filling the viewport, and
    /// rotating or removing the wrong one is the failure this exists to prevent. Set on the
    /// right-press and cleared when the menu closes, so a toolbar command afterwards is unaffected.
    /// </summary>
    public static readonly StyledProperty<int> ContextMenuPageNumberProperty =
        AvaloniaProperty.Register<PdfViewerControl, int>(nameof(ContextMenuPageNumber));

    public int ContextMenuPageNumber
    {
        get => GetValue(ContextMenuPageNumberProperty);
        set => SetValue(ContextMenuPageNumberProperty, value);
    }

    /// <summary>
    /// The annotation under the pointer when a right-click opened the context menu, or null (#1815).
    /// Never a link, popup or form field, and never a hidden one. Cleared when the menu closes.
    /// </summary>
    public static readonly StyledProperty<Excise.Core.Document.PdfAnnotation?> ContextMenuAnnotationProperty =
        AvaloniaProperty.Register<PdfViewerControl, Excise.Core.Document.PdfAnnotation?>(nameof(ContextMenuAnnotation));

    public Excise.Core.Document.PdfAnnotation? ContextMenuAnnotation
    {
        get => GetValue(ContextMenuAnnotationProperty);
        set => SetValue(ContextMenuAnnotationProperty, value);
    }

    /// <summary>
    /// Supplies the AcroForm fields of ANY page by 1-based number. The continuous
    /// view shows many pages at once, so the current-page-only
    /// <see cref="FormFields"/> cannot feed it (#1807); each realized page slot
    /// asks for its own page's fields. Null leaves the continuous view read-only.
    /// </summary>
    public static readonly StyledProperty<Func<int, System.Collections.Generic.IReadOnlyList<Excise.Core.Document.PdfField>>?> PageFormFieldsProviderProperty =
        AvaloniaProperty.Register<PdfViewerControl, Func<int, System.Collections.Generic.IReadOnlyList<Excise.Core.Document.PdfField>>?>(nameof(PageFormFieldsProvider));

    public Func<int, System.Collections.Generic.IReadOnlyList<Excise.Core.Document.PdfField>>? PageFormFieldsProvider
    {
        get => GetValue(PageFormFieldsProviderProperty);
        set => SetValue(PageFormFieldsProviderProperty, value);
    }

    /// <summary>
    /// Asked before an input's edit is stored in its field (#1874). False refuses the edit:
    /// the field keeps its value and the input shows it again. The host enforces the
    /// document's form-fill permission here and tells the user why; a refusal after the
    /// store could not take the value back out of the field. Null admits every edit.
    /// </summary>
    public static readonly StyledProperty<Func<bool>?> FormFieldEditGateProperty =
        AvaloniaProperty.Register<PdfViewerControl, Func<bool>?>(nameof(FormFieldEditGate));

    public Func<bool>? FormFieldEditGate
    {
        get => GetValue(FormFieldEditGateProperty);
        set => SetValue(FormFieldEditGateProperty, value);
    }

    /// <summary>
    /// Highlights for hidden-behind-overlay text to paint on top of the
    /// rendered page. Bound to a VM observable collection; whenever it
    /// changes, <see cref="RefreshHiddenTextOverlays"/> redraws them.
    /// </summary>
    public static readonly StyledProperty<System.Collections.Generic.IEnumerable<HiddenTextHighlight>?> HiddenTextHighlightsProperty =
        AvaloniaProperty.Register<PdfViewerControl, System.Collections.Generic.IEnumerable<HiddenTextHighlight>?>(nameof(HiddenTextHighlights));

    public System.Collections.Generic.IEnumerable<HiddenTextHighlight>? HiddenTextHighlights
    {
        get => GetValue(HiddenTextHighlightsProperty);
        set => SetValue(HiddenTextHighlightsProperty, value);
    }

    public static readonly StyledProperty<System.Collections.Generic.IEnumerable<PdfTypewriterTextOperation>?> TypewriterTextOperationsProperty =
        AvaloniaProperty.Register<PdfViewerControl, System.Collections.Generic.IEnumerable<PdfTypewriterTextOperation>?>(nameof(TypewriterTextOperations));

    public System.Collections.Generic.IEnumerable<PdfTypewriterTextOperation>? TypewriterTextOperations
    {
        get => GetValue(TypewriterTextOperationsProperty);
        set => SetValue(TypewriterTextOperationsProperty, value);
    }

    #endregion

    #region Events

    /// <summary>
    /// Fired when a redaction rectangle is drawn.
    /// </summary>
    public event EventHandler<RedactionDrawnEventArgs>? RedactionDrawn;

    /// <summary>
    /// Fired when text is selected.
    /// </summary>
    public event EventHandler<TextSelectedEventArgs>? TextSelected;

    /// <summary>
    /// Raised when the user starts dragging the selected text (#2462), with the press that began
    /// it. The host runs the system drag, because it decides what may leave the document.
    /// </summary>
    public event EventHandler<PointerPressedEventArgs>? SelectionDragRequested;

    internal bool HasSelectionDragRequested => SelectionDragRequested != null;

    /// <summary>Identifies <see cref="IsSelectionDragEnabled"/>.</summary>
    public static readonly StyledProperty<bool> IsSelectionDragEnabledProperty =
        AvaloniaProperty.Register<PdfViewerControl, bool>(nameof(IsSelectionDragEnabled), defaultValue: true);

    /// <summary>
    /// Whether a press on selected text drags it, when <see cref="SelectionDragRequested"/> has a
    /// handler. When false the press starts a new selection.
    /// </summary>
    public bool IsSelectionDragEnabled
    {
        get => GetValue(IsSelectionDragEnabledProperty);
        set => SetValue(IsSelectionDragEnabledProperty, value);
    }

    /// <summary>
    /// Fired when the page changes.
    /// </summary>
    public event EventHandler<PageChangedEventArgs>? PageChanged;

    /// <summary>
    /// Fired when the user clicks an internal-document link. The handler
    /// typically sets <see cref="CurrentPage"/> to <see cref="LinkClickedEventArgs.PageNumber"/>.
    /// </summary>
    public event EventHandler<LinkClickedEventArgs>? LinkClicked;

    /// <summary>
    /// Fired when the user clicks an external (http/https/mailto) link
    /// (#625). The handler is responsible for confirming with the user
    /// before navigating — this control only reports the click, it never
    /// opens anything itself.
    /// </summary>
    public event EventHandler<ExternalLinkClickedEventArgs>? ExternalLinkClicked;

    /// <summary>
    /// Fired when the user clicks a link excise refuses to run — /Launch,
    /// /GoToE, /GoToR, or a URI action with a non-allowlisted scheme (#625).
    /// The handler typically shows a message explaining the refusal.
    /// </summary>
    public event EventHandler<DangerousLinkClickedEventArgs>? DangerousLinkClicked;

    /// <summary>
    /// Fired as the pointer moves over a link (any kind) or off one (#625).
    /// <c>null</c> target text means "no longer hovering a link" — hosts
    /// typically clear their status-bar hover text in that case.
    /// </summary>
    public event EventHandler<LinkHoveredEventArgs>? LinkHovered;

    /// <summary>
    /// Raised when the pointer enters or leaves an annotation carrying
    /// <c>/Contents</c> or <c>/T</c> (#1074), with a one-line description or
    /// null on exit.
    ///
    /// <para>Links are excluded — they have their own hover affordance via
    /// <see cref="LinkHovered"/>, and two strings competing for one status line
    /// helps nobody.</para>
    ///
    /// <para>This is READ AND DISPLAY only. It surfaces text already in the
    /// file; nothing here creates, edits or deletes an annotation.</para>
    /// </summary>
    public event EventHandler<AnnotationHoveredEventArgs>? AnnotationHovered;

    /// <summary>
    /// Fired when the user clicks an EXISTING /Text annotation's icon (#1788).
    /// Ambient — fires in every <see cref="InteractionMode"/>, exactly like a
    /// link click, so a note can be reopened for editing without first
    /// switching away from whatever tool is active.
    /// </summary>
    public event EventHandler<StickyNoteClickedEventArgs>? StickyNoteClicked;

    /// <summary>The pointer moved onto or off a note's icon (#2455), in any interaction mode.</summary>
    public event EventHandler<StickyNoteHoveredEventArgs>? StickyNoteHovered;

    /// <summary>
    /// Fired when <see cref="InteractionMode.StickyNote"/> is active and the
    /// user clicks a page point that is NOT an existing note's icon (#1788).
    /// A single click, not a drag — the host places the note's icon exactly
    /// there and opens its popup immediately.
    /// </summary>
    public event EventHandler<StickyNotePlacementRequestedEventArgs>? StickyNotePlacementRequested;

    /// <summary>
    /// Fired when a press-and-drag on an existing, NOT-currently-editing note
    /// moves it past the click/drag threshold (#1794) — the drag counterpart
    /// to <see cref="StickyNoteClicked"/> for the same ambient press/release
    /// gesture on a note's on-screen card. See
    /// <c>OnInteractionLayerPointerReleased</c> for the disambiguation.
    /// </summary>
    public event EventHandler<StickyNoteMovedEventArgs>? StickyNoteMoved;

    /// <summary>
    /// Fired when the user edits an AcroForm field via the FormFieldsLayer
    /// inputs. <see cref="FormFieldEditGate"/> admitted the edit and the control
    /// has already mutated the underlying PdfField; the host typically reacts
    /// by re-rendering the page so any baked-in appearance is refreshed.
    /// </summary>
    public event EventHandler<FormFieldEditedEventArgs>? FormFieldEdited;

    /// <summary>
    /// Fired when a field refuses an edit because it cannot represent the text
    /// (#1671) — the value was NOT stored and the input reverts to the stored
    /// value. The host must tell the user; nothing else will.
    /// </summary>
    public event EventHandler<FormFieldEditRejectedEventArgs>? FormFieldEditRejected;

    /// <summary>
    /// Fired when the user finishes drawing a new field rect in
    /// FormAuthoring mode. Carries the rect in PDF points (bottom-left
    /// origin) plus the host page number.
    /// </summary>
    public event EventHandler<FormFieldRectDrawnEventArgs>? FormFieldRectDrawn;

    /// <summary>
    /// Fired when the user finishes drawing a rect in
    /// <see cref="InteractionMode.ShapeAnnotation"/> mode. Carries the rect in
    /// PDF points (bottom-left origin) plus the host page number — the host
    /// decides which annotation type it becomes.
    /// </summary>
    public event EventHandler<ShapeAnnotationRectDrawnEventArgs>? ShapeAnnotationRectDrawn;

    /// <summary>
    /// Fired when the user finishes dragging the part of the page to keep in
    /// <see cref="InteractionMode.Crop"/> mode (#2375). Carries the rect in PDF
    /// points (bottom-left origin) plus the host page number.
    /// </summary>
    public event EventHandler<CropRectDrawnEventArgs>? CropRectDrawn;

    /// <summary>
    /// Raised when the user finishes a free-form drawing gesture in
    /// <see cref="InteractionMode.PathAnnotation"/> mode. Points are already in
    /// PDF content coordinates (#934 D).
    /// </summary>
    public event EventHandler<AnnotationPathDrawnEventArgs>? AnnotationPathDrawn;

    public event EventHandler<TypewriterTextCreatedEventArgs>? TypewriterTextCreated;
    public event EventHandler<TypewriterTextEditedEventArgs>? TypewriterTextEdited;
    public event EventHandler<TypewriterTextBoundsChangedEventArgs>? TypewriterTextBoundsChanged;
    public event EventHandler<TypewriterTextDeletedEventArgs>? TypewriterTextDeleted;

    #endregion

    #region Fields

    internal Point _dragStart;
    internal bool _isDragging;

    /// <summary>
    /// Click-vs-drag disambiguation for an ambient press on an existing,
    /// resting sticky note (#1794) — staged on press, resolved on release.
    /// See <c>PdfViewerControl.Interaction.cs</c>'s press/release handlers.
    /// </summary>
    /// <param name="IconRect">The note's own /Rect — its identity, unaffected by a move (#1797).</param>
    /// <param name="CardRect">The card's current /Rect (linked /Popup's own /Rect) — what a drag actually repositions.</param>
    internal readonly record struct StickyNoteDragCandidate(
        int PageNumber, PdfRectangle IconRect, PdfRectangle CardRect, Point PressDips, double PressPdfX, double PressPdfY);

    internal StickyNoteDragCandidate? _stickyNoteDragCandidate;

    // The single-page view's LOGICAL layout DPI: the Image is laid out at
    // pt × 120/72 DIPs, and the overlay, hit-testing and every redaction,
    // typewriter and form rect map through it. Despite the name it has not
    // been the render DPI since #682 made the raster follow the display, and
    // since #1487 the raster is at the device resolution, 96 × zoom × dpr
    // (SinglePageRenderPlan). It began as a render DPI, chosen over 200 for
    // 3× less rasterisation work; changing it now would move input mapping.
    internal const int DefaultRenderDpi = 120;
    // One raster pixel per device pixel per unit of zoom × dpr (#1487): an
    // Avalonia DIP is 1/96 inch. Same basis as ContinuousBaseDpi (#1480).
    internal const int SinglePageDeviceBaseDpi = 96;
    internal const int MinSinglePageRenderDpi = 12;
    internal const long MaxSinglePagePreviewPixels = 64L * 1024L * 1024L;

    // Per-page link and annotation lists for hit-testing, both views (#1842).
    // The single-page view drops the links when its page changes, as it
    // always has.
    private readonly ViewerPageCaches _pageCaches;
    internal ViewerPageCaches PageCaches => _pageCaches;
    private readonly ViewerAccessibility _accessibility;
    private readonly ViewerAnnotationSelection _annotationSelection;
    private readonly ViewerLockBadge _lockBadgeOwner;
    private readonly ViewerGestureZoom _gestureZoom;
    private readonly ViewerWheelPan _wheelPan;
    private readonly ViewerTouch _touch;
    private readonly ViewerPointerInteraction _pointer;
    private readonly ViewerFormFieldNavigation _formFieldNavigation;
    private readonly ViewerKeyboard _keyboard;
    private readonly ViewerAutomationProperties _automationProperties;
    private readonly ViewerTypewriterWatch _typewriterWatch;
    private readonly ViewerHiddenTextWatch _hiddenTextWatch;
    private readonly ViewerDocumentReactions _documentReactions;
    private readonly ViewerPropertyReactions _propertyReactions;
    private readonly ViewerViewRotation _viewRotation;
    private readonly ViewerSelectAll _selectAll;
    private readonly ViewerCacheGovernance _cacheGovernance;
    private readonly ViewerViewModeSwitch _viewModeSwitch;
    private readonly ViewerViewport _viewport;
    private readonly ViewerZoom _zoom;
    private readonly ViewerPageRefresh _pageRefresh;
    internal ViewerGestureZoom GestureZoom => _gestureZoom;
    internal ViewerAutomationProperties AutomationProperties => _automationProperties;

    /// <summary>Where the rendered pages have photos, for dark pages (#2615).</summary>
    internal PagePhotos Photos { get; } = new();
    /// <summary>Last link the pointer hovered, for hover enter/exit edge detection (#625).</summary>
    internal PdfLink? _lastHoveredLink;

    #endregion

    // #2069, #2517: keeps the render loop ticking briefly after input so the next
    // turn is not delayed by a display-link restart.
    internal readonly RenderLoopWarmth _renderLoopWarmth;

    /// <summary>The post-input render-loop hold (tests).</summary>
    internal RenderLoopWarmth RenderLoopWarmthForTests => _renderLoopWarmth;

    public PdfViewerControl()
    {
        _renderLoopWarmth = new RenderLoopWarmth(this);
        _pageCaches = new ViewerPageCaches(() => Document);
        _accessibility = new ViewerAccessibility(this);
        _annotationSelection = new ViewerAnnotationSelection(this);
        _lockBadgeOwner = new ViewerLockBadge(this);
        _gestureZoom = new ViewerGestureZoom(this);
        _wheelPan = new ViewerWheelPan(this);
        _touch = new ViewerTouch(this);
        _pointer = new ViewerPointerInteraction(this);
        _formFieldNavigation = new ViewerFormFieldNavigation(this);
        _keyboard = new ViewerKeyboard(this);
        _automationProperties = new ViewerAutomationProperties(this);
        _typewriterWatch = new ViewerTypewriterWatch(this);
        _hiddenTextWatch = new ViewerHiddenTextWatch(this);
        _documentReactions = new ViewerDocumentReactions(this);
        _propertyReactions = new ViewerPropertyReactions(this);
        _viewRotation = new ViewerViewRotation(this);
        _selectAll = new ViewerSelectAll(this);
        _cacheGovernance = new ViewerCacheGovernance(this);
        _viewModeSwitch = new ViewerViewModeSwitch(this);
        _viewport = new ViewerViewport(this);
        _zoom = new ViewerZoom(this);
        _pageRefresh = new ViewerPageRefresh(this);
        InitializeComponent();
        ApplyViewTemplates();
        WireTemplateParts();
        ForwardEventsToCommands();
        WireLockBadge();
        MetricsViewerId = ViewerMetrics.Register(this);
        Focusable = true;
        UpdateViewerAutomationProperties();
        DetachedFromVisualTree += OnDetachedFromVisualTreeHandler;
        AttachedToVisualTree += OnAttachedToVisualTreeHandler;
    }

    /// <summary>
    /// The mirror of <see cref="OnDetachedFromVisualTreeHandler"/> (#1929): restore the
    /// viewport subscription and re-arm the continuous view, so a viewer moved to another
    /// host keeps reporting its viewport and following scrolls.
    /// </summary>
    private void OnAttachedToVisualTreeHandler(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _viewport.SubscribeSinglePage();
        ContinuousPart.OnAttached();
    }

    /// <summary>
    /// ⚠️ Class handlers are STATIC scope — one registration fires for every
    /// instance of the control. These lived in the instance constructor for a
    /// long time, which meant every constructed viewer added a duplicate
    /// handler set: with N viewers ever created in the process, one property
    /// change invoked each handler N times. The app creates a single viewer
    /// so it never noticed; the test host creates dozens, and the duplicate
    /// OnZoomLevelChanged invocations re-entered ApplyContinuousZoom and
    /// destroyed the #700 zoom anchor mid-flight (plus N-fold duplicate
    /// renders everywhere else). Register once, in the static constructor.
    /// </summary>
    static PdfViewerControl()
    {
        DocumentProperty.Changed.AddClassHandler<PdfViewerControl>((control, e) =>
            control.OnDocumentChanged());
        CurrentPageProperty.Changed.AddClassHandler<PdfViewerControl>((control, e) =>
            control.OnCurrentPageChanged());
        ZoomLevelProperty.Changed.AddClassHandler<PdfViewerControl>((control, e) =>
            control.OnZoomLevelChanged());
        IsLoadingProperty.Changed.AddClassHandler<PdfViewerControl>((control, e) =>
            control.SinglePagePart.OnLoadingStateChanged());
        HasErrorProperty.Changed.AddClassHandler<PdfViewerControl>((control, e) =>
            control.SinglePagePart.OnErrorStateChanged());
        ErrorMessageProperty.Changed.AddClassHandler<PdfViewerControl>((control, e) =>
            control.SinglePagePart.OnErrorMessageChanged());
        FormFieldsProperty.Changed.AddClassHandler<PdfViewerControl>((control, _) =>
        {
            control.SinglePagePart.RedrawFormFieldsLayer();
            control.ContinuousPart.RefreshContinuousFormFieldsIfChanged();
        });
        PageFormFieldsProviderProperty.Changed.AddClassHandler<PdfViewerControl>((control, _) =>
            control.ContinuousPart.RefreshContinuousFormFieldsIfChanged());

        // #1817: forget the right-clicked page when its menu closes. Posted, not immediate: a menu
        // item's command runs around the time the menu closes and must still see the page. Registered
        // here, once per process, like every handler above (a per-instance class handler stacks).
        ContextMenuProperty.Changed.AddClassHandler<PdfViewerControl>((control, e) =>
        {
            if (e.OldValue is ContextMenu closedOld) closedOld.Closed -= control.OnContextMenuClosed;
            if (e.NewValue is ContextMenu added) added.Closed += control.OnContextMenuClosed;
        });
        HiddenTextHighlightsProperty.Changed.AddClassHandler<PdfViewerControl>((control, e) =>
            control._hiddenTextWatch.OnHighlightsChanged(
                e.OldValue as System.Collections.Generic.IEnumerable<HiddenTextHighlight>,
                e.NewValue as System.Collections.Generic.IEnumerable<HiddenTextHighlight>));
        TypewriterTextOperationsProperty.Changed.AddClassHandler<PdfViewerControl>((control, e) =>
            control._typewriterWatch.OnOperationsChanged(
                e.OldValue as System.Collections.Generic.IEnumerable<PdfTypewriterTextOperation>,
                e.NewValue as System.Collections.Generic.IEnumerable<PdfTypewriterTextOperation>));
        ViewModeProperty.Changed.AddClassHandler<PdfViewerControl>((control, _) =>
            control.OnViewModeChanged());
        PageSpreadProperty.Changed.AddClassHandler<PdfViewerControl>((control, _) =>
            control.ContinuousPart.OnPageSpreadChanged());
        ViewRotationProperty.Changed.AddClassHandler<PdfViewerControl>((control, _) =>
        {
            // The highlight is drawn where the page was. An editing mode keeps it, for Redact Selection.
            if (!IsEditingMode(control.InteractionMode))
                control._pointer.ClearTextSelectionAfterClick();
            control.UpdateShownRotation();
        });
        RenderVersionProperty.Changed.AddClassHandler<PdfViewerControl>((control, _) =>
            control.OnRenderVersionChanged());
        ReadingOrderStrategyProperty.Changed.AddClassHandler<PdfViewerControl>((control, _) =>
            control.OnReadingOrderStrategyChanged());
        // Editing interactions are single-page only. If the host turns on an
        // editing mode while we're in the continuous reading view, switch back
        // to single-page (at the current page) so the editing overlays line up
        // with a single rendered page — never a continuous stack.
        InteractionModeProperty.Changed.AddClassHandler<PdfViewerControl>((control, e) =>
        {
            if (control.ViewMode == PdfViewMode.Continuous
                && e.NewValue is InteractionMode m && IsEditingMode(m))
            {
                control.ViewMode = PdfViewMode.SinglePage;
            }

            // #1648: leaving typewriter mode discards boxes nobody typed in.
            // An empty box is a click the user backed out of; keeping it leaves
            // an invisible artefact in the document that only reappears when
            // they next enter the mode.
            if (e.OldValue is InteractionMode.Typewriter && e.NewValue is not InteractionMode.Typewriter)
                control.SinglePagePart.DiscardEmptyPendingTypewriterText();

            // #1648: nothing is being edited until the user picks a box. Without
            // this, re-entering the mode dresses whichever box was last focused
            // — the reader is shown an editing box they did not ask for, and the
            // page stops looking like the document.
            if (e.NewValue is not InteractionMode.Typewriter)
                control.SinglePagePart.ClearTypewriterFocus();

            control.UpdateShownRotation(); // #2324
            control.SinglePagePart.RedrawTypewriterLayer();
        });
    }

    /// <summary>
    /// End of life (#2165): releases what the two views own (render gate, token source, bitmap
    /// caches). The viewer has no other end-of-life hook; the host calls this when its window
    /// closes. A viewer that may be re-attached must not be disposed.
    /// </summary>
    public void Dispose()
    {
        _viewport.Unsubscribe();
        SinglePagePart.Dispose();
        ContinuousPart.Dispose();
        GC.SuppressFinalize(this);
    }

    private void OnDetachedFromVisualTreeHandler(object? sender, VisualTreeAttachmentEventArgs e)
    {
        // A detached single-page viewer must not publish an in-flight result
        // into controls that are no longer attached (the view's Detach).
        SinglePagePart.Detach();

        // A detached viewer (e.g. a closed window during a test) must do NO more
        // continuous rendering: a queued render pass / in-flight cell completion
        // touching the now-disposed document would throw and destabilise the
        // shared dispatcher (observed as a cross-test ObjectDisposedException
        // cleanup-failure cascade). The continuous view's Detach sets the flag
        // that hard-stops all continuous work, drops its scroll subscriptions and
        // container hooks, and cancels in-flight cell renders (#848).
        _viewport.Unsubscribe();
        ContinuousPart.Detach();
        _renderLoopWarmth.Detach();
    }

    /// <summary>
    /// An interaction mode that DRAWS/EDITS onto a single rendered page and
    /// therefore needs single-page layout, so entering it in the continuous
    /// reading view auto-switches back to single-page. Text selection is
    /// deliberately excluded (#815): it is a read affordance like link clicking,
    /// not an edit, and now works in the continuous view via a per-page selection
    /// overlay — so it must NOT force single-page.
    /// </summary>
    internal static bool IsEditingMode(InteractionMode m) =>
        m is InteractionMode.Redaction or InteractionMode.FormAuthoring or InteractionMode.Typewriter;

    internal static Rect ToAvaloniaRect(PdfPageRect rect) =>
        new(rect.X, rect.Y, rect.Width, rect.Height);


    /// <summary>
    /// A path in progress belongs to the mode and gesture that started
    /// it. Leaving draw mode — or switching Polygon to Ink — must not leave a
    /// half-built path to be committed later by an unrelated click. A host that
    /// wants to keep it calls <see cref="FinishPathInProgress"/> first.
    /// </summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        _propertyReactions.OnPropertyChanged(change);
    }

    internal ViewerPointerInteraction Pointer => _pointer;


    // #1842: the facade is the one state both views read (IViewerState); the
    // interface is implemented by the styled properties above, except this one.
    double IViewerState.RenderScaling => EffectiveRenderScaling;

    // #1842: the facade is the sink every form-field input reports to, in both views.
    bool IFormFieldEditSink.AdmitEdit() => FormFieldEditGate?.Invoke() != false;

    /// <summary>Asked for one field after <see cref="FormFieldEditGate"/>: why it may not change, or null (#2593).</summary>
    public Func<Excise.Core.Document.PdfField, string?>? FormFieldRefusal { get; set; }

    string? IFormFieldEditSink.RefusalFor(Excise.Core.Document.PdfField field) => FormFieldRefusal?.Invoke(field);

    void IFormFieldEditSink.EditStored(Excise.Core.Document.PdfField field, string? newValue, string? oldValue) =>
        _formFieldNavigation.EditStored(field, newValue, oldValue);

    internal void RaiseFormFieldEdited(FormFieldEditedEventArgs e) => FormFieldEdited?.Invoke(this, e);

    /// <summary>The page shows the form's own drawing of its fields.</summary>
    internal bool DrawsFieldWidgets => ShowAnnotations && ShowFieldAndLinkAnnotations;

    void IFormFieldEditSink.EditRejected(string fieldName, string message) =>
        FormFieldEditRejected?.Invoke(this, new FormFieldEditRejectedEventArgs(fieldName, message));


    /// <summary>
    /// Give the two views their templates now (#1842 Phase B). A <c>TemplatedControl</c> is
    /// otherwise templated when it is first styled and measured, which for a viewer outside a
    /// window never happens; the wiring below, the viewer's API and its tests use the views'
    /// parts from construction on, as they did when the views were <c>UserControl</c>s.
    /// <c>ApplyStyling</c> finds each view's ControlTheme in this control's own resources
    /// (PdfViewerControl.axaml) through the view's logical parent, before the viewer has a
    /// window; attaching to one later keeps the same template.
    /// </summary>
    private void ApplyViewTemplates()
    {
        foreach (var view in new global::Avalonia.Controls.Primitives.TemplatedControl[] { ContinuousPart, SinglePagePart })
        {
            view.ApplyStyling();
            if (view.Template is null)
                throw new InvalidOperationException(
                    $"{view.GetType().Name} has no ControlTheme in reach; PdfViewerControl.axaml merges it (#1842).");
            view.ApplyTemplate();
        }
    }

    /// <summary>
    /// Wire the template parts after the generated <c>InitializeComponent</c> has
    /// loaded the XAML (once) and <see cref="ApplyViewTemplates"/> has given the two
    /// views their parts (#1842). The thirteen root
    /// <c>AddHandler</c> registrations below must stay in this file: the GUI
    /// interaction registry keys its viewer rows on it.
    /// </summary>
    private void WireTemplateParts()
    {
        WireSinglePageView();

        // Pointer handlers — attached at the UserControl root level using
        // AddHandler with handledEventsToo:true so they fire even when an
        // intermediate control (e.g. an invisible-but-hit-testable
        // overlay Grid) intercepts the bubble path. Pre-fix attachment
        // was on _interactionLayer (zero-sized — never received events)
        // and then on ZoomHost (skipped when ErrorOverlay sat as a
        // sibling above it). Listening at the UserControl root catches
        // everything; the handlers compute pointer coords relative to
        // the ZoomHost wrapper themselves.
        // Register on a SINGLE routing pass (Bubble). handledEventsToo:true
        // still delivers the event even when an intermediate control marked it
        // handled, so the root handler catches everything — but only ONCE.
        // Registering for Tunnel|Bubble fired each handler twice per event
        // (once descending, once ascending), which double-dispatched pointer
        // presses — e.g. a single in-page link click was handled twice (#675).
        AddHandler(PointerPressedEvent, OnInteractionLayerPointerPressed,
            global::Avalonia.Interactivity.RoutingStrategies.Bubble,
            handledEventsToo: true);
        // #2524: a note's icon over a form field takes the press before the field's input does.
        AddHandler(PointerPressedEvent, OnNoteOverFormFieldPressedTunnel,
            global::Avalonia.Interactivity.RoutingStrategies.Tunnel,
            handledEventsToo: true);
        // Leaving the control must clear hover feedback. The move handler
        // cannot do it — it only runs while the pointer is INSIDE — so without
        // this the status bar keeps describing something the pointer is nowhere
        // near. Affected link hover (#625) from the start; annotation hover
        // (#1074) inherited it.
        //
        // ⚠️ DIRECT, not Tunnel|Bubble. PointerExited and PointerEntered are
        // registered RoutingStrategies.Direct in Avalonia (verified against
        // InputElement.PointerExitedEvent.RoutingStrategies, which reports
        // Direct where PointerMoved reports Tunnel, Bubble). A Tunnel|Bubble
        // registration here never fires at all — which it did not, and the
        // silence was misread as "headless does not raise the event" and cost
        // this fix a round trip (#1075).
        AddHandler(PointerExitedEvent, OnViewerPointerExited,
            global::Avalonia.Interactivity.RoutingStrategies.Direct,
            handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnInteractionLayerPointerMoved,
            global::Avalonia.Interactivity.RoutingStrategies.Bubble,
            handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnInteractionLayerPointerReleased,
            global::Avalonia.Interactivity.RoutingStrategies.Bubble,
            handledEventsToo: true);
        AddHandler(KeyDownEvent, OnViewerKeyDown,
            global::Avalonia.Interactivity.RoutingStrategies.Tunnel | global::Avalonia.Interactivity.RoutingStrategies.Bubble,
            handledEventsToo: false);

        // Wheel-zoom and middle-button pan (#827). Registered on Tunnel ONLY so
        // the root sees the gesture before the inner ScrollViewer's own bubble
        // handler — letting us suppress native scroll for Ctrl+wheel by marking
        // the event Handled. Tunnel-only (not Tunnel|Bubble) deliberately: the
        // #675 double-fire came from registering both passes.
        AddHandler(PointerWheelChangedEvent, OnViewerPointerWheelChanged,
            global::Avalonia.Interactivity.RoutingStrategies.Tunnel,
            handledEventsToo: true);
        AddHandler(PointerPressedEvent, OnPanPointerPressed,
            global::Avalonia.Interactivity.RoutingStrategies.Tunnel,
            handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnPanPointerMoved,
            global::Avalonia.Interactivity.RoutingStrategies.Tunnel,
            handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnPanPointerReleased,
            global::Avalonia.Interactivity.RoutingStrategies.Tunnel,
            handledEventsToo: true);

        // Trackpad pinch and the macOS two-finger double-tap zoom around the pointer (#2390).
        AddHandler(PointerTouchPadGestureMagnifyStartedEvent, OnViewerMagnifyStarted,
            global::Avalonia.Interactivity.RoutingStrategies.Bubble,
            handledEventsToo: true);
        AddHandler(PointerTouchPadGestureMagnifyEvent, OnViewerMagnify,
            global::Avalonia.Interactivity.RoutingStrategies.Bubble,
            handledEventsToo: true);
        AddHandler(PointerTouchPadGestureMagnifyEndedEvent, OnViewerMagnifyEnded,
            global::Avalonia.Interactivity.RoutingStrategies.Bubble,
            handledEventsToo: true);
        AddHandler(MacOSEvents.SmartMagnifyEvent, OnViewerSmartMagnify,
            global::Avalonia.Interactivity.RoutingStrategies.Bubble,
            handledEventsToo: true);

        WireTouch();

        // Surface viewport changes (scrollbars appearing/disappearing,
        // sidebars toggling, window resizes). Subscribe directly to the
        // ScrollViewer's Viewport AvaloniaProperty — it raises only on
        // actual value changes. Initial implementation used LayoutUpdated,
        // which fires on EVERY layout pass of the whole tree and created a
        // feedback loop with tooltips: hovering a button popped a tooltip,
        // tooltip layout fired LayoutUpdated, our handler pushed Viewport
        // (sometimes oscillating sub-pixel) to the VM, ReapplyFitModeIfNeeded
        // re-set ZoomLevel, triggering yet more layout. Result: button
        // tooltips flickered and the button was unclickable.
        _viewport.SubscribeSinglePage();

        WireContinuousView();
    }

    private void OnContextMenuClosed(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            ContextMenuPageNumber = 0;
            ContextMenuAnnotation = null;
            ContextMenuPagePoint = null;
        }, DispatcherPriority.Background);

    /// <summary>
    /// The actual visible page area, in DIPs, *inside* the scroll bars.
    /// Use this — not the outer control's Bounds — for fit-zoom math, so
    /// the answer doesn't include the strip a vertical scrollbar steals.
    /// </summary>
    public Size GetVisibleViewportSize() => _viewport.GetVisibleViewportSize();

    /// <summary>Raised when the inside-the-scrollbars viewport size changes.</summary>
    public event EventHandler<Size>? VisibleViewportChanged;

    internal void RaiseVisibleViewportChanged(Size viewport) => VisibleViewportChanged?.Invoke(this, viewport);

    internal void OnScrollViewerViewportChanged(Size newViewport) =>
        _viewport.OnScrollViewerViewportChanged(newViewport);

    internal void ReportActiveViewport() => _viewport.ReportActiveViewport();

    private void OnViewerKeyDown(object? sender, KeyEventArgs e) =>
        _keyboard.OnKeyDown(sender, e);

    /// <summary>
    /// Tab from a page's last field to the next page that has one, or Shift+Tab from its first to the page
    /// before (#2634). Only pages in view have inputs, so there Tab found nothing but the toolbar.
    /// </summary>
    /// <returns>False when the ordinary Tab does it: a field on the same page, an input already built, or no field left.</returns>
    internal bool TabToAnotherPage(object? source, bool backward) =>
        _formFieldNavigation.TabToAnotherPage(source, backward);

    /// <summary>
    /// Go from the form field being filled in to the next one, or the one before, in the order Tab takes them
    /// and across pages (#2680). For a host's Next and Previous buttons, which a phone has in place of Tab.
    /// </summary>
    /// <returns>False when no field has the focus, or there is none left that way.</returns>
    public bool MoveToFormField(bool backward) =>
        _formFieldNavigation.MoveToFormField(backward);

    /// <summary>
    /// Bring the form field being filled in into view, zoomed in to <paramref name="minimumZoom"/> when the
    /// page is smaller than that; it never zooms out (#2680). For a host whose keyboard covers the page.
    /// Continuous view only.
    /// </summary>
    public void ShowFocusedFormField(double minimumZoom = 0) =>
        _formFieldNavigation.ShowFocusedFormField(minimumZoom);

    /// <summary>
    /// Has the focus while the field that had it is not in the visual tree, which is for a moment when its page is
    /// laid out or its inputs are built again (#2696). For Android, which closes the keyboard when nothing has the
    /// focus, and on a phone held sideways does not open it again. A <see cref="TextBox"/> of the host's that
    /// cannot be seen. Null, the default, leaves the focus nowhere for that moment.
    /// </summary>
    public TextBox? FocusHolder { get; set; }

    /// <summary>Text not yet committed is committed, as whenever a field is left.</summary>
    internal bool HoldFocus() => _formFieldNavigation.HoldFocus();

    /// <summary>
    /// Single-page view: the field on another page that Tab goes to, until that page's inputs are drawn (#2634).
    /// The host hands over the page's fields some time after the page has changed.
    /// </summary>
    internal (int Page, FormFieldInputFactory.FocusedInput Field)? TabbedToField { get; set; }

    internal void UpdateViewerAutomationProperties() =>
        _automationProperties.Update();

    /// <summary>
    /// Expose the document content to the platform accessibility tree via a
    /// custom peer that carries the current page's text (issue #631). The
    /// rendered page is otherwise an opaque bitmap to screen readers.
    /// </summary>
    protected override AutomationPeer OnCreateAutomationPeer() =>
        _automationProperties.CreatePeer();

    internal void NotifyAutomationPageTextChangedIfNeeded() =>
        _automationProperties.NotifyPageTextChangedIfNeeded();


    private void OnZoomLevelChanged() => _zoom.OnZoomLevelChanged();


    #region Property reactions and the single-page render plan

    private void OnDocumentChanged() => _documentReactions.OnDocumentChanged();

    private void OnCurrentPageChanged() => _documentReactions.OnCurrentPageChanged();

    private void OnReadingOrderStrategyChanged() => _documentReactions.OnReadingOrderStrategyChanged();

    private void OnRenderVersionChanged() => _documentReactions.OnRenderVersionChanged();

    internal void ShowPagesAgain() => _documentReactions.ShowPagesAgain();

    internal void RaisePageChanged(int pageNumber) =>
        PageChanged?.Invoke(this, new PageChangedEventArgs(pageNumber));

    internal static int EffectiveSinglePageRenderDpi(PdfPage page) =>
        ViewerSinglePageRenderPlan.EffectiveSinglePageRenderDpi(page);

    internal static (int DeviceDpi, double BitmapDpi) SinglePageRenderPlan(int logicalDpi, double scale, double maxScale) =>
        ViewerSinglePageRenderPlan.SinglePageRenderPlan(logicalDpi, scale, maxScale);

    internal static Size SinglePageLayoutSize(double widthPt, double heightPt, int logicalDpi) =>
        ViewerSinglePageRenderPlan.SinglePageLayoutSize(widthPt, heightPt, logicalDpi);

    internal static double MaxSinglePageRenderScale(double widthPt, double heightPt, int logicalDpi) =>
        ViewerSinglePageRenderPlan.MaxSinglePageRenderScale(widthPt, heightPt, logicalDpi);

    /// <summary>Drop the cached bitmaps — call when document changes or content edits invalidate prior renders.</summary>
    public void InvalidatePageCache() => _pageRefresh.InvalidatePageCache();


    #endregion

    #region Public Methods

    /// <summary>
    /// The document's page structure changed in place (rotate, move, insert, delete) on
    /// the same <see cref="Document"/> instance, so no property change tells the views.
    /// Continuous view rebuilds its layout (<see cref="RefreshContinuousLayout"/>). Single
    /// page drops the selection, whose letters were mapped for the old geometry, and
    /// re-renders the displayed page.
    /// </summary>
    /// <remarks>
    /// #1983: single page used to do nothing here. At an unchanged zoom the Image kept the
    /// pre-rotation bitmap while search highlights were placed for the new rotation, so
    /// every highlight sat off its text. The re-render cannot reuse the old bitmap because
    /// the single-page cache is keyed by rotation as well as page and DPI; the bitmap on
    /// screen is replaced when the new one lands, not disposed first (the hazard the
    /// view model's reload comment warns about).
    /// </remarks>
    public void RefreshAfterStructureChange() => _pageRefresh.RefreshAfterStructureChange();

    /// <summary>
    /// #2030: the form-field input that has the focus when the document changed under it, for the
    /// overlay rebuild to give the focus back to. An XFA fill replaces every generated field, and
    /// the continuous view tears its slots down before it rebuilds their inputs, so the input's own
    /// overlay can no longer see what was focused. Forgotten once used, or when the dispatcher is
    /// next idle, so a later rebuild never moves the focus the user put elsewhere.
    /// </summary>
    internal FormFieldInputFactory.FocusedInput? PendingFormFieldFocus { get; set; }

    /// <summary>
    /// Store what is being typed in a form field and has not been committed by Enter, Tab or
    /// leaving the field (#2284), raising <see cref="FormFieldEdited"/> as those do. For a host
    /// about to save the document, or to ask whether its changes may be lost.
    /// </summary>
    public void CommitFormFieldTyping() => _formFieldNavigation.CommitFormFieldTyping();

    /// <summary>Text typed in form fields and not yet committed, for a host that keeps unsaved work (#2664). Changes nothing.</summary>
    public IReadOnlyList<(Excise.Core.Document.PdfField Field, string Text)> UncommittedFormFieldText() =>
        _formFieldNavigation.UncommittedFormFieldText();

    internal void RememberFocusedFormField() => _formFieldNavigation.RememberFocusedFormField();

    /// <summary>
    /// Navigate to the next page.
    /// </summary>
    public void NextPage() => _zoom.NextPage();

    /// <summary>
    /// Navigate to the previous page.
    /// </summary>
    public void PreviousPage() => _zoom.PreviousPage();

    /// <summary>
    /// Zoom in by 25%.
    /// </summary>
    public void ZoomIn() => _zoom.ZoomIn();

    /// <summary>
    /// Zoom out by 25%.
    /// </summary>
    public void ZoomOut() => _zoom.ZoomOut();

    /// <summary>
    /// Reset zoom to 100%.
    /// </summary>
    public void ZoomToActualSize() => _zoom.ZoomToActualSize();


    #endregion

    // Event raises and forwards used by the feature owners (#2814).
    internal void RaiseStickyNoteClicked(StickyNoteClickedEventArgs e) => StickyNoteClicked?.Invoke(this, e);
    internal void RaiseStickyNoteMoved(StickyNoteMovedEventArgs e) => StickyNoteMoved?.Invoke(this, e);
    internal void RaiseStickyNoteHovered(StickyNoteHoveredEventArgs e) => StickyNoteHovered?.Invoke(this, e);
    internal void RaiseStickyNotePlacementRequested(StickyNotePlacementRequestedEventArgs e) => StickyNotePlacementRequested?.Invoke(this, e);
    internal void RaiseSelectionDragRequested(PointerPressedEventArgs e) => SelectionDragRequested?.Invoke(this, e);
    internal void RaiseRedactionDrawn(RedactionDrawnEventArgs e) => RedactionDrawn?.Invoke(this, e);
    internal void RaiseFormFieldRectDrawn(FormFieldRectDrawnEventArgs e) => FormFieldRectDrawn?.Invoke(this, e);
    internal void RaiseShapeAnnotationRectDrawn(ShapeAnnotationRectDrawnEventArgs e) => ShapeAnnotationRectDrawn?.Invoke(this, e);
    internal void RaiseCropRectDrawn(CropRectDrawnEventArgs e) => CropRectDrawn?.Invoke(this, e);
    internal void RaiseAnnotationHovered(AnnotationHoveredEventArgs e) => AnnotationHovered?.Invoke(this, e);
    internal void RaiseTextSelected(TextSelectedEventArgs e) => TextSelected?.Invoke(this, e);
    internal void RaiseTypewriterTextCreated(TypewriterTextCreatedEventArgs e) => TypewriterTextCreated?.Invoke(this, e);
    internal void RaiseTypewriterTextEdited(TypewriterTextEditedEventArgs e) => TypewriterTextEdited?.Invoke(this, e);
    internal void RaiseTypewriterTextBoundsChanged(TypewriterTextBoundsChangedEventArgs e) => TypewriterTextBoundsChanged?.Invoke(this, e);
    internal void RaiseTypewriterTextDeleted(TypewriterTextDeletedEventArgs e) => TypewriterTextDeleted?.Invoke(this, e);
    internal void RaiseLinkClicked(LinkClickedEventArgs e) => LinkClicked?.Invoke(this, e);
    internal void RaiseExternalLinkClicked(ExternalLinkClickedEventArgs e) => ExternalLinkClicked?.Invoke(this, e);
    internal void RaiseDangerousLinkClicked(DangerousLinkClickedEventArgs e) => DangerousLinkClicked?.Invoke(this, e);
    internal void RaiseLinkHovered(LinkHoveredEventArgs e) => LinkHovered?.Invoke(this, e);
    internal void RaiseAnnotationPathDrawn(AnnotationPathDrawnEventArgs e) => AnnotationPathDrawn?.Invoke(this, e);
    internal void RaiseAnnotationLockToggleRequested(AnnotationLockToggleRequestedEventArgs e) => AnnotationLockToggleRequested?.Invoke(this, e);
    internal void RaiseFingerSelectionChanged(FingerSelectionChangedEventArgs e) => FingerSelectionChanged?.Invoke(this, e);
    internal void RaiseAnnotationMoved(AnnotationMovedEventArgs e) => AnnotationMoved?.Invoke(this, e);

    internal bool ContainsPoint(PdfAnnotation a, int pageNumber, double x, double y) => _pointer.ContainsPoint(a, pageNumber, x, y);
    internal PdfAnnotation? ContextMenuAnnotationAt(int pageNumber, double pdfX, double pdfY) => _pointer.ContextMenuAnnotationAt(pageNumber, pdfX, pdfY);
    internal PdfAnnotation? HitTestAnnotationForContextMenu(PointerEventArgs e) => _pointer.HitTestAnnotationForContextMenu(e);
    internal bool IsCategoryShown(PdfAnnotation a) => _pointer.IsCategoryShown(a);
    internal bool IsOverText(int pageNumber, double pdfX, double pdfY, bool cachedLettersOnly) => _pointer.IsOverText(pageNumber, pdfX, pdfY, cachedLettersOnly);
    internal bool IsPointerOverSelection(PointerEventArgs e) => _pointer.IsPointerOverSelection(e);
    internal bool MayDragSelection(PointerPressedEventArgs e) => _pointer.MayDragSelection(e);
    internal PdfAnnotation? StickyNoteAt(int pageNumber, double pdfX, double pdfY) => _pointer.StickyNoteAt(pageNumber, pdfX, pdfY);
    internal Rect? ViewerPositionOf(int pageNumber, PdfRectangle rect, bool exact) => _pointer.ViewerPositionOf(pageNumber, rect, exact);
    internal bool PressIsNoteOverFormField => _pointer.PressIsNoteOverFormField;
    internal static bool IsFormFieldInputEvent(global::Avalonia.Interactivity.RoutedEventArgs e) => ViewerPointerInteraction.IsFormFieldInputEvent(e);
    internal void StopPinchIdleTimer() => _gestureZoom.StopPinchIdleTimer();
    internal void StartPinchIdleTimer() => _gestureZoom.StartPinchIdleTimer();

    public static readonly StyledProperty<int> ViewRotationProperty =
        AvaloniaProperty.Register<PdfViewerControl, int>(nameof(ViewRotation), validate: degrees => degrees is 0 or 90 or 180 or 270);

    /// <summary>
    /// Degrees clockwise to show every page turned: 0, 90, 180 or 270. Redaction, form design and typing on
    /// the page show it as the file has it, because what they place is saved that way up.
    /// </summary>
    public int ViewRotation
    {
        get => GetValue(ViewRotationProperty);
        set => SetValue(ViewRotationProperty, value);
    }

    PdfPage IViewerState.ShownPage(PdfDocument document, int pageNumber) => ShownPage(document, pageNumber);

    internal PdfPage ShownPage(PdfDocument document, int pageNumber) =>
        _viewRotation.ShownPage(document, pageNumber);

    PdfPageRect IViewerState.FromDocumentPage(PdfPageRect rect) => _viewRotation.FromDocumentPage(rect);

    PdfPageRect IViewerState.ToDocumentPage(PdfPageRect rect) => _viewRotation.ToDocumentPage(rect);

    internal void UpdateShownRotation() => _viewRotation.UpdateShownRotation();

    /// <summary>
    /// Select every letter of one page and report it exactly as a finished drag would, so the
    /// highlight, <see cref="TextSelected"/> and everything downstream of it (Copy, Highlight,
    /// Redact Selection) treat it as an ordinary selection.
    /// </summary>
    /// <param name="pageNumber">1-based page, or 0 for the page a right-click opened the menu on,
    /// else the page filling the viewport (continuous view) or the displayed page (single-page).</param>
    /// <returns>False when there is no document or the page has no text.</returns>
    public bool SelectAllText(int pageNumber = 0) => _selectAll.SelectAllText(pageNumber);

    internal IReadOnlyList<string> GetAccessibleAltTexts() => _accessibility.GetAccessibleAltTexts();
    internal IReadOnlyList<string> GetAccessibleActualTexts() => _accessibility.GetAccessibleActualTexts();
    internal string GetAccessibleReadingOrderText() => _accessibility.GetAccessibleReadingOrderText();
    internal IReadOnlyList<AccessibleStructNode> GetAccessibleStructRoleNodes() => _accessibility.GetAccessibleStructRoleNodes();
    internal AccessibleStructNode? CurrentStructureNavigationTarget => _accessibility.CurrentStructureNavigationTarget;
    internal bool MoveToNextStructure(bool backward, bool headingsOnly) => _accessibility.MoveToNextStructure(backward, headingsOnly);
    internal IReadOnlyList<AccessibleLink> GetAccessibleLinks() => _accessibility.GetAccessibleLinks();
    internal IReadOnlyList<AccessibleComment> GetAccessibleComments() => _accessibility.GetAccessibleComments();

    internal void ActivateLink(PdfLink link) => _pointer.ActivateLink(link);

    internal IReadOnlyList<AccessibleTextItem> GetAccessibleTextItems() => _accessibility.GetAccessibleTextItems();
    internal Rect? GetAccessibleClientBounds(PdfRectangle? contentRect) => _accessibility.GetAccessibleClientBounds(contentRect);
    internal bool IsAccessibleRectOffscreen(Rect clientRect) => _accessibility.IsAccessibleRectOffscreen(clientRect);
    internal IReadOnlyList<AccessibleStructNode> GetAccessibleStructChildren(int parentId) => _accessibility.GetAccessibleStructChildren(parentId);

    public static readonly StyledProperty<bool> IsAnnotationSelectionEnabledProperty =
        AvaloniaProperty.Register<PdfViewerControl, bool>(nameof(IsAnnotationSelectionEnabled));

    /// <summary>Let the mouse select and move annotations. Off by default; the app turns it on.</summary>
    public bool IsAnnotationSelectionEnabled
    {
        get => GetValue(IsAnnotationSelectionEnabledProperty);
        set => SetValue(IsAnnotationSelectionEnabledProperty, value);
    }

    public static readonly StyledProperty<PageAnnotation?> SelectedAnnotationProperty =
        AvaloniaProperty.Register<PdfViewerControl, PageAnnotation?>(
            nameof(SelectedAnnotation), defaultBindingMode: BindingMode.TwoWay);

    /// <summary>The selected annotation, outlined on its page, or null.</summary>
    public PageAnnotation? SelectedAnnotation
    {
        get => GetValue(SelectedAnnotationProperty);
        set => SetValue(SelectedAnnotationProperty, value);
    }

    public static readonly StyledProperty<Point?> ContextMenuPagePointProperty =
        AvaloniaProperty.Register<PdfViewerControl, Point?>(nameof(ContextMenuPagePoint));

    /// <summary>
    /// Where on <see cref="ContextMenuPageNumber"/> the menu was opened, in PDF points from the page's
    /// lower left. Null when no menu is open.
    /// </summary>
    public Point? ContextMenuPagePoint
    {
        get => GetValue(ContextMenuPagePointProperty);
        set => SetValue(ContextMenuPagePointProperty, value);
    }

    public static readonly StyledProperty<ICommand?> AnnotationMovedCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(AnnotationMovedCommand));

    /// <summary>Runs when an annotation other than a note is dragged, with <see cref="AnnotationMovedEventArgs"/> as its parameter.</summary>
    public ICommand? AnnotationMovedCommand
    {
        get => GetValue(AnnotationMovedCommandProperty);
        set => SetValue(AnnotationMovedCommandProperty, value);
    }

    /// <summary>An annotation other than a note was dragged. A locked one too, so the host can say why it stays.</summary>
    public event EventHandler<AnnotationMovedEventArgs>? AnnotationMoved;
    internal Cursor MoveCursor => _annotationSelection.MoveCursor;
    internal Rect? SelectionOutline => _annotationSelection.SelectionOutline;
    internal bool BeginAnnotationDrag(PointerPressedEventArgs e) => _annotationSelection.BeginAnnotationDrag(e);
    internal void SelectAnnotation(int pageNumber, PdfAnnotation annotation) => _annotationSelection.SelectAnnotation(pageNumber, annotation);
    internal void SelectForContextMenu(PointerEventArgs e) => _annotationSelection.SelectForContextMenu(e);
    internal bool ContinueAnnotationDrag(PointerEventArgs e) => _annotationSelection.ContinueAnnotationDrag(e);
    internal bool EndAnnotationDrag(PointerEventArgs e) => _annotationSelection.EndAnnotationDrag(e);
    internal bool HandleAnnotationEscape(Key key) => _annotationSelection.HandleAnnotationEscape(key);
    internal bool IsOverMovableAnnotation(PointerEventArgs e) => _annotationSelection.IsOverMovableAnnotation(e);
    internal void OnSelectedAnnotationChanged(PageAnnotation? before, PageAnnotation? now) => _annotationSelection.OnSelectedAnnotationChanged(before, now);
    internal void RefreshSelectedAnnotation() => _annotationSelection.RefreshSelectedAnnotation();
}
