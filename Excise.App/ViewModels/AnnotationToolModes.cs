using System;
using System.Reactive;
using Excise.Avalonia.Controls;
using Excise.Objects.Encryption;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The annotation tools a user arms before a gesture: the sticky-note, path, shape and markup
/// tools with the kind each draws, and the two optional surfaces that offer them (the annotation
/// toolbar row and the floating palette).
/// </summary>
/// <remarks>
/// Split out of <c>MainWindowViewModel</c> (#2150). Which tool is active is the window's one
/// <see cref="PageTool"/>: this class reads and changes it. What a finished gesture becomes is
/// <c>AnnotationActions</c>' job, not this class's.
/// </remarks>
internal sealed class AnnotationToolModes : ViewModelBase
{
    private readonly PageTool _tool;
    private readonly IAnnotationToolHost _host;

    public AnnotationToolModes(PageTool tool, IAnnotationToolHost host)
    {
        _tool = tool;
        _host = host;
        _tool.Changed += (_, previous) =>
        {
            RaiseMode(previous);
            RaiseMode(_tool.Active);
        };
        ToggleFreehandModeCommand = ReactiveCommand.Create(() => TogglePathMode(PathAnnotationKind.Ink));
        ToggleLineModeCommand = ReactiveCommand.Create(() => TogglePathMode(PathAnnotationKind.Line));
        ToggleArrowModeCommand = ReactiveCommand.Create(() => TogglePathMode(PathAnnotationKind.Arrow));
        TogglePolygonModeCommand = ReactiveCommand.Create(() => TogglePathMode(PathAnnotationKind.Polygon));
        TogglePolyLineModeCommand = ReactiveCommand.Create(() => TogglePathMode(PathAnnotationKind.PolyLine));
        ToggleSquareModeCommand = ReactiveCommand.Create(() => ToggleShapeMode(ShapeAnnotationKind.Square));
        ToggleCircleModeCommand = ReactiveCommand.Create(() => ToggleShapeMode(ShapeAnnotationKind.Circle));
        ToggleFreeTextModeCommand = ReactiveCommand.Create(() => ToggleShapeMode(ShapeAnnotationKind.FreeText));
        ToggleStampModeCommand = ReactiveCommand.Create<string>(
            stampName => ToggleShapeMode(ShapeAnnotationKind.Stamp, stampName));
        ToggleAnnotationToolbarCommand = ReactiveCommand.Create(ToggleAnnotationToolbar);
    }

    public ReactiveCommand<Unit, Unit> ToggleFreehandModeCommand { get; }

    public ReactiveCommand<Unit, Unit> ToggleLineModeCommand { get; }

    public ReactiveCommand<Unit, Unit> ToggleArrowModeCommand { get; }

    public ReactiveCommand<Unit, Unit> TogglePolygonModeCommand { get; }

    public ReactiveCommand<Unit, Unit> TogglePolyLineModeCommand { get; }

    /// <summary>
    /// Arms/disarms shape-annotation mode (#1792) for the kind named in each
    /// property — a drag on the page directly places the annotation, the
    /// same one-gesture path <see cref="ToggleLineModeCommand"/> and its
    /// siblings already have. See <see cref="IsShapeAnnotationMode"/>.
    /// </summary>
    public ReactiveCommand<Unit, Unit> ToggleSquareModeCommand { get; }

    public ReactiveCommand<Unit, Unit> ToggleCircleModeCommand { get; }

    public ReactiveCommand<Unit, Unit> ToggleFreeTextModeCommand { get; }

    /// <summary>As the others, but the parameter selects which of the 15 preset stamps.</summary>
    public ReactiveCommand<string, Unit> ToggleStampModeCommand { get; }

    /// <summary>#1789 — View ▸ Annotation Toolbar (a second, optional toolbar row).</summary>
    public ReactiveCommand<Unit, Unit> ToggleAnnotationToolbarCommand { get; }

