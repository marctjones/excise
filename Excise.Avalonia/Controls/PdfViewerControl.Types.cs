using System;
using System.Collections.Generic;
using Avalonia;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Event arguments for redaction drawn event. <see cref="PageArea"/> is bound
/// to its page and coordinate space, so a listener never has to guess a scale.
/// </summary>
public class RedactionDrawnEventArgs : EventArgs
{
    public PdfPageRect PageArea { get; }

    public RedactionDrawnEventArgs(PdfPageRect pageArea) { PageArea = pageArea; }
}

/// <summary>A selection's text with its bold, italic, fonts, sizes, paragraphs, lists, tables and web links (#2621).</summary>
/// <param name="Html">A whole HTML document.</param>
/// <param name="Rtf">The same text as RTF, in ASCII.</param>
/// <param name="Text">
/// The same text without formatting, for apps that take only that: one line for each paragraph and
/// list item, and tabs between table cells.
/// </param>
public sealed record FormattedSelection(string Html, string Rtf, string Text);

/// <summary>
/// Event arguments for text selected event.
/// </summary>
public class TextSelectedEventArgs : EventArgs
{
    /// <summary>Joined text of the selected letter run, in reading order.</summary>
    public string Text { get; }
    /// <summary>
    /// Bounding box of the selection, bound to its page and coordinate space —
    /// single-page viewer DIPs or continuous page-local DIPs, each with its own
    /// scale. Null when the selection spans pages or is empty. A bare Rect could
    /// not be converted: it means different points in the two view modes, and a
    /// listener that guessed placed markup off the text (#1796).
    /// </summary>
    public PdfPageRect? PageArea { get; }

    /// <summary>
    /// One rectangle per line run of the selected glyphs, in the page's content points
    /// (PDF user space). Empty when the selection spans pages or is empty. Text markup
    /// writes one quad per entry, so a multi-line selection does not paint the gap between
    /// its lines (#2009).
    /// </summary>
    public IReadOnlyList<PdfRectangle> LineRectangles { get; }

    /// <summary>
    /// Makes the formatted version of <see cref="Text"/>. Called only when the text is copied or
    /// dragged, because it reads the pages again.
    /// </summary>
    public Func<FormattedSelection>? Format { get; init; }

    public TextSelectedEventArgs(string text, PdfPageRect? pageArea)
        : this(text, pageArea, Array.Empty<PdfRectangle>())
    {
    }

    public TextSelectedEventArgs(string text, PdfPageRect? pageArea, IReadOnlyList<PdfRectangle> lineRectangles)
    {
        Text = text;
        PageArea = pageArea;
        LineRectangles = lineRectangles ?? Array.Empty<PdfRectangle>();
    }
}

/// <summary>
/// Event arguments for an internal-document link click. Carries the
/// 1-based page number of the destination.
/// </summary>
public class LinkClickedEventArgs : EventArgs
{
    public int PageNumber { get; }
    public LinkClickedEventArgs(int pageNumber) { PageNumber = pageNumber; }
}

/// <summary>Event arguments for an external (http/https/mailto) link click (#625).</summary>
public class ExternalLinkClickedEventArgs : EventArgs
{
    public string Uri { get; }
    public ExternalLinkClickedEventArgs(string uri) { Uri = uri; }
}

/// <summary>
/// Event arguments for a click on a link excise refuses to run (#625) —
/// /Launch, /GoToE, /GoToR, or a URI action with a disallowed scheme.
/// </summary>
public class DangerousLinkClickedEventArgs : EventArgs
{
    /// <summary>What was refused, e.g. "Launch", "GoToE", "URI:file".</summary>
    public string ActionType { get; }
    public DangerousLinkClickedEventArgs(string actionType) { ActionType = actionType; }
}

/// <summary>
/// Event arguments for pointer hover over a link (#625). <see cref="DisplayText"/>
/// is null when the pointer has moved off the link.
/// </summary>
/// <summary>
/// Payload for <c>AnnotationHovered</c> (#1074): a one-line description of the
/// annotation under the pointer, or null when the pointer leaves it.
///
/// <para>A string rather than the annotation itself, on purpose. The viewer
/// control is reusable and the host decides how to present it; handing out a
/// live <c>PdfAnnotation</c> would invite hosts to reach back into the document
/// model from a hover handler.</para>
/// </summary>
public class AnnotationHoveredEventArgs : EventArgs
{
    /// <summary>Description to display, or null when no annotation is hovered.</summary>
    public string? DisplayText { get; }

