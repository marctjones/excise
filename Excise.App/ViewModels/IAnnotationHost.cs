using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Encryption;

namespace Excise.App.ViewModels;

/// <summary>
/// What <see cref="AnnotationActions"/> and <see cref="StickyNoteActions"/> share, in
/// <see cref="AnnotationEdits"/>: the viewer document, the page shown and the text selection, the /P gate, the
/// bookkeeping every annotation edit shares (the edit count, the Save button and status bar,
/// <see cref="AnnotationEdits.Changed"/>, the viewer redraw), recording an add for undo, and rebuilding the
/// view after the document changed.
/// </summary>
internal interface IAnnotationHost
{
    /// <summary>The viewer's copy of the open document, the one on screen.</summary>
    PdfDocument? PdfCoreDocument { get; }

    /// <summary>The 0-based page shown.</summary>
    int CurrentPageIndex { get; }

    /// <summary>The selected text; empty when nothing is selected.</summary>
    string SelectedText { get; }

    /// <summary>Where the text selection is, in viewer coordinates; null when nothing is selected.</summary>
    PdfPageRect? CurrentTextSelectionPageArea { get; }

    /// <summary>The selection's per-line rectangles (#2009); empty for none.</summary>
    IReadOnlyList<PdfRectangle> CurrentTextSelectionLineRectangles { get; }

    /// <summary>The /P gate (#642). Returns false, and tells the user, when the action is refused.</summary>
    bool EnsureDocumentPermission(DocumentAction action, string actionDescription);

    /// <summary>
    /// One more annotation edit: count it, raise SaveButtonText and StatusBarText, raise
    /// <see cref="AnnotationEdits.Changed"/> and ask the viewer to redraw.
    /// </summary>
    void MarkAnnotationEdited();

    /// <summary>Record an added annotation on the undo stack; redo re-adds it through <paramref name="reAdd"/>.</summary>
    void RecordAnnotationAdd(string description, int pageNumber, PdfAnnotation added, Func<PdfAnnotation> reAdd);

    /// <summary>Undo or redo moved the edit count by <paramref name="delta"/>: tell the Save button, status bar and listeners.</summary>
    void AdjustAnnotationBookkeeping(int delta);

    /// <summary>Rebuild the viewer after the document changed.</summary>
    Task RefreshAfterDocumentMutationAsync();

    /// <summary>An annotation was deleted: read the /Redact marks and the comments again.</summary>
    void RefreshAnnotationInventory();

    /// <summary>Leave the sticky-note tool: a click places one note, then the tool disarms.</summary>
    void DisarmStickyNoteTool();
}