    private void RaiseMode(ActiveTool tool)
    {
        switch (tool)
        {
            case ActiveTool.PathAnnotation: this.RaisePropertyChanged(nameof(IsPathAnnotationMode)); break;
            case ActiveTool.StickyNote: this.RaisePropertyChanged(nameof(IsStickyNoteToolActive)); break;
            case ActiveTool.ShapeAnnotation: this.RaisePropertyChanged(nameof(IsShapeAnnotationMode)); break;
        }
    }

    /// <summary>
    /// When true, clicking the page places a sticky note at that exact point
    /// and opens its popup for typing (#1788) — the click-to-place path
    /// alongside <c>AddStickyNoteAnnotationCommand</c>'s existing
    /// modal-prompt flow, which this does not replace. Mutually exclusive
    /// with the other editing modes, same as <see cref="IsPathAnnotationMode"/>.
    /// </summary>
    public bool IsStickyNoteToolActive
    {
        get => _tool.Active == ActiveTool.StickyNote;
        set
        {
            // #642: placing a sticky note is annotating — /P bit 6.
            if (value && _tool.Active != ActiveTool.StickyNote &&
                !_host.EnsureDocumentPermission(DocumentAction.Annotate, Strings.AddingAStickyNote))
            {
                return;
            }

            _tool.Set(ActiveTool.StickyNote, value);
        }
    }

    /// <summary>
    /// When true, dragging on the page draws a path that becomes an annotation
    /// — which annotation is <see cref="PathAnnotationKind"/> (#934 D, E).
    /// Mutually exclusive with the other editing modes, exactly as they are
    /// with each other — two drawing modes live at once would make the drag
    /// gesture ambiguous.
    /// </summary>
    public bool IsPathAnnotationMode
    {
        get => _tool.Active == ActiveTool.PathAnnotation;
        set => _tool.Set(ActiveTool.PathAnnotation, value);
    }

    private PathAnnotationKind _pathAnnotationKind = PathAnnotationKind.Ink;

    /// <summary>
    /// Which annotation a drawn path becomes. Selecting the kind is what the
    /// menu items do; the capture, the coordinate conversion and the event are
    /// shared between them (#934).
    /// </summary>
    public PathAnnotationKind PathAnnotationKind
    {
        get => _pathAnnotationKind;
        set
        {
            if (_pathAnnotationKind != value)
                _host.FinishDrawing(); // it is still the old kind's
            this.RaiseAndSetIfChanged(ref _pathAnnotationKind, value);
            this.RaisePropertyChanged(nameof(PathCaptureKind));
            _host.RaiseArmedToolChanged();
        }
    }

    /// <summary>
    /// The gesture the viewer should capture for the selected kind. Ink wants
    /// every sample; a Line wants only where the drag began and ended.
    /// </summary>
    public PathCaptureKind PathCaptureKind => PathAnnotationKind switch
    {
        PathAnnotationKind.Ink => PathCaptureKind.Freehand,
        PathAnnotationKind.Polygon or PathAnnotationKind.PolyLine => PathCaptureKind.Vertices,
        _ => PathCaptureKind.Segment,
    };

    /// <summary>
    /// Enter path-annotation mode with <paramref name="kind"/> selected, or
    /// leave it if that kind is already active.
    ///
    /// Switching KIND while the mode is on selects the new kind rather than
    /// switching the mode off — otherwise picking Arrow while Line is active
    /// would silently drop the user out of drawing entirely.
    /// </summary>
    public void TogglePathMode(PathAnnotationKind kind)
    {
        // #642: drawing an annotation is annotating — /P bit 6. Gate on
        // entering; leaving is free.
        if ((!IsPathAnnotationMode || PathAnnotationKind != kind) &&
            !_host.EnsureDocumentPermission(DocumentAction.Annotate, Strings.DrawingAnnotations))
        {
            return;
        }

        if (IsPathAnnotationMode && PathAnnotationKind == kind)
        {
            IsPathAnnotationMode = false;
            return;
        }

        PathAnnotationKind = kind;
        IsPathAnnotationMode = true;
    }