    public AnnotationHoveredEventArgs(string? displayText) { DisplayText = displayText; }
}

/// <summary>
/// Payload for <c>StickyNoteHovered</c> (#2455): the pointer moved onto a note's icon
/// (<see cref="IconRect"/> is the note's own /Rect) or off it (null), so a host can open the
/// note on hover when the user asks for that.
/// </summary>
public class StickyNoteHoveredEventArgs : EventArgs
{
    public int PageNumber { get; }
    public PdfRectangle? IconRect { get; }
    public StickyNoteHoveredEventArgs(int pageNumber, PdfRectangle? iconRect)
    {
        PageNumber = pageNumber;
        IconRect = iconRect;
    }
}

public class LinkHoveredEventArgs : EventArgs
{
    public string? DisplayText { get; }
    public LinkHoveredEventArgs(string? displayText) { DisplayText = displayText; }
}

/// <summary>
/// Payload for <c>StickyNoteClicked</c> (#1788): the user clicked an EXISTING
/// /Text annotation's icon, ambient in any interaction mode — like a link
/// click. Carries the page and the note's own /Rect, not the live
/// <c>PdfAnnotation</c>, for the same reason <see cref="FormFieldRectDrawnEventArgs"/>
/// does not: the host re-reads its own document model rather than being
/// handed a reference into the control's.
/// </summary>
public class StickyNoteClickedEventArgs : EventArgs
{
    public int PageNumber { get; }
    public PdfRectangle Rect { get; }
    public StickyNoteClickedEventArgs(int pageNumber, PdfRectangle rect)
    {
        PageNumber = pageNumber;
        Rect = rect;
    }
}

/// <summary>
/// Payload for <c>StickyNotePlacementRequested</c> (#1788): the sticky-note
/// tool is active (<see cref="InteractionMode.StickyNote"/>) and the user
/// clicked an empty page point. <see cref="PdfX"/>/<see cref="PdfY"/> are
/// content-space PDF points (bottom-left origin) — already converted through
/// <c>PdfCoordinateMapper</c>, the one boundary crossing this control makes.
/// </summary>
public class StickyNotePlacementRequestedEventArgs : EventArgs
{
    public int PageNumber { get; }
    public double PdfX { get; }
    public double PdfY { get; }
    public StickyNotePlacementRequestedEventArgs(int pageNumber, double pdfX, double pdfY)
    {
        PageNumber = pageNumber;
        PdfX = pdfX;
        PdfY = pdfY;
    }
}

/// <summary>
/// Payload for <c>StickyNoteMoved</c> (#1794): a press-and-drag on an
/// existing note's icon, NOT currently editing, past the click/drag threshold —
/// ambient, like <see cref="StickyNoteClickedEventArgs"/>, and fired instead
/// of <c>StickyNoteClicked</c> for the SAME gesture when the pointer moved
/// past the threshold before release. Both rects are PDF content-space,
/// bottom-left origin — the one coordinate boundary this control crosses.
/// </summary>
public class StickyNoteMovedEventArgs : EventArgs
{
    public int PageNumber { get; }
    /// <summary>The note's own /Rect — its identity, unaffected by the move (#1797).</summary>
    public PdfRectangle IconRect { get; }
    /// <summary>The card's (linked /Popup's) new /Rect.</summary>
    public PdfRectangle NewCardRect { get; }
    /// <summary>The note's own new /Rect: dragging the icon moves the note, and its card with it (#2455).</summary>
    public PdfRectangle NewIconRect { get; }
    public StickyNoteMovedEventArgs(int pageNumber, PdfRectangle iconRect, PdfRectangle newCardRect)
        : this(pageNumber, iconRect, iconRect, newCardRect)
    {
    }
    public StickyNoteMovedEventArgs(int pageNumber, PdfRectangle iconRect, PdfRectangle newIconRect, PdfRectangle newCardRect)
    {
        PageNumber = pageNumber;
        IconRect = iconRect;
        NewIconRect = newIconRect;
        NewCardRect = newCardRect;
    }
}

