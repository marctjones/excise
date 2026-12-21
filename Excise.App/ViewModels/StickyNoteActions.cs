using Microsoft.Extensions.Logging;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Encryption;
using ReactiveUI;
using System;
using System.Linq;
using System.Reactive;
using Excise.Avalonia.Controls;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// Sticky notes edited in place: click-to-place, click-to-reopen, the post-it card being typed
/// in (<see cref="StickyNotePopup"/>), moving the card, flushing an open card before a save,
/// and undo and redo of each.
/// </summary>
/// <remarks>
/// Split out of <c>MainWindowViewModel</c> (#2150): the window's view-model keeps forwarding
/// members with the same names, so XAML bindings, the macOS menu and tests are unchanged. This
/// class reaches the window only through <see cref="IAnnotationHost"/>. The modal-prompt sticky
/// note (<c>AddStickyNoteAnnotationAsync</c>) is an ordinary rect annotation and lives with the
/// other authoring commands in <c>AnnotationActions</c>.
/// </remarks>
internal sealed class StickyNoteActions : ViewModelBase, Services.ISaveParticipant
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly AnnotationWorkflowService _annotationWorkflow;
    private readonly ToastService _toastService;
    private readonly EditHistoryService _history;
    private readonly IAnnotationHost _host;

    public StickyNoteActions(
        ILogger logger,
        PdfDocumentService documentService,
        AnnotationWorkflowService annotationWorkflow,
        ToastService toastService,
        EditHistoryService history,
        IAnnotationHost host)
    {
        _logger = logger;
        _documentService = documentService;
        _annotationWorkflow = annotationWorkflow;
        _toastService = toastService;
        _history = history;
        _host = host;

        ClickedCommand = ViewerEventCommand.Create<StickyNoteClickedEventArgs>(
            e => ReopenStickyNote(e.PageNumber, e.Rect));
        PlacementRequestedCommand = ViewerEventCommand.CreateFromTask<StickyNotePlacementRequestedEventArgs>(
            toastService, "Adding the note", e => PlaceStickyNoteAsync(e.PageNumber, e.PdfX, e.PdfY));
        MovedCommand = ViewerEventCommand.CreateFromTask<StickyNoteMovedEventArgs>(
            toastService, "Moving the note", e => MoveStickyNoteAsync(e.PageNumber, e.IconRect, e.NewCardRect));
    }

    // The viewer's sticky-note events, bound in MainWindow.axaml (#2431).
    public ReactiveCommand<StickyNoteClickedEventArgs, Unit> ClickedCommand { get; }
    public ReactiveCommand<StickyNotePlacementRequestedEventArgs, Unit> PlacementRequestedCommand { get; }
    public ReactiveCommand<StickyNoteMovedEventArgs, Unit> MovedCommand { get; }

    internal const string DefaultStickyNoteText = "Review note";

    /// <summary>
    /// #1797: click-to-place (<see cref="PlaceStickyNoteAsync"/>) gives the
    /// note two independent rects — <see cref="PdfAnnotation.TextIconSize"/>
    /// for the note's own /Rect (its true anchor, never moves again) and
    /// this size for the linked /Popup's /Rect (the draggable card everyone
    /// actually reads/edits, §12.5.6.14). ~90pt tall fits roughly two
    /// sentences of wrapped Helvetica at the card-proportional font size
    /// <c>SkiaRenderer.DrawStickyNoteText</c> derives from it, with a "…" cue
    /// (not literal scrolling — the resting card is a flat raster) when there
    /// is more; click the card to read/edit the rest.
    /// </summary>
    internal const double DefaultStickyNoteCardWidth = 220.0;
    internal const double DefaultStickyNoteCardHeight = 90.0;

    // ── Interactive sticky-note popup (#1788) ───────────────────────────────
    //
    // Click-to-place / click-to-reopen, alongside (not instead of)
    // the modal-prompt AddStickyNoteAnnotationAsync. See
    // Excise.App/Views/StickyNotePopupView.axaml for the bound UI and
    // Excise.Avalonia/Controls/PdfViewerControl.Interaction.cs for the
    // canvas-click wiring that reaches these methods.

    private StickyNotePopupViewModel? _stickyNotePopup;

    /// <summary>
    /// The currently-open popup, or null the rest of the time. Bound by
    /// MainWindow's StickyNotePopupView host; the view collapses to nothing
    /// while this is null.
    /// </summary>
    public StickyNotePopupViewModel? StickyNotePopup
    {
        get => _stickyNotePopup;
        private set => this.RaiseAndSetIfChanged(ref _stickyNotePopup, value);
    }

    /// <summary>
    /// Click-to-place (#1788): the sticky-note tool places an icon exactly at
    /// the clicked point — reached from <c>PdfViewerControl.StickyNotePlacementRequested</c>,
    /// which only fires while the sticky-note tool is armed. Creates a
    /// REAL annotation immediately (with <see cref="DefaultStickyNoteText"/>,
    /// selected-for-overwrite by the view) rather than deferring creation
    /// until the popup commits — Core rejects an empty /Contents outright, so
    /// there is no "pending, not yet a real annotation" state to model.  This
    /// is undo-tracked exactly like the modal-prompt path; the popup's
    /// own later edits are not (see CommitStickyNotePopupAsync).
    /// </summary>
    public async Task PlaceStickyNoteAsync(int pageNumber, double pdfX, double pdfY)
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding/modifying annotations. The sticky-note tool
        // already checked this on entry, but the flag could arm before a
        // document loaded or permissions could be re-evaluated; re-check here
        // for the same reason every other Add* method in this file does.
        if (!_host.EnsureDocumentPermission(DocumentAction.Annotate, "Adding a sticky note"))
        {
            return;
        }

        // #1797: the click sets TWO independent rects — a small icon-sized
        // /Rect (the note's TRUE anchor location; never moves again after
        // this) and a separate, bigger /Popup /Rect (the draggable card
        // everyone actually reads/edits). Both start at the same top-left
        // corner (screenY down = pdfY down from the click) so the card
        // visually "is" the note until the user drags it elsewhere — then
        // clamped so neither hangs off a page edge.
        var document = _documentService.GetCurrentDocument();
        var page = document != null && pageNumber >= 1 && pageNumber <= document.PageCount
            ? document.GetPage(pageNumber)
            : null;

        var rawIconRect = new PdfRectangle(
            pdfX, pdfY - PdfAnnotation.TextIconSize, pdfX + PdfAnnotation.TextIconSize, pdfY);
        var iconRect = page != null ? ClampRectToPage(rawIconRect, page) : rawIconRect;

        var rawCardRect = new PdfRectangle(
            pdfX, pdfY - DefaultStickyNoteCardHeight, pdfX + DefaultStickyNoteCardWidth, pdfY);
        var cardRect = page != null ? ClampRectToPage(rawCardRect, page) : rawCardRect;

        try
        {
            var request = new AnnotationRectRequest(
                AnnotationRectKind.TextNote, pageNumber, iconRect, DefaultStickyNoteText,
                Open: true, PopupRect: cardRect);
            var result = _annotationWorkflow.AddRect(request);
            _host.MarkAnnotationEdited();
            _toastService.ShowSuccess(result.SuccessMessage);
            _host.RecordAnnotationAdd(
                result.HistoryDescription,
                result.Request.PageNumber,
                result.Annotation,
                () => _annotationWorkflow.ReplayRect(result.Request));

            OpenStickyNotePopup(
                pageNumber, result.Annotation.Rect, result.Annotation.PopupRect ?? cardRect,
                result.Annotation.Contents ?? DefaultStickyNoteText);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error placing sticky-note annotation");
            _toastService.ShowError("Failed to add sticky note", ex.Message);
        }
