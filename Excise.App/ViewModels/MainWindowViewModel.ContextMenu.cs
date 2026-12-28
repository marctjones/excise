using System.ComponentModel;
using Excise.Core.Document;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The page's right-click menu. What it was opened on lives on <see cref="ContextMenuTarget"/>, and what
/// it does to an annotation on <see cref="ContextAnnotationActions"/>.
/// </summary>
internal partial class MainWindowViewModel
{
    internal ContextMenuTarget ContextMenu { get; } = new();

    internal ContextAnnotationActions ContextAnnotation { get; private set; } = null!;

    /// <summary>
    /// 1-based page the document context menu was opened on, 0 when none. Bound one-way-to-source
    /// from <c>PdfViewerControl.ContextMenuPageNumber</c> (#1817).
    /// </summary>
    public int ContextMenuPageNumber
    {
        get => ContextMenu.PageNumber;
        set => ContextMenu.PageNumber = value;
    }

    /// <summary>
    /// The annotation that was right-clicked, or null (#1815). Bound one-way-to-source from
    /// <c>PdfViewerControl.ContextMenuAnnotation</c>; reactive so the menu's Edit/Delete items show and hide with it.
    /// </summary>
    public PdfAnnotation? ContextMenuAnnotation
    {
        get => ContextMenu.Annotation;
        set => ContextMenu.Annotation = value;
    }

    private void OnContextMenuPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        this.RaisePropertyChanged(nameof(ContextMenuAnnotation));
        this.RaisePropertyChanged(nameof(HasContextMenuAnnotation));
        this.RaisePropertyChanged(nameof(ContextMenuAnnotationIsSelected));
        this.RaisePropertyChanged(nameof(ContextMenuAnnotationIsStickyNote));
        this.RaisePropertyChanged(nameof(ContextMenuAnnotationIsSignature));
        this.RaisePropertyChanged(nameof(ContextMenuAnnotationIsLocked));
        this.RaisePropertyChanged(nameof(ContextMenuAnnotationIsUnlocked));
    }

    /// <summary>Whether the right-clicked annotation is locked (Locked or LockedContents, #2508): the menu offers Unlock.</summary>
    public bool ContextMenuAnnotationIsLocked => ContextMenuAnnotation is { } a && (a.IsLocked || a.IsContentsLocked);

    /// <summary>Whether the right-clicked annotation is unlocked: the menu offers Lock.</summary>
    public bool ContextMenuAnnotationIsUnlocked => ContextMenuAnnotation != null && !ContextMenuAnnotationIsLocked;

    public bool HasContextMenuAnnotation => ContextMenuAnnotation != null;
    public bool ContextMenuAnnotationIsStickyNote => ContextMenuAnnotation?.Subtype == PdfAnnotationSubtype.Text;
}
