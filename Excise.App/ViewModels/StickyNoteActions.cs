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
/// class reaches the rest of the app only through <see cref="IAnnotationHost"/>. A note on the text
/// selection opens the same card (#2455); only the automation path, which passes its text,
/// adds a note directly (<c>AnnotationActions.AddStickyNoteAnnotationAsync</c>).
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
        HoveredCommand = ViewerEventCommand.Create<StickyNoteHoveredEventArgs>(OnStickyNoteHovered);
        MovedCommand = ViewerEventCommand.CreateFromTask<StickyNoteMovedEventArgs>(
            toastService, "Moving the note", e => MoveStickyNoteAsync(e.PageNumber, e.IconRect, e.NewIconRect, e.NewCardRect));
    }

    // The viewer's sticky-note events, bound in MainWindow.axaml (#2431).
    public ReactiveCommand<StickyNoteClickedEventArgs, Unit> ClickedCommand { get; }
    public ReactiveCommand<StickyNotePlacementRequestedEventArgs, Unit> PlacementRequestedCommand { get; }
    public ReactiveCommand<StickyNoteMovedEventArgs, Unit> MovedCommand { get; }
    public ReactiveCommand<StickyNoteHoveredEventArgs, Unit> HoveredCommand { get; }

    /// <summary>
    /// Open a note's card while the pointer rests on its icon, and close it when the pointer
    /// leaves both the icon and the card (#2455, Preferences: Open notes on hover). Off by
    /// default; a click opens a note either way, as §12.5.6.4 describes.
    /// </summary>
    public bool OpenOnHover { get; set; }

    private bool _pointerOnNoteIcon;

    /// <summary>How long the pointer may be off both the icon and the card before a card opened by hover closes: long enough to cross the gap between them.</summary>
    internal static TimeSpan HoverCloseDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    private void OnStickyNoteHovered(StickyNoteHoveredEventArgs e)
    {
        _pointerOnNoteIcon = e.IconRect != null;
        if (!OpenOnHover)
            return;

        if (e.IconRect is not { } rect)
        {
            _ = CloseHoverCardLaterAsync();
            return;
        }

        var open = StickyNotePopup;
        if (open != null && (!open.OpenedByHover || (open.PageNumber == e.PageNumber && open.Rect.Equals(rect))))
            return; // a card the user is working in, or this note's card, already open

        if (open != null)
            _ = CommitStickyNotePopupAsync(open);
        ReopenStickyNote(e.PageNumber, rect);
        if (StickyNotePopup is { } popup)
        {
            popup.OpenedByHover = true;
            popup.PointerLeftCard = () => _ = CloseHoverCardLaterAsync();
        }
    }

    private async Task CloseHoverCardLaterAsync()
    {
        await Task.Delay(HoverCloseDelay);
        if (StickyNotePopup is { OpenedByHover: true, IsPointerOverCard: false } popup && !_pointerOnNoteIcon)
            await CommitStickyNotePopupAsync(popup);
    }

    /// <summary>
    /// #1797: click-to-place (<see cref="PlaceStickyNoteAsync"/>) gives the
    /// note two independent rects — <see cref="PdfAnnotation.TextIconSize"/>
    /// for the note's own /Rect (its true anchor, never moves again) and
    /// this size for the linked /Popup's /Rect (the draggable card everyone
    /// actually reads/edits, §12.5.6.14). At rest the note is only its icon
    /// (#2455); the card opens at this rect when the icon is clicked.
    /// </summary>
    internal const double DefaultStickyNoteCardWidth = 220.0;
    internal const double DefaultStickyNoteCardHeight = 90.0;

    // ── Interactive sticky-note popup (#1788) ───────────────────────────────
    //
    // Click-to-place, a note on the text selection, and click-to-reopen all type into the same
    // card. See Excise.App/Views/StickyNotePopupView.axaml for the bound UI and
    // Excise.Avalonia/Controls/PdfViewerControl.Interaction.cs for the canvas-click wiring that
    // reaches these methods.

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
    /// Opens an empty card for a new note anchored at a point (#1788, #2455): the sticky-note
    /// tool's click, reached from <c>PdfViewerControl.StickyNotePlacementRequested</c>, and a
    /// note on the text selection. Nothing is written yet: the note is created when the card
    /// closes with text in it (<see cref="CommitStickyNotePopupAsync"/>), and a card closed
    /// empty leaves no note behind, as in Preview and Acrobat Reader.
    /// </summary>
    public Task PlaceStickyNoteAsync(int pageNumber, double pdfX, double pdfY)
    {
        if (!_documentService.IsDocumentLoaded)
            return Task.CompletedTask;

        // #642: /P bit 6 gates adding/modifying annotations. The sticky-note tool
        // already checked this on entry, but the flag could arm before a
        // document loaded or permissions could be re-evaluated; re-check here
        // for the same reason every other Add* method does.
        if (!_host.EnsureDocumentPermission(DocumentAction.Annotate, "Adding a sticky note"))
        {
            return Task.CompletedTask;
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

        // A card already open is finished first: one note is typed at a time.
        CommitOpenStickyNotePopup();
        StickyNotePopup = new StickyNotePopupViewModel(
            pageNumber, iconRect, cardRect, string.Empty, CommitStickyNotePopupAsync, isNew: true);

        // One-shot placement: a reasonable default matching how the shape/path
        // tools do NOT auto-disarm, but a note is placed once per click and
        // immediately wants typing, not a second placement.
        _host.DisarmStickyNoteTool();
        return Task.CompletedTask;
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
        StickyNotePopup = new StickyNotePopupViewModel(
            pageNumber, annotation.Rect, CardRectOf(annotation, _host.PdfCoreDocument.GetPage(pageNumber)),
            annotation.Contents ?? string.Empty, CommitStickyNotePopupAsync, isNew: false)
        {
            IsReadOnly = annotation.IsContentsLocked,
            CanResize = !annotation.IsLocked,
        };
    }

    /// <summary>The open card, when it holds text or a size that is not in the document (#2664).</summary>
    internal StickyNotePopupViewModel? UnwrittenNote()
    {
        if (StickyNotePopup is not { } popup)
            return null;
        if (popup is { IsResized: true, IsNew: false })
            return popup;
        if (popup.IsReadOnly || string.IsNullOrWhiteSpace(popup.Text))
            return null;
        if (popup.IsNew)
            return popup;
        return _annotationWorkflow.GetTextNoteState(popup.PageNumber, popup.Rect) is { } stored
            && SameNoteText(stored.Contents, popup.Text) ? null : popup;
    }

    /// <summary>Open a recovered document's card with the text typed and the size given so far (#2664).</summary>
    internal void RestoreUnwrittenNote(
        int pageNumber, PdfRectangle rect, PdfRectangle card, string text, bool isNew, bool isResized = false, bool isReadOnly = false) =>
        StickyNotePopup = new StickyNotePopupViewModel(pageNumber, rect, card, text, CommitStickyNotePopupAsync, isNew)
        {
            IsResized = isResized,
            IsReadOnly = isReadOnly,
        };

    /// <summary>
    /// Where a note's card opens: its /Popup's /Rect, or beside the icon at the size of a new
    /// card when another program saved no window for the note, or one no larger than the icon (#1647).
    /// </summary>
    private static PdfRectangle CardRectOf(PdfAnnotation note, PdfPage page)
    {
        if (note.PopupRect is { } stored && stored.Normalize() is var card &&
            card.Width > PdfAnnotation.TextIconSize && card.Height > PdfAnnotation.TextIconSize)
        {
            return stored;
        }

        var icon = note.Rect.Normalize();
        return ClampRectToPage(
            new PdfRectangle(
                icon.Left, icon.Top - DefaultStickyNoteCardHeight, icon.Left + DefaultStickyNoteCardWidth, icon.Top),
            page);
    }

    /// <summary>
    /// Whether the open card may be resized, asked when its corner is pressed (#1647). The size is
    /// kept in the document, so it needs the permission a move of the note does (#642).
    /// </summary>
    internal bool MayResizeOpenCard() =>
        StickyNotePopup is { CanResize: true } &&
        _host.EnsureDocumentPermission(DocumentAction.Annotate, "Resizing a sticky note");

    /// <summary>
    /// The only mutation an open card ever causes: ONE write on collapse (click-away or Escape),
    /// never per keystroke. A new note is created here, or discarded when nothing was typed.
    /// An existing note cleared to nothing keeps the text it had: Core rejects an empty
    /// /Contents, and deleting a note is the Delete command's job, not a side effect of typing.
    /// </summary>
    private async Task CommitStickyNotePopupAsync(StickyNotePopupViewModel popup)
    {
        // Escape and the click-away after it both arrive; only the first one writes.
        if (!ReferenceEquals(StickyNotePopup, popup))
            return;
        StickyNotePopup = null;

        var trimmed = popup.Text.Trim();
        if (popup.IsNew && trimmed.Length == 0)
            return;

        try
        {
            if (popup.IsNew)
            {
                AddNote(popup, trimmed, open: false);
                return;
            }

            // #1810: read what the note held before, so the edit can be undone. #2524: opening a
            // note and closing it again without changing the text is reading, not editing: it
            // writes nothing, so the document stays clean and there is nothing to undo.
            var before = _annotationWorkflow.GetTextNoteState(popup.PageNumber, popup.Rect);
            var textChanged = !popup.IsReadOnly && trimmed.Length > 0 &&
                !(before is { } unchanged && SameNoteText(unchanged.Contents, trimmed));
            var resized = popup.IsResized;
            if (!textChanged && !resized)
                return;

            var pageNumber = popup.PageNumber;
            var rect = popup.Rect;
            var card = popup.DisplayRect;
            if (textChanged)
                _annotationWorkflow.UpdateTextNote(pageNumber, rect, trimmed, open: false);
            if (resized)
                _annotationWorkflow.SetTextNoteCard(pageNumber, rect, card);
            _host.MarkAnnotationEdited();
            if (before is { } previous)
                RecordNoteEdit(pageNumber, rect, previous,
                    textChanged ? (trimmed, false) : null, resized ? card : null);
            await _host.RefreshAfterDocumentMutationAsync();
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error writing sticky-note annotation");
            _toastService.ShowError(popup.IsNew ? "Failed to add sticky note" : "Failed to update sticky note", ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Whether the card's text is what the note already holds (#2524). The card shows the text
    /// trimmed, and a text box may turn a file's CR or CRLF line ends into LF, so neither counts as an edit.
    /// </summary>
    internal static bool SameNoteText(string stored, string typed) =>
        string.Equals(NormalizeNoteText(stored), NormalizeNoteText(typed), StringComparison.Ordinal);

    private static string NormalizeNoteText(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();

    /// <summary>Creates the note a new card was typed for, undoable as one add.</summary>
    private void AddNote(StickyNotePopupViewModel popup, string contents, bool open)
    {
        var request = new AnnotationRectRequest(
            AnnotationRectKind.TextNote, popup.PageNumber, popup.Rect, contents,
            Open: open, PopupRect: popup.DisplayRect);
        var result = _annotationWorkflow.AddRect(request);
        _host.MarkAnnotationEdited();
        _toastService.ShowSuccess(result.SuccessMessage);
        _host.RecordAnnotationAdd(
            result.HistoryDescription,
            result.Request.PageNumber,
            result.Annotation,
            () => _annotationWorkflow.ReplayRect(result.Request));
    }

    /// <summary>
    /// Drag-to-move (#1794; the icon, since #2455): <c>PdfViewerControl</c> raises
    /// <c>StickyNoteMoved</c> when a press-and-drag on a note's icon exceeds its click/drag
    /// threshold. The note's own /Rect moves to <paramref name="newIconRect"/> and its card
    /// by the same distance; undo puts both back. The caller resyncs the viewer.
    /// </summary>
    /// <param name="iconRect">The note's own /Rect before the move: the identity used to find it.</param>
    /// <param name="newIconRect">The note's own /Rect after the move.</param>
    /// <param name="newPopupRect">The card's new position/size.</param>
    public async Task MoveStickyNoteAsync(
        int pageNumber, PdfRectangle iconRect, PdfRectangle newIconRect, PdfRectangle newPopupRect)
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding/modifying annotations.
        if (!_host.EnsureDocumentPermission(DocumentAction.Annotate, "Moving a sticky note"))
        {
            return;
        }

        // #2508: the author locked the note (§12.5.3, Locked), so neither it nor its card moves.
        // The refresh puts the icon the drag carried back where the file has it.
        if (_host.PdfCoreDocument is { } document && pageNumber >= 1 && pageNumber <= document.PageCount &&
            document.GetPage(pageNumber).GetAnnotations()
                .Any(a => a.Subtype == PdfAnnotationSubtype.Text && a.Rect.Equals(iconRect) && a.IsLocked))
        {
            _toastService.ShowWarning("This note is locked", "Its author locked it, so it can't be moved.");
            await _host.RefreshAfterDocumentMutationAsync();
            return;
        }

        try
        {
            var before = _annotationWorkflow.GetTextNoteState(pageNumber, iconRect);
            _annotationWorkflow.MoveTextNote(pageNumber, iconRect, newIconRect, newPopupRect);
            _host.MarkAnnotationEdited();
            // #1810: undo puts the note, and its card, back where they were.
            var oldPopupRect = before?.PopupRect ?? iconRect;
            _history.Push("Move sticky note",
                () => ApplyStickyNoteMoveAsync(pageNumber, newIconRect, iconRect, oldPopupRect, dirtyDelta: -1),
                () => ApplyStickyNoteMoveAsync(pageNumber, iconRect, newIconRect, newPopupRect, dirtyDelta: +1));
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
        _ = CommitOpenStickyNotePopupAsync();
    }

    /// <summary>Closes the open card, writing what was typed (#2455); nothing when no card is open.</summary>
    public Task CommitOpenStickyNotePopupAsync() =>
        StickyNotePopup is { } popup ? CommitStickyNotePopupAsync(popup) : Task.CompletedTask;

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
        var text = popup.Text.Trim();
        var keepsText = popup.IsReadOnly || text.Length == 0;
        if (keepsText && (popup.IsNew || !popup.IsResized))
            return false;

        try
        {
            if (popup.IsNew)
            {
                // The card stays open on the note it now belongs to: typing on updates it.
                AddNote(popup, text, open: true);
                popup.IsNew = false;
            }
            else
            {
                // #2524: a card opened only to read is not an edit. Saving still records it as left
                // open (#1788), which is part of the save the user asked for, not a new change.
                var before = _annotationWorkflow.GetTextNoteState(popup.PageNumber, popup.Rect);
                var textChanged = !keepsText && !(before is { } previous && SameNoteText(previous.Contents, text));
                PdfRectangle? card = popup.IsResized ? popup.DisplayRect : null;
                if (!keepsText)
                    _annotationWorkflow.UpdateTextNote(popup.PageNumber, popup.Rect, text, open: true);
                // #1647: a new note, above, was added with its card at this size already.
                if (card is { } size)
                    _annotationWorkflow.SetTextNoteCard(popup.PageNumber, popup.Rect, size);
                if (textChanged || card is not null)
                {
                    _host.MarkAnnotationEdited();
                    if (before is { } held)
                        RecordNoteEdit(popup.PageNumber, popup.Rect, held, textChanged ? (text, true) : null, card);
                }
            }

            popup.IsResized = false;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogError(ex, "Error flushing open sticky-note popup before save");
        }
        return true;
    }

    /// <summary>
    /// Makes an edit of a note undoable, also after the save that wrote it (#2617). Typing and
    /// resizing in one opening of the card are one step to undo (#1647).
    /// </summary>
    /// <param name="before">What the note held before the edit.</param>
    /// <param name="text">The text and open state written, or null when the text did not change.</param>
    /// <param name="card">The card's new size and place, or null when it was not resized.</param>
    private void RecordNoteEdit(
        int pageNumber, PdfRectangle rect, (string Contents, bool Open, PdfRectangle? PopupRect) before,
        (string Contents, bool Open)? text, PdfRectangle? card)
    {
        var resized = card is not null;
        (string Contents, bool Open)? oldText = text is null ? null : (before.Contents, before.Open);
        _history.Push(text is null ? "Resize sticky note" : "Edit sticky note",
            () => ApplyStickyNoteEditAsync(pageNumber, rect, oldText, resized, before.PopupRect, dirtyDelta: -1),
            () => ApplyStickyNoteEditAsync(pageNumber, rect, text, resized, card, dirtyDelta: +1));
    }

    /// <summary>
    /// Undo/redo of a sticky note's text, its card's size (#1647), or both. Goes straight to the
    /// workflow, never the recording path.
    /// </summary>
    /// <param name="text">The text and open state to write, or null when the text did not change.</param>
    /// <param name="resized">Whether to write <paramref name="card"/>; null there means the note had no card.</param>
    private async Task ApplyStickyNoteEditAsync(
        int pageNumber, PdfRectangle rect, (string Contents, bool Open)? text, bool resized, PdfRectangle? card, int dirtyDelta)
    {
        if (text is { } edit)
            _annotationWorkflow.UpdateTextNote(pageNumber, rect, edit.Contents, edit.Open);
        if (resized)
            _annotationWorkflow.SetTextNoteCard(pageNumber, rect, card);
        _host.AdjustAnnotationBookkeeping(dirtyDelta);
        await _host.RefreshAfterDocumentMutationAsync();
    }

    /// <summary>Undo/redo of a sticky-note card move.</summary>
    private async Task ApplyStickyNoteMoveAsync(
        int pageNumber, PdfRectangle fromIconRect, PdfRectangle toIconRect, PdfRectangle popupRect, int dirtyDelta)
    {
        _annotationWorkflow.MoveTextNote(pageNumber, fromIconRect, toIconRect, popupRect);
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
