using System;
using System.Threading.Tasks;
using Excise.Core.Document;
using Excise.Core.Security;

namespace Excise.App.ViewModels;

/// <summary>
/// What <see cref="StickyNoteActions"/> needs from the window's view-model: the viewer document,
/// the /P gate, the bookkeeping every annotation edit shares (the edit count, the Save button and
/// status bar, <c>AnnotationsChanged</c>, the viewer redraw), recording an add for undo, and
/// rebuilding the view after the document changed.
/// </summary>
internal interface IAnnotationHost
{
    /// <summary>The viewer's copy of the open document, the one on screen.</summary>
    PdfDocument? PdfCoreDocument { get; }

    /// <summary>The /P gate (#642). Returns false, and tells the user, when the action is refused.</summary>
    bool EnsureDocumentPermission(DocumentAction action, string actionDescription);

    /// <summary>
    /// One more annotation edit: count it, raise SaveButtonText and StatusBarText, raise
    /// <c>AnnotationsChanged</c> and ask the viewer to redraw.
    /// </summary>
    void MarkAnnotationEdited();

    /// <summary>Record an added annotation on the undo stack; redo re-adds it through <paramref name="reAdd"/>.</summary>
    void RecordAnnotationAdd(string description, int pageNumber, PdfAnnotation added, Func<PdfAnnotation> reAdd);

    /// <summary>Undo or redo moved the edit count by <paramref name="delta"/>: tell the Save button, status bar and listeners.</summary>
    void AdjustAnnotationBookkeeping(int delta);

    /// <summary>Rebuild the viewer after the document changed.</summary>
    Task RefreshAfterDocumentMutationAsync();

    /// <summary>Leave the sticky-note tool: a click places one note, then the tool disarms.</summary>
    void DisarmStickyNoteTool();
}