#pragma warning restore CA1031

        // One-shot placement: a reasonable default matching how the shape/path
        // tools do NOT auto-disarm, but a note is placed once per click and
        // immediately wants typing, not a second placement.
        _host.DisarmStickyNoteTool();
    }

    /// <summary>
    /// Click-to-reopen (#1788): the user clicked an EXISTING /Text
    /// annotation's icon — reached from <c>PdfViewerControl.StickyNoteClicked</c>,
    /// which fires in every interaction mode. <paramref name="rect"/> is the
    /// clicked note's own /Rect (from the VIEWER document); the current text
    /// is re-read from that same document rather than trusting a value handed
    /// across the control boundary.
    /// </summary>
    public void ReopenStickyNote(int pageNumber, PdfRectangle rect)
    {
        if (!_documentService.IsDocumentLoaded || _host.PdfCoreDocument == null)
            return;
        if (pageNumber < 1 || pageNumber > _host.PdfCoreDocument.PageCount)
            return;

        var annotation = _host.PdfCoreDocument.GetPage(pageNumber).GetAnnotations()
            .FirstOrDefault(a => a.Subtype == PdfAnnotationSubtype.Text && a.Rect.Equals(rect));
        if (annotation == null)
            return;

        // #1797: reopen at wherever the CARD currently is (its /Popup /Rect —
        // which may have been dragged away from the anchor), not back at the
        // tiny icon rect.
        OpenStickyNotePopup(
            pageNumber, annotation.Rect, annotation.PopupRect ?? annotation.Rect,
            annotation.Contents ?? string.Empty);
    }

    /// <param name="rect">The note's own /Rect — its identity for <see cref="CommitStickyNotePopupAsync"/>'s rect-match. Never displayed directly.</param>
    /// <param name="displayRect">
    /// Where/how big the editing card appears on screen (#1797) — the linked
    /// /Popup's own /Rect, independent of <paramref name="rect"/>.
    /// </param>
    private void OpenStickyNotePopup(int pageNumber, PdfRectangle rect, PdfRectangle displayRect, string initialText)
    {
        StickyNotePopup = new StickyNotePopupViewModel(
            pageNumber, rect, displayRect, initialText,
            onCommit: text => CommitStickyNotePopupAsync(pageNumber, rect, text));
    }

    /// <summary>
    /// The only mutation an open popup ever causes: ONE update on collapse
    /// (click-away), never per keystroke. Blank text falls back to
    /// <see cref="DefaultStickyNoteText"/> rather than leaving an empty
    /// /Contents, which Core rejects outright — a reasonable default so
    /// clearing the box and clicking away cannot throw.
    /// </summary>
    private async Task CommitStickyNotePopupAsync(int pageNumber, PdfRectangle rect, string text)
    {
        StickyNotePopup = null;
        var trimmed = string.IsNullOrWhiteSpace(text) ? DefaultStickyNoteText : text.Trim();

        try
        {
            // #1810: read what the note held before, so the edit can be undone. Clicking away
            // without changing the text is not an edit and must not add an undo entry.
            var before = _annotationWorkflow.GetTextNoteState(pageNumber, rect);
            _annotationWorkflow.UpdateTextNote(pageNumber, rect, trimmed, open: false);
            _host.MarkAnnotationEdited();
            if (before is { } prior && !string.Equals(prior.Contents, trimmed, StringComparison.Ordinal))
            {
                _history.Push("Edit sticky note",
                    () => ApplyStickyNoteTextAsync(pageNumber, rect, prior.Contents, prior.Open, dirtyDelta: -1),
                    () => ApplyStickyNoteTextAsync(pageNumber, rect, trimmed, false, dirtyDelta: +1));
            }
            await _host.RefreshAfterDocumentMutationAsync();
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating sticky-note annotation");
            _toastService.ShowError("Failed to update sticky note", ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Drag-to-move (#1794, retargeted by #1797): <c>PdfViewerControl</c>
    /// raises <c>StickyNoteMoved</c> when a press-and-drag on an existing,
    /// NOT-currently-editing note's CARD exceeds its click/drag threshold —
    /// see that control's <c>OnInteractionLayerPointerReleased</c> for the
    /// disambiguation. This moves only the linked <c>/Popup</c>'s <c>/Rect</c>
    /// — the note's own <paramref name="iconRect"/> (its true anchor
    /// location, §12.5.6.14) never changes. Same "no separate viewer mirror
    /// write, caller resyncs" shape as <see cref="CommitStickyNotePopupAsync"/>,
    /// and same "not undo-tracked" precedent: a move is a light in-place
    /// edit, not a structural add.
    /// </summary>
    /// <param name="iconRect">The note's own /Rect — the identity used to find it, unaffected by the move.</param>
    /// <param name="newPopupRect">The card's new position/size.</param>
    public async Task MoveStickyNoteAsync(int pageNumber, PdfRectangle iconRect, PdfRectangle newPopupRect)
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding/modifying annotations.
        if (!_host.EnsureDocumentPermission(DocumentAction.Annotate, "Moving a sticky note"))
        {
            return;
        }

        try
        {
            var before = _annotationWorkflow.GetTextNoteState(pageNumber, iconRect);
            _annotationWorkflow.MoveTextNotePopup(pageNumber, iconRect, newPopupRect);
            _host.MarkAnnotationEdited();
            // #1810: undo puts the CARD back where it was (the note's own /Rect never moves).
            if (before?.PopupRect is { } oldPopupRect)
            {
                _history.Push("Move sticky note",
                    () => ApplyStickyNoteMoveAsync(pageNumber, iconRect, oldPopupRect, dirtyDelta: -1),
                    () => ApplyStickyNoteMoveAsync(pageNumber, iconRect, newPopupRect, dirtyDelta: +1));
            }
            await _host.RefreshAfterDocumentMutationAsync();
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error moving sticky-note annotation");
            _toastService.ShowError("Failed to move sticky note", ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Fire-and-forget wrapper for click-away dismissal: MainWindow's
    /// light-dismiss handler (any press on the document area while a popup is
    /// open) calls this synchronously and lets the same press continue on to
    /// whatever it would otherwise hit — see the handler's own comment for why
    /// that ordering lets one click both dismiss and open a different note.
    /// </summary>
    public void CommitOpenStickyNotePopup()
    {
        var popup = StickyNotePopup;
        if (popup == null)
            return;
        _ = CommitStickyNotePopupAsync(popup.PageNumber, popup.Rect, popup.Text);
    }

    /// <summary>
    /// Flush a still-open popup's typed text into the SAVE document before
    /// Save writes it out, with /Open left true — so "a note left open
    /// persists as open" (#1788) holds even when the user saves without first
    /// clicking away. Synchronous and save-document-only: the subsequent save
    /// path already reloads the viewer, so there is nothing else to refresh
    /// here. Called through <see cref="Services.DocumentSaver"/> (#2381), and before a redacted copy.
    /// </summary>
    /// <returns>Whether a popup was open, so the document may differ from the pages drawn (#1876).</returns>
    bool Services.ISaveParticipant.PrepareForSave(PdfDocument document) => FlushOpenStickyNotePopupBeforeSave();

    void Services.ISaveParticipant.SaveCommitted() { }

    /// <summary>The flushed text is an ordinary annotation edit: it stays in the document, unsaved.</summary>
    bool Services.ISaveParticipant.SaveFailed() => false;

    public bool FlushOpenStickyNotePopupBeforeSave()
    {
        var popup = StickyNotePopup;
        if (popup == null)
            return false;

        try
        {
            var text = string.IsNullOrWhiteSpace(popup.Text) ? DefaultStickyNoteText : popup.Text.Trim();
            _annotationWorkflow.UpdateTextNote(popup.PageNumber, popup.Rect, text, open: true);
            _host.MarkAnnotationEdited();
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogError(ex, "Error flushing open sticky-note popup before save");
        }
        return true;
    }

    /// <summary>Undo/redo of a sticky-note text edit. Goes straight to the workflow, never the recording path.</summary>
    private async Task ApplyStickyNoteTextAsync(int pageNumber, PdfRectangle rect, string contents, bool open, int dirtyDelta)
    {
        _annotationWorkflow.UpdateTextNote(pageNumber, rect, contents, open);
        _host.AdjustAnnotationBookkeeping(dirtyDelta);
        await _host.RefreshAfterDocumentMutationAsync();
    }

    /// <summary>Undo/redo of a sticky-note card move.</summary>
    private async Task ApplyStickyNoteMoveAsync(int pageNumber, PdfRectangle iconRect, PdfRectangle popupRect, int dirtyDelta)
    {
        _annotationWorkflow.MoveTextNotePopup(pageNumber, iconRect, popupRect);
        _host.AdjustAnnotationBookkeeping(dirtyDelta);
        await _host.RefreshAfterDocumentMutationAsync();
    }

    /// <summary>
    /// Keep a note's rect inside its page's /MediaBox by translating it (never
    /// resizing) — used both for a freshly-placed note near a page edge and
    /// for a drag-to-move landing point (#1794). A note wider/taller than the
    /// page itself is left overflowing rather than shrunk: resizing on
    /// placement would be a surprising, unrequested change to a size the user
    /// (or the default) chose.
    /// </summary>
    internal static PdfRectangle ClampRectToPage(PdfRectangle rect, PdfPage page)
    {
        var box = page.MediaBox.Normalize();
        var width = rect.Right - rect.Left;
        var height = rect.Top - rect.Bottom;

        var left = Math.Clamp(rect.Left, box.Left, Math.Max(box.Left, box.Right - width));
        var bottom = Math.Clamp(rect.Bottom, box.Bottom, Math.Max(box.Bottom, box.Top - height));

        return new PdfRectangle(left, bottom, left + width, bottom + height);
    }
}
