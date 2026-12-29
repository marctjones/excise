using System;
using System.Threading.Tasks;
using Excise.Avalonia.Controls;

namespace Excise.App.ViewModels;

/// <summary>
/// Whatever is being typed or drawn on the page and is not yet in the document: a form field, a text box,
/// a note, the click-to-place frame, or a polygon being clicked out.
/// </summary>
internal sealed class PageTyping
{
    private readonly OpenDocument _document;
    private readonly AnnotationToolModes _annotationTools;
    private readonly AnnotationActions _annotations;
    private readonly PlacementActions _placing;
    private readonly StickyNoteActions _stickyNotes;
    private readonly XfaFormRuns _xfaRuns;

    internal PageTyping(
        OpenDocument document, AnnotationToolModes annotationTools, AnnotationActions annotations, PlacementActions placing, StickyNoteActions stickyNotes, XfaFormRuns xfaRuns)
    {
        _document = document;
        _annotationTools = annotationTools;
        _annotations = annotations;
        _placing = placing;
        _stickyNotes = stickyNotes;
        _xfaRuns = xfaRuns;
    }

    /// <summary>
    /// Raised when text being typed in a form field must be stored now (#2284); the window hands
    /// it to its viewer, which owns the field inputs.
    /// </summary>
    internal event EventHandler? CommitFormFieldTypingRequested;

    /// <summary>
    /// Raised when a polygon or polyline still being clicked out must be kept now; the window hands
    /// it to its viewer, which owns the points. The argument is the fewest points the armed kind needs.
    /// </summary>
    internal event EventHandler<int>? FinishDrawingRequested;

    /// <summary>
    /// Put whatever is being typed on the page (a form field, a text box or a note) into the
    /// document and its unsaved-changes count (#2284). Synchronous, for the checks that decide
    /// whether to ask before closing and where a save writes: both read the count first, so text
    /// still being typed was missing from the question, or lost without one.
    /// </summary>
    /// <returns>
    /// Done when the scripts of an XFA form have finished with what was entered (#2754). Whoever writes or reads
    /// the pages awaits it; the window stays in use meanwhile, and its Stop button ends the scripts.
    /// Likewise when a save or an import works on the document (#2890): typing goes in after it.
    /// </returns>
    internal Task Finish()
    {
        if (_document.IsBusy)
            return FinishWhenReadyAsync();
        CommitFormFieldTypingRequested?.Invoke(this, EventArgs.Empty);
        FinishDrawing();
        _annotations.FlushOpenFreeTextEditor();
        _placing.Finish();
        _stickyNotes.FlushOpenStickyNotePopupBeforeSave();
        return _xfaRuns.SettledAsync();
    }

    private async Task FinishWhenReadyAsync()
    {
        await _document.Ready;
        await Finish();
    }

    /// <summary>As <see cref="Finish"/>, where the caller can wait for the text box and the note to be written.</summary>
    internal async Task FinishAsync()
    {
        while (_document.IsBusy)
            await _document.Ready;
        CommitFormFieldTypingRequested?.Invoke(this, EventArgs.Empty);
        FinishDrawing();
        await CommitOpenEditorsAsync();
        await _xfaRuns.SettledAsync();
    }

    /// <summary>
    /// Finish a text box or a note card, so it is in the document before something that would
    /// otherwise lose it (#2455).
    /// </summary>
    internal async Task CommitOpenEditorsAsync()
    {
        await _annotations.CommitOpenFreeTextEditorAsync();
        _placing.Finish();
        await _stickyNotes.CommitOpenStickyNotePopupAsync();
    }

    /// <summary>Keep the polygon or polyline being clicked out on the page, if there is one.</summary>
    internal void FinishDrawing()
    {
        if (_annotationTools.IsPathAnnotationMode)
            FinishDrawingRequested?.Invoke(this, _annotationTools.PathAnnotationKind == PathAnnotationKind.Polygon ? 3 : 2);
    }
}