    /// <summary>
    /// When true, dragging a rectangle on the page becomes an annotation —
    /// which one is <see cref="ShapeAnnotationKind"/> (#1792 follow-up: gives
    /// Square/Circle/FreeText/Stamp/ImageStamp the same direct one-drag-
    /// places-it path <see cref="IsPathAnnotationMode"/> already has, instead
    /// of borrowing <c>IsRedactionMode</c>'s drag gesture). Mutually
    /// exclusive with the other editing modes, same as the others.
    /// </summary>
    public bool IsShapeAnnotationMode
    {
        get => _tool.Active == ActiveTool.ShapeAnnotation;
        set => _tool.Set(ActiveTool.ShapeAnnotation, value);
    }

    private ShapeAnnotationKind _shapeAnnotationKind = ShapeAnnotationKind.Square;

    /// <summary>
    /// Which annotation a dragged rect becomes. Selecting the kind is what
    /// the menu/toolbar/palette items do; the capture, the coordinate
    /// conversion and the event are shared between them.
    /// </summary>
    public ShapeAnnotationKind ShapeAnnotationKind
    {
        get => _shapeAnnotationKind;
        set
        {
            this.RaiseAndSetIfChanged(ref _shapeAnnotationKind, value);
            _host.RaiseArmedToolChanged();
        }
    }

    private string? _stagedStampName;

    /// <summary>
    /// The stamp name to use when the next drawn rect becomes a Stamp
    /// (<see cref="ShapeAnnotationKind.Stamp"/>) — set by
    /// <see cref="ToggleStampMode"/>, one of the 15 preset names
    /// <c>AddStampAnnotationFromDragCommand</c> already accepts.
    /// </summary>
    public string? StagedStampName
    {
        get => _stagedStampName;
        private set => this.RaiseAndSetIfChanged(ref _stagedStampName, value);
    }

    /// <summary>
    /// Enter shape-annotation mode with <paramref name="kind"/> selected, or
    /// leave it if that (kind, stamp name) pair is already active — same
    /// re-selection-not-exit rule as <see cref="TogglePathMode"/>, so picking
    /// Circle while Square is active selects Circle rather than leaving the
    /// mode. <paramref name="stampName"/> is only meaningful for
    /// <see cref="ShapeAnnotationKind.Stamp"/>.
    /// </summary>
    public void ToggleShapeMode(ShapeAnnotationKind kind, string? stampName = null)
    {
        // #642: drawing an annotation is annotating — /P bit 6. Gate on
        // entering; leaving is free.
        var alreadyActive = IsShapeAnnotationMode && ShapeAnnotationKind == kind &&
            (kind != ShapeAnnotationKind.Stamp || StagedStampName == stampName);

        if (!alreadyActive && !_host.EnsureDocumentPermission(DocumentAction.Annotate, Strings.DrawingAnnotations))
        {
            return;
        }

        if (alreadyActive)
        {
            IsShapeAnnotationMode = false;
            return;
        }

        ShapeAnnotationKind = kind;
        StagedStampName = kind == ShapeAnnotationKind.Stamp ? stampName : null;
        IsShapeAnnotationMode = true;
    }

    private bool _isMarkupAnnotationMode;   // a modifier of ActiveTool.TextSelection, not a tool