/// <summary>
/// Event arguments for the user finishing a drag-rect in FormAuthoring
/// mode. The rect is in PDF points, bottom-left origin.
/// </summary>
public class FormFieldRectDrawnEventArgs : EventArgs
{
    public PdfRectangle Rect { get; }
    public int PageNumber { get; }
    public FormFieldRectDrawnEventArgs(PdfRectangle rect, int pageNumber)
    {
        Rect = rect;
        PageNumber = pageNumber;
    }
}

/// <summary>
/// Event arguments for a finished drag-rect in <see cref="InteractionMode.ShapeAnnotation"/>
/// mode. Same shape as <see cref="FormFieldRectDrawnEventArgs"/> — the rect is
/// in PDF points, bottom-left origin — because it is the same gesture; only
/// what the host does with the rect differs.
/// </summary>
public class ShapeAnnotationRectDrawnEventArgs : EventArgs
{
    public PdfRectangle Rect { get; }
    public int PageNumber { get; }
    public ShapeAnnotationRectDrawnEventArgs(PdfRectangle rect, int pageNumber)
    {
        Rect = rect;
        PageNumber = pageNumber;
    }
}

/// <summary>
/// Event arguments for a finished drag-rect in <see cref="InteractionMode.Crop"/>
/// mode: the part of the page to keep, in PDF points, bottom-left origin.
/// </summary>
public class CropRectDrawnEventArgs : EventArgs
{
    public PdfRectangle Rect { get; }
    public int PageNumber { get; }
    public CropRectDrawnEventArgs(PdfRectangle rect, int pageNumber)
    {
        Rect = rect;
        PageNumber = pageNumber;
    }
}

/// <summary>
/// Event arguments for a finished free-form drawing gesture in
/// <see cref="InteractionMode.PathAnnotation"/> mode.
///
/// Carries STROKES — a list of point lists — rather than a single path,
/// because that is the shape `/InkList` needs and it degenerates cleanly to
/// the one-stroke case a Line, Polygon or PolyLine wants (#934 rows E and F).
/// Getting this shape right now is why those rows are wiring rather than a
/// second capture mode.
///
/// Points are in PDF content-stream coordinates, bottom-left origin, already
/// through the same rotation- and zoom-aware mapper the redaction and
/// form-authoring drags use.
/// </summary>
public class AnnotationPathDrawnEventArgs : EventArgs
{
    public IReadOnlyList<IReadOnlyList<(double X, double Y)>> Strokes { get; }
    public int PageNumber { get; }

    public AnnotationPathDrawnEventArgs(
        IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes, int pageNumber)
    {
        Strokes = strokes;
        PageNumber = pageNumber;
    }
}

/// <summary>
/// Event arguments for an AcroForm field edit. The control has already
/// mutated <see cref="PdfField.SetValue"/>; carries the field itself and the
/// new value (null if cleared). The field, not its name, identifies the edit:
/// a field with no name and two fields sharing one are told apart only by
/// their dictionaries (#1865).
/// </summary>
public class FormFieldEditedEventArgs : EventArgs
{
    public PdfField Field { get; }
    public string? NewValue { get; }
    public int PageNumber { get; }

    /// <summary>The value the field held before this edit (null if it was empty); what Undo restores.</summary>
    public string? OldValue { get; }

    public FormFieldEditedEventArgs(PdfField field, string? newValue, int pageNumber, string? oldValue)
    {
        Field = field;
        NewValue = newValue;
        PageNumber = pageNumber;
        OldValue = oldValue;
    }
}

/// <summary>
/// Event arguments for an AcroForm field edit the field REFUSED (#1671): the
/// value was NOT stored. <see cref="Message"/> names the characters and says
/// why, so the host can show it — the edit must never fail silently.
/// </summary>
public class FormFieldEditRejectedEventArgs : EventArgs
{
    public string FieldName { get; }
    public string Message { get; }
    public FormFieldEditRejectedEventArgs(string fieldName, string message)
    {
        FieldName = fieldName;
        Message = message;
    }
}

public class TypewriterTextCreatedEventArgs : EventArgs
{
    public PdfRectangle Rect { get; }
    public int PageNumber { get; }

