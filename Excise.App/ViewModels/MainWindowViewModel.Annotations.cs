using ReactiveUI;

namespace Excise.App.ViewModels;

internal partial class MainWindowViewModel
{
    // ── The annotation selected on the page (#2643, #2752) ─────────────────

    /// <summary>Whether Edit > Cut has something to act on: a focused text box or a selected annotation.</summary>
    public bool CanCut => ClipboardEdit.CanCutFocusedText || AnnotationSelection.Selected != null;

    /// <summary>Whether Edit > Paste has somewhere to put something: a focused text box or a page.</summary>
    public bool CanPaste => ClipboardEdit.CanPasteFocusedText || IsDocumentLoaded;

    /// <summary>Whether the right-clicked annotation is the selected one, so the menu offers Cut and Copy for it.</summary>
    public bool ContextMenuAnnotationIsSelected =>
        ContextMenuAnnotation is { } clicked && ReferenceEquals(clicked.RawDictionary, AnnotationSelection.Selected?.Annotation.RawDictionary);

    private void RaiseAnnotationSelection()
    {
        this.RaisePropertyChanged(nameof(CanCut));
        this.RaisePropertyChanged(nameof(CanCopyText));
        this.RaisePropertyChanged(nameof(ContextMenuAnnotationIsSelected));
    }

    /// <summary>Where the context menu was opened, in PDF points. Bound one-way-to-source from the viewer.</summary>
    public global::Avalonia.Point? ContextMenuPagePoint
    {
        get => ContextMenu.PagePoint;
        set => ContextMenu.PagePoint = value;
    }

    public bool ContextMenuAnnotationIsSignature => Signatures.ContextMenuAnnotationIsSignature;
}