    /// <summary>
    /// When true, finishing an ordinary text selection (the ONLY gesture
    /// <see cref="InteractionMode.TextSelection"/> ever had) also applies
    /// <see cref="MarkupAnnotationKind"/> to it immediately — arm the tool
    /// first, drag over the text, release, done — instead of selecting text
    /// then separately clicking Add*FromSelection. That older direct-apply
    /// path (<c>AddHighlightAnnotationFromSelectionCommand</c> etc.)
    /// is unchanged and still available.
    ///
    /// Deliberately does NOT introduce its own InteractionMode: the gesture
    /// IS plain text selection, unchanged, so arming this just sets
    /// <c>IsTextSelectionMode</c> and lets <c>MainWindow.OnTextSelected</c>
    /// notice a kind is armed once the selection finishes.
    /// </summary>
    public bool IsMarkupAnnotationMode
    {
        get => _isMarkupAnnotationMode;
        set
        {
            if (_isMarkupAnnotationMode == value)
                return;

            // Markup is the plain text-selection gesture with a kind armed, so
            // arming it first makes text selection the active tool. Switching
            // tools away from text selection disarms it (the window calls
            // DropMarkupArming when the tool changes).
            if (value)
                _tool.Activate(ActiveTool.TextSelection);

            this.RaiseAndSetIfChanged(ref _isMarkupAnnotationMode, value);
            _host.RaiseArmedToolChanged();
        }
    }

    private MarkupAnnotationKind _markupAnnotationKind = MarkupAnnotationKind.Highlight;

    /// <summary>
    /// Which markup a finished selection becomes. Selecting the kind is what
    /// the menu/toolbar/palette items do; the selection gesture itself is
    /// shared between them.
    /// </summary>
    public MarkupAnnotationKind MarkupAnnotationKind
    {
        get => _markupAnnotationKind;
        set
        {
            this.RaiseAndSetIfChanged(ref _markupAnnotationKind, value);
            _host.RaiseArmedToolChanged();
        }
    }

    /// <summary>
    /// Enter markup-annotation mode with <paramref name="kind"/> selected, or
    /// leave it if that kind is already active — same re-selection-not-exit
    /// rule as <see cref="ToggleShapeMode"/>.
    /// </summary>
    public void ToggleMarkupMode(MarkupAnnotationKind kind)
    {
        // #642: applying markup is annotating — /P bit 6. Gate on entering;
        // leaving is free.
        var alreadyActive = IsMarkupAnnotationMode && MarkupAnnotationKind == kind;

        if (!alreadyActive && !_host.EnsureDocumentPermission(DocumentAction.Annotate, Strings.MarkingUpText))
        {
            return;
        }

        if (alreadyActive)
        {
            IsMarkupAnnotationMode = false;
            return;
        }

        MarkupAnnotationKind = kind;
        IsMarkupAnnotationMode = true;
    }

    // ── #1789: two optional, independently-toggleable surfaces for the same
    // 15 annotation commands — a second toolbar row and a floating
    // palette window. Both are off by default; the Annotate menu is
    // untouched and stays the one surface that always reaches every command.

    private bool _isAnnotationToolbarVisible;

    /// <summary>
    /// View ▸ Annotation Toolbar. Shows a second toolbar row with every
    /// annotation command, in addition to the main toolbar. Off by default;
    /// the user's choice is persisted in <c>window.json</c> by the main window.
    /// </summary>
    public bool IsAnnotationToolbarVisible
    {
        get => _isAnnotationToolbarVisible;
        set => this.RaiseAndSetIfChanged(ref _isAnnotationToolbarVisible, value);
    }

    /// <summary>View ▸ Annotation Toolbar.</summary>
    public void ToggleAnnotationToolbar() =>
        IsAnnotationToolbarVisible = !IsAnnotationToolbarVisible;

    /// <summary>Restore the persisted toolbar-row preference (called by the main window at startup).</summary>
    public void ApplyAnnotationToolbarPreference(bool visible) =>
        IsAnnotationToolbarVisible = visible;

    /// <summary>
    /// Disarm markup because another tool became active, raising only
    /// <see cref="IsMarkupAnnotationMode"/>: the window's tool switch raises the mode text and
    /// the armed-tool key itself, after it.
    /// </summary>
    internal void DropMarkupArming()
    {
        if (!_isMarkupAnnotationMode)
            return;
        _isMarkupAnnotationMode = false;
        this.RaisePropertyChanged(nameof(IsMarkupAnnotationMode));
    }
}