    public TypewriterTextCreatedEventArgs(PdfRectangle rect, int pageNumber)
    {
        Rect = rect;
        PageNumber = pageNumber;
    }
}

public class TypewriterTextEditedEventArgs : EventArgs
{
    public Guid OperationId { get; }
    public string Text { get; }
    public int PageNumber { get; }

    public TypewriterTextEditedEventArgs(Guid operationId, string text, int pageNumber)
    {
        OperationId = operationId;
        Text = text;
        PageNumber = pageNumber;
    }
}

public class TypewriterTextBoundsChangedEventArgs : EventArgs
{
    public Guid OperationId { get; }
    public PdfRectangle Rect { get; }
    public int PageNumber { get; }

    public TypewriterTextBoundsChangedEventArgs(Guid operationId, PdfRectangle rect, int pageNumber)
    {
        OperationId = operationId;
        Rect = rect;
        PageNumber = pageNumber;
    }
}

public class TypewriterTextDeletedEventArgs : EventArgs
{
    public Guid OperationId { get; }
    public int PageNumber { get; }

    public TypewriterTextDeletedEventArgs(Guid operationId, int pageNumber)
    {
        OperationId = operationId;
        PageNumber = pageNumber;
    }
}

/// <summary>
/// Event arguments for page changed event.
/// </summary>
public class PageChangedEventArgs : EventArgs
{
    public int PageNumber { get; }

    public PageChangedEventArgs(int pageNumber)
    {
        PageNumber = pageNumber;
    }
}

/// <summary>
/// How the viewer lays out pages. <see cref="SinglePage"/> shows one page with
/// full editing; <see cref="Continuous"/> is a render-virtualized scrolling
/// reading view of all pages with no editing.
/// </summary>
public enum PdfViewMode
{
    /// <summary>One page at a time, with all editing interactions (the default).</summary>
    SinglePage,

    /// <summary>Scrollable all-pages reading view, render-virtualized, no editing.</summary>
    Continuous,
}

/// <summary>
/// How the continuous view arranges pages across (#2313). The single-page view always
/// shows one page.
/// </summary>
public enum PdfPageSpread
{
    /// <summary>One page per row (the default).</summary>
    Single,

    /// <summary>Two pages side by side: 1|2, 3|4, ...</summary>
    TwoPages,

    /// <summary>Two pages side by side with the first page alone on the right, as a book's cover: 1, 2|3, 4|5, ...</summary>
    TwoPagesWithCover,
}

/// <summary>
/// How <see cref="InteractionMode.PathAnnotation"/> collects its points.
///
/// The capture, the coordinate conversion and the event are shared; only the
/// TERMINATION RULE differs between an ink stroke, a line and a polygon. This
/// enum is that rule, which is why those are three annotations and one mode.
/// </summary>
public enum PathCaptureKind
{
    /// <summary>Pointer-down, sample while moving, pointer-up ends the stroke. Ink.</summary>
    Freehand,

    /// <summary>Pointer-down and pointer-up are the only two points. Line and Arrow.</summary>
    Segment,

    /// <summary>
    /// Each click plants a vertex; the gesture ends on an EXPLICIT finish
    /// (double-click or Enter), not on pointer-up. Polygon and PolyLine.
    ///
    /// This is the one capture kind that spans multiple clicks, which is why
    /// its vertex list is separate from the drag state and is NOT cleared on
    /// pointer-press — the second click must not erase the first.
    /// </summary>
    Vertices,
}

/// <summary>
/// Interaction modes for the PDF viewer.
/// </summary>
public enum InteractionMode
{
    /// <summary>
    /// No interaction (view only).
    /// </summary>
    None,

    /// <summary>
    /// Draw redaction rectangles.
    /// </summary>
    Redaction,

    /// <summary>
    /// Select text areas.
    /// </summary>
    TextSelection,

    /// <summary>
    /// Drag to define a new AcroForm field rect. The host listens for
    /// <see cref="PdfViewerControl.FormFieldRectDrawn"/> and materialises
    /// a field of the user-selected type.
    /// </summary>
    FormAuthoring,

    /// <summary>
    /// Click or drag to place editable text that can be flattened into page
    /// content.
    /// </summary>
    Typewriter,

