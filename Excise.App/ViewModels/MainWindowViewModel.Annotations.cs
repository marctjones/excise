using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

internal partial class MainWindowViewModel : IAnnotationSelectionHost
{
    /// <summary>Counting annotation edits, and undoing an added annotation.</summary>
    internal AnnotationEdits AnnotationEdits { get; private set; } = null!;

    /// <summary>The armed annotation tools and the toolbar row and palette that offer them.</summary>
    public AnnotationToolModes AnnotationTools { get; private set; }

    /// <summary>What the viewer's gestures become, and arming a tool for them.</summary>
    public AnnotationGestureActions AnnotationGestures { get; private set; } = null!;

    private bool _isFormsToolbarVisible;

    /// <summary>
    /// View ▸ Toolbars ▸ Forms (#2410): a toolbar row with Form Authoring and Auto-detect Fields,
    /// which left the main toolbar. Off by default; persisted in <c>window.json</c>.
    /// </summary>
    public bool IsFormsToolbarVisible
    {
        get => _isFormsToolbarVisible;
        set => this.RaiseAndSetIfChanged(ref _isFormsToolbarVisible, value);
    }

    /// <summary>View ▸ Toolbars ▸ Forms.</summary>
    public void ToggleFormsToolbar() => IsFormsToolbarVisible = !IsFormsToolbarVisible;

    /// <summary>Markup, shapes, stamps, paths, the modal sticky note, and deleting an annotation.</summary>
    public AnnotationActions Annotations { get; private set; }

    /// <summary>What is being typed or drawn on the page and not yet in the document.</summary>
    internal PageTyping PageTyping { get; private set; } = null!;

    /// <summary>Click-to-place, click-to-reopen, the open card, moving it, and their undo.</summary>
    public StickyNoteActions StickyNotes { get; private set; }

    // ── The annotation selected on the page (#2643, #2752) ─────────────────

    /// <summary>The selected annotation, moving it, and cut, copy and paste.</summary>
    public AnnotationSelectionActions AnnotationSelection { get; private set; }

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
    public global::Avalonia.Point? ContextMenuPagePoint { get; set; }

    /// <summary>Raised to scroll the page so an area of it shows; the window hands it to its viewer.</summary>
    internal event EventHandler<PdfPageRect>? PageAreaRevealRequested;

    int IAnnotationSelectionHost.CommandTargetPageIndex => CommandTargetPageIndex;

    bool IAnnotationSelectionHost.CanCopyContent => Permissions.CanCopyContent;

    Task IAnnotationSelectionHost.CommitOpenOnPageEditorsAsync() => PageTyping.CommitOpenEditorsAsync();

    void IAnnotationSelectionHost.RevealOnPage(PdfPageRect area) => PageAreaRevealRequested?.Invoke(this, area);
}
