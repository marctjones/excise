using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Primitives;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>Arming an annotation tool, and applying markup when a text selection finishes.</summary>
internal sealed class AnnotationGestureActions
{
    private readonly MainWindowViewModel _vm;
    private readonly OpenDocument _document;
    private readonly PageTool _tool;
    private readonly AnnotationToolModes _annotationTools;

    internal AnnotationGestureActions(
        MainWindowViewModel vm, OpenDocument document, PageTool tool, AnnotationToolModes annotationTools)
    {
        _vm = vm;
        _document = document;
        _tool = tool;
        _annotationTools = annotationTools;
    }

    /// <summary>
    /// #2494: Image Stamp asks for the image first, so arming it says at once what a drag will
    /// place. Cancelling the picker leaves the tool unarmed; toggling an armed tool disarms it.
    /// </summary>
    internal async Task ToggleImageStampModeAsync()
    {
        var armed = _annotationTools.IsShapeAnnotationMode && _annotationTools.ShapeAnnotationKind == ShapeAnnotationKind.ImageStamp;
        if (!armed)
        {
            if (!_vm.EnsureDocumentPermission(DocumentAction.Annotate, "Adding an image stamp"))
                return;
            if (!await _vm.Annotations.StageImageStampAsync())
                return;
        }
        _annotationTools.ToggleShapeMode(ShapeAnnotationKind.ImageStamp);
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.CurrentModeText));
    }

    /// <summary>#2494: Escape puts down the armed annotation tool, as in other editors, and the Crop tool.</summary>
    internal void DisarmAnnotationTool()
    {
        // #2586: the click-to-place frame is on top of whatever tool is armed.
        if (_vm.Placement != null)
        {
            _vm.Placing.Escape();
            return;
        }
        _tool.Set(ActiveTool.Crop, on: false);
        _tool.Set(ActiveTool.CopyArea, on: false);
        if (_annotationTools.IsMarkupAnnotationMode)
            _annotationTools.IsMarkupAnnotationMode = false;
        else if (_annotationTools.IsShapeAnnotationMode)
            _annotationTools.IsShapeAnnotationMode = false;
        else if (_annotationTools.IsPathAnnotationMode)
            _annotationTools.IsPathAnnotationMode = false;
        else if (_annotationTools.IsStickyNoteToolActive)
            _annotationTools.IsStickyNoteToolActive = false;
    }

    /// <summary>
    /// A markup tool was chosen: with text already selected and no markup tool armed, mark that text
    /// up and leave no tool armed (#2601), as the sticky-note tool does; else the tool toggles.
    /// </summary>
    internal async Task ChooseMarkupToolAsync(MarkupAnnotationKind kind)
    {
        var applyNow = !_annotationTools.IsMarkupAnnotationMode && _vm.HasTextSelection;
        _annotationTools.ToggleMarkupMode(kind);
        if (!applyNow || !_annotationTools.IsMarkupAnnotationMode)
            return;

        // Armed for the moment it takes to apply: the menu item checks itself when clicked, and
        // disarming is what unchecks it.
        await HandleTextSelectionFinishedForMarkupAsync();
        _annotationTools.IsMarkupAnnotationMode = false;
    }

    /// <summary>
    /// The viewer finished a text selection: record its area, line rectangles and text, and
    /// apply an armed markup tool to it.
    /// </summary>
    internal async Task OnTextSelectedAsync(
        PdfPageRect? pageArea,
        IReadOnlyList<PdfRectangle> lineRectangles,
        string? text,
        Func<FormattedSelection>? format = null)
    {
        // The viewer binds the rect to its page and coordinate space. Rebuilding
        // it here as single-page DIPs at the default DPI on CurrentPage put every
        // continuous-view markup off by the zoom factor, and on the wrong page
        // when the selection was not on the viewport's current page (#1796).
        _vm.CurrentTextSelectionPageArea = pageArea;
        // #2009: after the area, which resets them; markup writes one quad per line.
        _vm.CurrentTextSelectionLineRectangles = lineRectangles;
        _vm._selectionSpansPages = pageArea is null; // #2618; empty text below still means no selection
        // #1645: selecting text does NOT copy it. This used to call
        // SetSelectedTextAndCopyAsync, which put every selection on the OS
        // clipboard and into the in-app copy history — so an ordinary click, which is
        // a one-character selection, overwrote whatever the user had copied.
        // Worse for a redaction tool: it pushed fragments of the document onto
        // a clipboard every other app can read, with no action from the user.
        // The selection still powers highlight annotations and search; text
        // reaches the clipboard only from an explicit Copy.
        _vm.SelectedText = string.IsNullOrEmpty(text) ? string.Empty : text;
        _vm._formatSelection = format; // #2621: after the text, which resets it

        // #2391: Linux PRIMARY, so a middle-click in another app pastes this selection.
        // The OS clipboard still waits for Copy (#1645).
        await _vm.TextCopy.PublishPrimarySelectionAsync();

        // #1792 follow-up: if a markup tool is armed, the selection finishing
        // (this handler firing at all IS that moment) applies it immediately —
        // no separate "select, then click Add" step.
        await HandleTextSelectionFinishedForMarkupAsync();
    }

    /// <summary>
    /// Called by <see cref="OnTextSelectedAsync"/>, right after it updates
    /// SelectedText/CurrentTextSelectionPageArea from a finished selection —
    /// dispatches to whichever Add*FromSelection method
    /// <see cref="MainWindowViewModel.MarkupAnnotationKind"/> currently selects, if the mode is
    /// armed and the selection is non-empty. Mode stays armed afterward
    /// (matches ToggleShapeMode/TogglePathMode: mark several in a row
    /// without re-arming).
    /// </summary>
    internal async Task HandleTextSelectionFinishedForMarkupAsync()
    {
        if (!_annotationTools.IsMarkupAnnotationMode || string.IsNullOrEmpty(_vm.SelectedText))
            return;

        switch (_annotationTools.MarkupAnnotationKind)
        {
            case MarkupAnnotationKind.Highlight:
                await _vm.AddHighlightAnnotationFromSelectionAsync();
                break;
            case MarkupAnnotationKind.Underline:
                await _vm.AddUnderlineAnnotationFromSelectionAsync();
                break;
            case MarkupAnnotationKind.StrikeOut:
                await _vm.AddStrikeOutAnnotationFromSelectionAsync();
                break;
            case MarkupAnnotationKind.Squiggly:
                await _vm.AddSquigglyAnnotationFromSelectionAsync();
                break;
        }
    }

    internal Task ToggleStickyNoteToolAsync()
    {
        if (!_annotationTools.IsStickyNoteToolActive && _vm.HasTextSelection)
            return _vm.AddStickyNoteAnnotationAsync();
        _annotationTools.IsStickyNoteToolActive = !_annotationTools.IsStickyNoteToolActive;
        return Task.CompletedTask;
    }

    internal Task AddStickyNoteAnnotationAsync(string? contentsOverride = null)
    {
        if (contentsOverride != null)
            return _vm.Annotations.AddStickyNoteAnnotationAsync(contentsOverride);

        return _vm.Annotations.TryGetNewStickyNoteAnchor(out var pageNumber, out var pdfX, out var pdfY)
            ? _vm.StickyNotes.PlaceStickyNoteAsync(pageNumber, pdfX, pdfY)
            : Task.CompletedTask;
    }

    internal async Task CommitOpenOnPageEditorsAsync()
    {
        await _vm.Annotations.CommitOpenFreeTextEditorAsync();
        _vm.Placing.Finish();
        await _vm.StickyNotes.CommitOpenStickyNotePopupAsync();
    }

    internal void FinishDrawing()
    {
        if (_annotationTools.IsPathAnnotationMode)
            _vm.RaiseFinishDrawingRequested(_annotationTools.PathAnnotationKind == PathAnnotationKind.Polygon ? 3 : 2);
    }

    internal void FinishTypingOnPage()
    {
        _vm.RaiseCommitFormFieldTypingRequested();
        FinishDrawing();
        _vm.Annotations.FlushOpenFreeTextEditor();
        _vm.Placing.Finish();
        _vm.StickyNotes.FlushOpenStickyNotePopupBeforeSave();
    }

    internal void MarkAnnotationEdited()
    {
        _vm.ClearCurrentTextSelection();
        _document.FileState.AnnotationEditsCount++;
        _document.RaiseEditsChanged();
        _vm.RaiseAnnotationsChanged();
        _document.RequestRender();
        _vm.RefreshAnnotationInventory();
    }

    internal void EditContextStickyNote()
    {
        var note = _vm.ContextMenuAnnotation;
        var page = _vm.ContextMenuPageNumber;
        if (note?.Subtype != PdfAnnotationSubtype.Text || page < 1)
            return;

        _vm.ReopenStickyNote(page, note.Rect);
    }

    internal Task ToggleContextAnnotationLockAsync()
    {
        var annotation = _vm.ContextMenuAnnotation;
        var page = _vm.ContextMenuPageNumber;
        return annotation == null || page < 1 ? Task.CompletedTask : _vm.Annotations.ToggleAnnotationLockAsync(page, annotation);
    }

    internal Task DeleteContextAnnotationAsync()
    {
        var annotation = _vm.ContextMenuAnnotation;
        var page = _vm.ContextMenuPageNumber;
        return annotation == null || page < 1 ? Task.CompletedTask : _vm.DeleteAnnotationAsync(page, annotation);
    }
}