    /// <summary>
    /// Draw a free-form path that becomes an annotation. The host listens for
    /// <see cref="PdfViewerControl.AnnotationPathDrawn"/>.
    ///
    /// Named for the PATH, not for Ink specifically: the same capture and the
    /// same event serve the segment gesture Line/Arrow needs and the vertex
    /// gesture Polygon/PolyLine needs (#934 E, F). Only the termination rule
    /// differs, so those rows add a gesture kind here rather than a mode.
    /// </summary>
    PathAnnotation,

    /// <summary>
    /// Click a page point to place a sticky note there (#1788). Unlike the
    /// other editing modes this is a CLICK, not a drag — the host listens for
    /// <see cref="PdfViewerControl.StickyNotePlacementRequested"/>. An
    /// existing note's icon is clickable in every mode via
    /// <see cref="PdfViewerControl.StickyNoteClicked"/>, ambient like a link.
    /// </summary>
    StickyNote,

    /// <summary>
    /// Drag a rectangle that becomes a Square, Circle, FreeText box, Stamp or
    /// Image Stamp annotation directly — which one is the host's own current
    /// selection, not anything this control tracks. The host listens for
    /// <see cref="PdfViewerControl.ShapeAnnotationRectDrawn"/>.
    ///
    /// Exists because these five annotation types used to have NO drawing
    /// mode of their own: their Add*FromDrag commands read a rect staged by
    /// <see cref="InteractionMode.Redaction"/>'s OWN drag gesture, which only
    /// a genuinely-enabled Redaction Mode can produce — and doing so ALSO
    /// marks that area as a pending redaction as a side effect, then clears
    /// the rect it just staged. There was no gesture that left a shape
    /// annotation both reachable and safe. This mode gives them the same
    /// direct one-drag-places-it path <see cref="FormAuthoring"/> and
    /// <see cref="PathAnnotation"/> already have.
    /// </summary>
    ShapeAnnotation,

    /// <summary>
    /// Drag a rectangle over the part of the page to keep; the rest is dimmed
    /// while dragging. The host listens for <see cref="PdfViewerControl.CropRectDrawn"/>.
    /// </summary>
    Crop,
}

/// <summary>
/// How much of its bitmap caches <see cref="PdfViewerControl.TrimCaches"/>
/// releases (#1478). Each level includes everything the levels below it drop.
/// </summary>
public enum PdfViewerCacheTrimLevel
{
    /// <summary>
    /// The app is in the background or idle. Drops the continuous view's
    /// render-ahead tiles (#1564) and scroll-back tiles (every tile outside the
    /// current bands) and every single-page bitmap except the one on screen,
    /// render-ahead pages included. Render-ahead is not restarted until the
    /// reader moves. What is visible stays
    /// cached, so returning to the window costs nothing; scrolling back to a
    /// dropped band re-renders it.
    /// </summary>
    Background = 0,

    /// <summary>
    /// The OS reports memory pressure. Inside the viewer this drops exactly
    /// what <see cref="Background"/> does: the viewer owns no other cache that
    /// can be released without re-rendering what is on screen.
    /// </summary>
    Warn = 1,

    /// <summary>
    /// The OS reports critical memory pressure. Also releases the composites
    /// of pages whose band no longer intersects the viewport and every
    /// remaining tile, including those baked into the visible composites, so
    /// the next scroll step re-renders its band. A render can cost seconds on
    /// a heavy page (Altona p1 ~3.8 s), which is why this is its own level.
    /// </summary>
    Critical = 2,
}

/// <summary>
/// Immutable diagnostic snapshot of the viewer's active viewport.
/// </summary>
/// <remarks>
/// This deliberately carries values rather than the underlying
/// <see cref="ScrollViewer"/>. Hosts and automation can observe scroll state
/// without depending on the viewer's XAML template or taking ownership of its
/// controls.
/// </remarks>
public readonly struct PdfViewerViewportDiagnostics
{
    /// <summary>Create a viewport diagnostic snapshot.</summary>
    public PdfViewerViewportDiagnostics(
        PdfViewMode viewMode,
        Size extent,
        Size viewport,
        Vector offset,
        bool isAvailable)
    {
        ViewMode = viewMode;
        Extent = extent;
        Viewport = viewport;
        Offset = offset;
        IsAvailable = isAvailable;
    }

    /// <summary>The view mode whose active viewport was sampled.</summary>
    public PdfViewMode ViewMode { get; }

    /// <summary>Total laid-out content size in DIPs.</summary>
    public Size Extent { get; }

    /// <summary>Visible viewport size in DIPs.</summary>
    public Size Viewport { get; }

    /// <summary>Current viewport offset in DIPs.</summary>
    public Vector Offset { get; }

    /// <summary>Whether the active viewport is initialized and available.</summary>
    public bool IsAvailable { get; }
}

