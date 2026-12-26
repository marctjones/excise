using Microsoft.Extensions.Logging;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Primitives;

namespace Excise.App.ViewModels;

/// <summary>Lock, unlock and delete of an existing annotation, each undoable.</summary>
internal sealed class AnnotationLifetimeActions
{
    private readonly AnnotationCommandSupport _support;

    public AnnotationLifetimeActions(AnnotationCommandSupport support) => _support = support;

    /// <summary>
    /// Lock an unlocked annotation, or unlock a locked one (#2508): Locked and LockedContents
    /// (§12.5.3) are set or cleared together, one undo step, written by the next save. The flags
    /// are the author's request, not a security restriction, so unlocking needs no override.
    /// </summary>
    public async Task ToggleAnnotationLockAsync(int pageNumber, PdfAnnotation annotation)
    {
        var document = _support.Documents.GetCurrentDocument();
        if (document == null || pageNumber < 1 || pageNumber > document.PageCount)
            return;

        var locking = !(annotation.IsLocked || annotation.IsContentsLocked);
        if (!_support.Host.EnsureDocumentPermission(DocumentAction.Annotate, locking ? "Locking an annotation" : "Unlocking an annotation"))
            return;

        // A save can replace the document's objects, so a reference held from now would go stale.
        var locator = PdfAnnotationLocator.For(document, pageNumber, annotation);
        var before = annotation.SetAnnotationLocked(locking);
        var after = annotation.RawDictionary.GetInt("F", 0);
        _support.Host.AdjustAnnotationBookkeeping(+1);
        _support.History.Push(locking ? "Lock annotation" : "Unlock annotation",
            () => SetAnnotationFlagsAsync(locator, before, dirtyDelta: -1),
            () => SetAnnotationFlagsAsync(locator, after, dirtyDelta: +1));
        await _support.Host.RefreshAfterDocumentMutationAsync();
    }

    private async Task SetAnnotationFlagsAsync(PdfAnnotationLocator locator, int flags, int dirtyDelta)
    {
        if (_support.Documents.GetCurrentDocument() is not { } document || locator.Find(document) is not { } target)
            throw new InvalidOperationException("The annotation is no longer in the document.");
        target.RawDictionary.SetInt("F", flags);
        _support.Host.AdjustAnnotationBookkeeping(dirtyDelta);
        await _support.Host.RefreshAfterDocumentMutationAsync();
    }

    /// <summary>
    /// Delete an annotation, its linked popup and the replies to it (#2372) from a page. Undoable: the page's whole /Annots
    /// array is snapshotted first, so undo restores the exact order (z-order) and the note-to-popup
    /// link; the removed objects stay in the store (RemoveAnnotation only detaches them), so putting the
    /// references back brings the annotation back verbatim.
    /// </summary>
    public async Task DeleteAnnotationAsync(int pageNumber, PdfAnnotation annotation, string undoName = "Delete annotation")
    {
        var document = _support.Documents.GetCurrentDocument();
        if (document == null || pageNumber < 1 || pageNumber > document.PageCount)
            return;

        // #2508: the author locked it (§12.5.3, Locked): say so instead of deleting it.
        if (annotation.IsLocked)
        {
            _support.Toasts.ShowWarning("This annotation is locked", "Unlock it with its lock button, or Unlock Annotation in its right-click menu, to delete it.");
            return;
        }

        // #642: /P bit 6 gates adding/modifying annotations; deleting one modifies them.
        if (!_support.Host.EnsureDocumentPermission(DocumentAction.Annotate, "Deleting an annotation"))
        {
            return;
        }

        try
        {
            // #2015: captured before the delete, so undo also re-links a widget into the field tree.
            var snapshot = PageAnnotationsSnapshot.Capture(document, pageNumber, annotation);
            if (snapshot == null)
                return;
            var dictionary = annotation.RawDictionary;

            if (!document.RemoveAnnotationThread(pageNumber, annotation))
                return;

            _support.Host.AdjustAnnotationBookkeeping(+1);
            _support.History.Push(undoName,
                () => RestorePageAnnotationsAsync(snapshot, dirtyDelta: -1),
                () => RemoveAnnotationByDictionaryAsync(pageNumber, dictionary));
            await _support.Host.RefreshAfterDocumentMutationAsync();
            _support.Host.RefreshAnnotationInventory();
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _support.Logger.LogError(ex, "Error deleting annotation");
            _support.Toasts.ShowError("Failed to delete annotation", ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>Undo of a delete: put the page's /Annots, and a widget's place in the field tree, back exactly as they were.</summary>
    private async Task RestorePageAnnotationsAsync(PageAnnotationsSnapshot snapshot, int dirtyDelta)
    {
        snapshot.Restore(_support.Documents.GetCurrentDocument());

        _support.Host.AdjustAnnotationBookkeeping(dirtyDelta);
        await _support.Host.RefreshAfterDocumentMutationAsync();
    }

    /// <summary>Redo of a delete: find the annotation again by its dictionary and remove it.</summary>
    private async Task RemoveAnnotationByDictionaryAsync(int pageNumber, PdfDictionary dictionary)
    {
        var document = _support.Documents.GetCurrentDocument();
        var annotation = document?.GetPage(pageNumber).GetAnnotations()
            .FirstOrDefault(a => ReferenceEquals(a.RawDictionary, dictionary));
        if (annotation == null)
            throw new InvalidOperationException("The annotation is no longer in the document.");
        document!.RemoveAnnotationThread(pageNumber, annotation);

        _support.Host.AdjustAnnotationBookkeeping(+1);
        await _support.Host.RefreshAfterDocumentMutationAsync();
    }
}
