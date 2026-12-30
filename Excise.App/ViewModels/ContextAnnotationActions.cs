using ReactiveUI;
using System;
using System.Reactive;
using System.Threading.Tasks;
using Excise.Core.Document;

namespace Excise.App.ViewModels;

/// <summary>What the right-click menu does to the annotation it was opened on (#1815).</summary>
internal sealed class ContextAnnotationActions
{
    private readonly ContextMenuTarget _target;
    private readonly AnnotationActions _annotations;
    private readonly StickyNoteActions _stickyNotes;

    internal ContextAnnotationActions(ContextMenuTarget target, AnnotationActions annotations, StickyNoteActions stickyNotes)
    {
        _target = target;
        _annotations = annotations;
        _stickyNotes = stickyNotes;
        DeleteContextAnnotationCommand = ReactiveCommand.CreateFromTask(DeleteAsync);
        EditContextStickyNoteCommand = ReactiveCommand.Create(EditStickyNote);
        ToggleContextAnnotationLockCommand = ReactiveCommand.CreateFromTask(ToggleLockAsync);
    }

    /// <summary>Delete the annotation that was right-clicked (#1815). Undoable.</summary>
    public ReactiveCommand<Unit, Unit> DeleteContextAnnotationCommand { get; }

    /// <summary>Reopen the right-clicked sticky note for editing (#1815).</summary>
    public ReactiveCommand<Unit, Unit> EditContextStickyNoteCommand { get; }

    /// <summary>Lock or unlock the right-clicked annotation (#2508).</summary>
    public ReactiveCommand<Unit, Unit> ToggleContextAnnotationLockCommand { get; }

    /// <summary>Reopen the right-clicked sticky note's card for editing.</summary>
    internal void EditStickyNote()
    {
        if (_target.Annotation is { Subtype: PdfAnnotationSubtype.Text } note && _target.PageNumber >= 1)
            _stickyNotes.ReopenStickyNote(_target.PageNumber, note.Rect);
    }

    internal Task ToggleLockAsync() =>
        _target.Annotation is { } annotation && _target.PageNumber >= 1
            ? _annotations.ToggleAnnotationLockAsync(_target.PageNumber, annotation)
            : Task.CompletedTask;

    internal Task DeleteAsync() =>
        _target.Annotation is { } annotation && _target.PageNumber >= 1
            ? _annotations.DeleteAnnotationAsync(_target.PageNumber, annotation)
            : Task.CompletedTask;
}