/// <summary>
/// Immutable diagnostic snapshot of the two interactive render caches owned by
/// <see cref="PdfViewerControl"/>. Thumbnail and image-export lifetimes are
/// intentionally absent because they belong to their App workflows.
/// </summary>
public readonly struct PdfViewerRenderDiagnostics
{
    /// <summary>Create a render-cache diagnostic snapshot.</summary>
    public PdfViewerRenderDiagnostics(
        PdfViewMode viewMode,
        int singlePageEntryCount,
        int singlePageCapacity,
        long singlePageHits,
        long singlePageMisses,
        long singlePageCacheResidentBytes,
        long singlePageByteBudget,
        int continuousEntryCount,
        long continuousResidentBytes,
        long continuousByteBudget,
        int continuousHits,
        int continuousInFlightCount)
    {
        ViewMode = viewMode;
        SinglePageEntryCount = singlePageEntryCount;
        SinglePageCapacity = singlePageCapacity;
        SinglePageHits = singlePageHits;
        SinglePageMisses = singlePageMisses;
        SinglePageCacheResidentBytes = singlePageCacheResidentBytes;
        SinglePageByteBudget = singlePageByteBudget;
        ContinuousEntryCount = continuousEntryCount;
        ContinuousResidentBytes = continuousResidentBytes;
        ContinuousByteBudget = continuousByteBudget;
        ContinuousHits = continuousHits;
        ContinuousInFlightCount = continuousInFlightCount;
    }

    /// <summary>View mode active when the caches were sampled.</summary>
    public PdfViewMode ViewMode { get; }

    /// <summary>Single-page bitmaps currently retained by its LRU.</summary>
    public int SinglePageEntryCount { get; }

    /// <summary>Maximum number of bitmaps in the single-page LRU.</summary>
    public int SinglePageCapacity { get; }

    /// <summary>Single-page LRU hits since this viewer was constructed.</summary>
    public long SinglePageHits { get; }

    /// <summary>Single-page LRU misses since this viewer was constructed.</summary>
    public long SinglePageMisses { get; }

    /// <summary>
    /// Estimated resident bytes retained by the single-page LRU (#1925). Added because a
    /// reader that only tracked <see cref="ContinuousResidentBytes"/> materially undercounted
    /// memory in single-page view, where this cache is the dominant live holder.
    /// </summary>
    public long SinglePageCacheResidentBytes { get; }

    /// <summary>Single-page LRU byte budget (#1614), the bound next to <see cref="SinglePageCapacity"/>.</summary>
    public long SinglePageByteBudget { get; }

    /// <summary>Continuous-view tiles currently retained by its LRU.</summary>
    public int ContinuousEntryCount { get; }

    /// <summary>Estimated resident bytes retained by continuous-view tiles.</summary>
    public long ContinuousResidentBytes { get; }

    /// <summary>Continuous-view tile-cache byte budget.</summary>
    public long ContinuousByteBudget { get; }

    /// <summary>Continuous tile-cache hits since this viewer was constructed.</summary>
    public int ContinuousHits { get; }

    /// <summary>Continuous tile renders currently in flight.</summary>
    public int ContinuousInFlightCount { get; }
}

/// <summary>Payload for <c>AnnotationLockToggleRequested</c> (#2508): the annotation whose lock badge was clicked.</summary>
public class AnnotationLockToggleRequestedEventArgs : EventArgs
{
    public int PageNumber { get; }
    public PdfAnnotation Annotation { get; }
    public AnnotationLockToggleRequestedEventArgs(int pageNumber, PdfAnnotation annotation)
    {
        PageNumber = pageNumber;
        Annotation = annotation;
    }
}
